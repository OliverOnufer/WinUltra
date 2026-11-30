// What the island reads from Windows: camera and microphone use, volume (Core Audio),
// brightness (WMI), night light, CPU/GPU load and GPU temperature.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Media;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using MediaManager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;
using MediaSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using PlaybackStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;
using Radio = Windows.Devices.Radios.Radio;
using RadioKind = Windows.Devices.Radios.RadioKind;
using RadioState = Windows.Devices.Radios.RadioState;

// ---------------------------------------------------------------- Camera and microphone in use

// Windows notes in the registry when an app starts and stops using the camera or microphone
// (LastUsedTimeStop is 0 while it is in use). The island waits on registry change events, so it
// costs nothing until something changes.
class PrivacyWatch
{
    [DllImport("advapi32.dll")] static extern int RegNotifyChangeKeyValue(IntPtr key, bool subtree, uint filter, IntPtr ev, bool async);
    const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";
    readonly List<RegistryKey> keys = new List<RegistryKey>();
    readonly List<AutoResetEvent> events = new List<AutoResetEvent>();
    public event Action Changed;

    public void Start()
    {
        foreach (var cap in new[] { "webcam", "microphone" })
        {
            var key = Registry.CurrentUser.OpenSubKey(Root + cap);
            if (key == null) continue;
            var ev = new AutoResetEvent(false);
            keys.Add(key);
            events.Add(ev);
            Arm(key, ev);
            ThreadPool.RegisterWaitForSingleObject(ev, delegate
            {
                Arm(key, ev);
                var h = Changed;
                if (h != null) h();
            }, null, -1, false);
        }
        StartCameraMonitor();
    }

    // Names, values and subkeys anywhere below; REG_NOTIFY_THREAD_AGNOSTIC so any thread can re-arm it.
    static void Arm(RegistryKey key, AutoResetEvent ev)
    {
        RegNotifyChangeKeyValue(key.Handle.DangerousGetHandle(), true, 0x1 | 0x4 | 0x10000000, ev.SafeWaitHandle.DangerousGetHandle(), true);
    }

    // ---- live detection (Windows 11 25H2 stopped updating the registry records reliably)
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfsensorgroup.dll")] static extern int MFCreateSensorActivityMonitor(IMFSensorActivitiesReportCallback callback, out IMFSensorActivityMonitor monitor);
    static readonly object liveLock = new object();
    static List<uint> cameraPids = new List<uint>();
    static readonly uint ownPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    SensorReportCallback sensorCallback;
    IMFSensorActivityMonitor sensorMonitor;

    public bool CameraMonitorRunning { get { return sensorMonitor != null; } }

    void StartCameraMonitor()
    {
        try
        {
            MFStartup(0x00020070, 1);    // MF_VERSION, MFSTARTUP_LITE
            sensorCallback = new SensorReportCallback(OnSensorReport);
            if (MFCreateSensorActivityMonitor(sensorCallback, out sensorMonitor) == 0) sensorMonitor.Start();
        }
        catch (Exception ex) { Store.Log("camera monitor: " + ex.Message); }
    }

    // Each report lists the cameras and which processes are streaming from them right now.
    void OnSensorReport(IMFSensorActivitiesReport report)
    {
        var pids = new List<uint>();
        uint n;
        if (report.GetCount(out n) != 0) return;
        for (uint i = 0; i < n; i++)
        {
            IMFSensorActivityReport device;
            if (report.GetActivityReport(i, out device) != 0 || device == null) continue;
            uint count;
            if (device.GetProcessCount(out count) == 0)
                for (uint j = 0; j < count; j++)
                {
                    IMFSensorProcessActivity act;
                    if (device.GetProcessActivity(j, out act) != 0 || act == null) continue;
                    uint pid; int streaming;
                    if (act.GetProcessId(out pid) == 0 && act.GetStreamingState(out streaming) == 0 && streaming != 0 && pid != ownPid && !pids.Contains(pid)) pids.Add(pid);
                    Marshal.ReleaseComObject(act);
                }
            Marshal.ReleaseComObject(device);
        }
        lock (liveLock) cameraPids = pids;
        var h = Changed;
        if (h != null) h();
    }

    public static List<string> LiveCamera()
    {
        List<uint> pids;
        lock (liveLock) pids = new List<uint>(cameraPids);
        return pids.Select(ProcessLabel).Where(x => x != null).Distinct().ToList();
    }

    // Microphone: any recording (capture) audio session that is active right now, the same thing the volume mixer sees.
    public static List<string> LiveMicrophone()
    {
        var list = new List<string>();
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            IntPtr pc;
            if (en.EnumAudioEndpoints(1, 1, out pc) != 0 || pc == IntPtr.Zero) return list;    // eCapture, DEVICE_STATE_ACTIVE
            var devices = (IMMDeviceCollection)Marshal.GetObjectForIUnknown(pc);
            Marshal.Release(pc);
            uint n;
            devices.GetCount(out n);
            var iid = typeof(IAudioSessionManager2).GUID;
            for (uint i = 0; i < n; i++)
            {
                IMMDevice dev;
                object o;
                if (devices.Item(i, out dev) != 0 || dev.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) continue;
                IAudioSessionEnumerator sessions;
                if (((IAudioSessionManager2)o).GetSessionEnumerator(out sessions) == 0)
                {
                    int count;
                    sessions.GetCount(out count);
                    for (int k = 0; k < count; k++)
                    {
                        object so;
                        if (sessions.GetSession(k, out so) != 0) continue;
                        var ctl = so as IAudioSessionControl2;
                        int state; uint pid;
                        if (ctl != null && ctl.GetState(out state) == 0 && state == 1 && ctl.GetProcessId(out pid) == 0 && pid != 0 && pid != ownPid)
                        {
                            var name = ProcessLabel(pid);
                            if (name != null && !list.Contains(name)) list.Add(name);
                        }
                        Marshal.ReleaseComObject(so);
                    }
                    Marshal.ReleaseComObject(sessions);
                }
                Marshal.ReleaseComObject(o);
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(devices);
            Marshal.ReleaseComObject(en);
        }
        catch (Exception qe) { Store.Quiet("Devices:174", qe); }
        return list;
    }

    static string ProcessLabel(uint pid)
    {
        try
        {
            var name = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName;
            return name.Length > 0 ? char.ToUpper(name[0]) + name.Substring(1) : null;
        }
        catch (Exception) { return null; }
    }
    public static List<string> InUse(string capability)
    {
        var list = new List<string>();
        try
        {
            using (var key = Registry.CurrentUser.OpenSubKey(Root + capability))
            {
                if (key == null) return list;
                Scan(key, list, false);
                using (var np = key.OpenSubKey("NonPackaged")) if (np != null) Scan(np, list, true);
            }
        }
        catch (Exception qe) { Store.Quiet("Devices:199", qe); }
        return list;
    }

    static void Scan(RegistryKey key, List<string> list, bool desktopApp)
    {
        foreach (var name in key.GetSubKeyNames())
        {
            if (name == "NonPackaged") continue;
            using (var app = key.OpenSubKey(name))
            {
                if (app == null) continue;
                object start = app.GetValue("LastUsedTimeStart"), stop = app.GetValue("LastUsedTimeStop");
                if (start is long && (long)start != 0 && stop is long && (long)stop == 0) list.Add(Pretty(name, desktopApp));
            }
        }
    }

    // "C:#Program Files#Google#Chrome#Application#chrome.exe" -> "Chrome"; "Microsoft.WindowsCamera_8wekyb3d8bbwe" -> "WindowsCamera".
    static string Pretty(string name, bool desktopApp)
    {
        string s = name;
        if (desktopApp)
        {
            s = s.Substring(s.LastIndexOf('#') + 1);
            if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
        }
        else
        {
            int u = s.IndexOf('_');
            if (u > 0) s = s.Substring(0, u);
            s = s.Substring(s.LastIndexOf('.') + 1);
        }
        return s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : name;
    }
}

// ---------------------------------------------------------------- Core Audio (volume)

[ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorCom { }

[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr devices);
    [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
    [PreserveSig] int RegisterEndpointNotificationCallback(IMMNotificationClient client);
    [PreserveSig] int UnregisterEndpointNotificationCallback(IMMNotificationClient client);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr p, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
}
[ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceCollection
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int Item(uint index, out IMMDevice device);
}

[ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionManager2
{
    [PreserveSig] int GetAudioSessionControl(IntPtr a, uint b, out IntPtr c);
    [PreserveSig] int GetSimpleAudioVolume(IntPtr a, uint b, out IntPtr c);
    [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
}

[ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionEnumerator
{
    [PreserveSig] int GetCount(out int count);
    [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
}

[ComImport, Guid("bfb7ff88-7239-4fc9-8fa2-07c950be9c6d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioSessionControl2
{
    [PreserveSig] int GetState(out int state);    // 1 = active (recording right now)
    [PreserveSig] int GetDisplayName(out IntPtr name);
    [PreserveSig] int SetDisplayName(IntPtr name, IntPtr ctx);
    [PreserveSig] int GetIconPath(out IntPtr path);
    [PreserveSig] int SetIconPath(IntPtr path, IntPtr ctx);
    [PreserveSig] int GetGroupingParam(out Guid g);
    [PreserveSig] int SetGroupingParam(ref Guid g, IntPtr ctx);
    [PreserveSig] int RegisterAudioSessionNotification(IntPtr n);
    [PreserveSig] int UnregisterAudioSessionNotification(IntPtr n);
    [PreserveSig] int GetSessionIdentifier(out IntPtr id);
    [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
    [PreserveSig] int GetProcessId(out uint pid);
}

// Media Foundation's sensor activity monitor: Windows calls back whenever an app starts or stops streaming
// from a camera. It only reports activity; it never opens the camera itself.
[ComImport, Guid("D0CEF145-B3F4-4340-A2E5-7A5080CA05CB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSensorActivityMonitor
{
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
}

[ComImport, Guid("DE5072EE-DBE3-46DC-8A87-B6F631194751"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSensorActivitiesReportCallback
{
    [PreserveSig] int OnActivitiesReport(IMFSensorActivitiesReport report);
}

[ComImport, Guid("683F7A5E-4A19-43CD-B1A9-DBF4AB3F7777"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSensorActivitiesReport
{
    [PreserveSig] int GetCount(out uint count);
    [PreserveSig] int GetActivityReport(uint index, out IMFSensorActivityReport report);
    [PreserveSig] int GetActivityReportByDeviceName([MarshalAs(UnmanagedType.LPWStr)] string name, out IMFSensorActivityReport report);
}

[ComImport, Guid("3E8C4BE1-A8C2-4528-90DE-2851BDE5FEAD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSensorActivityReport
{
    [PreserveSig] int GetFriendlyName([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, uint size, out uint written);
    [PreserveSig] int GetSymbolicLink([MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder link, uint size, out uint written);
    [PreserveSig] int GetProcessCount(out uint count);
    [PreserveSig] int GetProcessActivity(uint index, out IMFSensorProcessActivity activity);
}

[ComImport, Guid("39DC7F4A-B141-4719-813C-A7F46162A2B8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMFSensorProcessActivity
{
    [PreserveSig] int GetProcessId(out uint pid);
    [PreserveSig] int GetStreamingState(out int streaming);
    [PreserveSig] int GetStreamingMode(out int mode);
    [PreserveSig] int GetReportTime(out long fileTime);
}

[ComVisible(true), ClassInterface(ClassInterfaceType.None)]
class SensorReportCallback : IMFSensorActivitiesReportCallback
{
    readonly Action<IMFSensorActivitiesReport> onReport;
    public SensorReportCallback(Action<IMFSensorActivitiesReport> onReport) { this.onReport = onReport; }
    public int OnActivitiesReport(IMFSensorActivitiesReport report)
    {
        try { onReport(report); } catch (Exception qe) { Store.Quiet("Devices:342", qe); }
        return 0;
    }
}

[ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolume
{
    [PreserveSig] int RegisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int UnregisterControlChangeNotify(IAudioEndpointVolumeCallback notify);
    [PreserveSig] int GetChannelCount(out uint count);
    [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
    [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid ctx);
    [PreserveSig] int GetMasterVolumeLevel(out float db);
    [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
    [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
    [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
    [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
    [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float level);
    [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
    [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
}

[ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IAudioEndpointVolumeCallback
{
    [PreserveSig] int OnNotify(IntPtr data);
}

[ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key);
}

// Master volume of the default speakers. Changed fires on any thread: (level 0..1, muted, changedByAnotherApp).
class Volume : IAudioEndpointVolumeCallback, IMMNotificationClient
{
    public static Guid Context = Guid.NewGuid();
    IMMDeviceEnumerator enumerator;
    IAudioEndpointVolume endpoint;
    public event Action<float, bool, bool> Changed;
    public event Action DefaultDeviceChanged;

    public bool Init()
    {
        try
        {
            if (enumerator == null)
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                enumerator.RegisterEndpointNotificationCallback(this);
            }
            Release();
            IMMDevice device;
            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) return false;    // eRender, eMultimedia
            Guid iid = typeof(IAudioEndpointVolume).GUID;
            object o;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return false;                         // CLSCTX_ALL
            endpoint = (IAudioEndpointVolume)o;
            endpoint.RegisterControlChangeNotify(this);
            Marshal.ReleaseComObject(device);
            return true;
        }
        catch (Exception) { endpoint = null; return false; }
    }

    void Release()
    {
        if (endpoint == null) return;
        try { endpoint.UnregisterControlChangeNotify(this); Marshal.ReleaseComObject(endpoint); } catch (Exception qe) { Store.Quiet("Devices:416", qe); }
        endpoint = null;
    }

    public bool Available { get { return endpoint != null; } }

    public float Level
    {
        get { float v = 0; if (endpoint != null) endpoint.GetMasterVolumeLevelScalar(out v); return v; }
        set { if (endpoint != null) endpoint.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, value)), ref Context); }
    }

    public bool Muted
    {
        get { bool m = false; if (endpoint != null) endpoint.GetMute(out m); return m; }
        set { if (endpoint != null) endpoint.SetMute(value, ref Context); }
    }

    public int OnNotify(IntPtr data)
    {
        var context = (Guid)Marshal.PtrToStructure(data, typeof(Guid));
        bool muted = Marshal.ReadInt32(data, 16) != 0;
        float level = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, 20)), 0);
        var h = Changed;
        if (h != null) h(level, muted, context != Context);
        return 0;
    }

    public int OnDeviceStateChanged(string id, int state) { return 0; }
    public int OnDeviceAdded(string id) { return 0; }
    public int OnDeviceRemoved(string id) { return 0; }
    public int OnPropertyValueChanged(string id, IntPtr key) { return 0; }
    public int OnDefaultDeviceChanged(int flow, int role, string id)
    {
        if (flow == 0 && role == 1) { var h = DefaultDeviceChanged; if (h != null) h(); }
        return 0;
    }
}

// ---------------------------------------------------------------- Brightness (WMI)

static class Brightness
{
    static readonly object gate = new object();
    static int pending = -1;
    static bool busy;

    public static int Get()
    {
        try
        {
            using (var s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
            using (var all = s.Get())
                foreach (ManagementObject mo in all)
                    using (mo) return Convert.ToInt32(mo["CurrentBrightness"]);
        }
        catch (Exception qe) { Store.Quiet("Devices:472", qe); }
        return -1;
    }

    public static void Set(int level)
    {
        level = Math.Max(0, Math.Min(100, level));
        using (var mc = new ManagementClass("root\\WMI", "WmiMonitorBrightnessMethods", null))
        using (var all = mc.GetInstances())
            foreach (ManagementObject mo in all)
                using (mo) mo.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)level });
    }

    // Slider drags call this many times a second; only the latest value is sent.
    public static void SetLater(int level)
    {
        lock (gate)
        {
            pending = level;
            if (busy) return;
            busy = true;
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            while (true)
            {
                int v;
                lock (gate)
                {
                    v = pending;
                    pending = -1;
                    if (v < 0) { busy = false; return; }
                }
                try { Set(v); } catch (Exception qe) { Store.Quiet("Devices:505", qe); }
            }
        });
    }
}

// ---------------------------------------------------------------- Night light (undocumented CloudStore blob)

static class NightLight
{
    const string Key = @"Software\Microsoft\Windows\CurrentVersion\CloudStore\Store\DefaultAccount\Current\default$windows.data.bluelightreduction.bluelightreductionstate\windows.data.bluelightreduction.bluelightreductionstate";

    static byte[] Read()
    {
        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                return k == null ? null : k.GetValue("Data") as byte[];
        }
        catch (Exception) { return null; }
    }

    // The layout this code understands: "CB" header, a timestamp at byte 10, the inner record's
    // length at byte 18, the inner "CB" header at 19..22, and "02 01" at 23 when night light is on.
    static bool Valid(byte[] d)
    {
        return d != null && d.Length > 26 && d[0] == 0x43 && d[1] == 0x42 && d[15] == 0x2A && d[16] == 0x2B && d[17] == 0x0E
            && d[19] == 0x43 && d[20] == 0x42 && d[21] == 0x01 && d[22] == 0x00 && d.Length == d[18] + 22;
    }

    // 1 on, 0 off, -1 unknown.
    public static int State()
    {
        var d = Read();
        if (!Valid(d)) return -1;
        return d[23] == 0x02 && d[24] == 0x01 ? 1 : 0;
    }

    public static bool Set(bool on)
    {
        var d = Read();
        if (!Valid(d)) return false;
        bool now = d[23] == 0x02 && d[24] == 0x01;
        if (now == on) return true;

        var b = new List<byte>(d);
        if (on) { b.InsertRange(23, new byte[] { 0x02, 0x01 }); b[18] = (byte)(b[18] + 2); }
        else { b.RemoveRange(23, 2); b[18] = (byte)(b[18] - 2); }

        // Bump the timestamp so Windows notices the change.
        int end = 10;
        while (end < 15 && (b[end] & 0x80) != 0) end++;
        int oldLength = end - 10 + 1;
        var stamp = new List<byte>();
        ulong secs = (ulong)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        do { byte x = (byte)(secs & 0x7F); secs >>= 7; if (secs != 0) x |= 0x80; stamp.Add(x); } while (secs != 0);
        if (stamp.Count == oldLength) for (int i = 0; i < oldLength; i++) b[10 + i] = stamp[i];

        try
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key, true))
            {
                if (k == null) return false;
                k.SetValue("Data", b.ToArray(), RegistryValueKind.Binary);
            }
            return true;
        }
        catch (Exception) { return false; }
    }

    public static void Restore(byte[] original)
    {
        using (var k = Registry.CurrentUser.OpenSubKey(Key, true)) k.SetValue("Data", original, RegistryValueKind.Binary);
    }

    public static byte[] Snapshot() { return Read(); }
}

// ---------------------------------------------------------------- CPU / GPU usage and GPU temperature

class Sensors
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQuery(string source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounter(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] static extern int PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out FmtValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArray(IntPtr counter, uint format, ref uint size, ref uint count, IntPtr buffer);
    [DllImport("nvml.dll")] static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint temp);

    [StructLayout(LayoutKind.Explicit)]
    struct FmtValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }

    const uint PDH_FMT_DOUBLE = 0x200;
    IntPtr query, gpuCounter, cpuCounter, downCounter, upCounter;
    bool ready, nvmlTried, nvmlOk;
    IntPtr nvDevice;
    IntPtr buffer;
    uint bufferSize;
    readonly Dictionary<string, double> engines = new Dictionary<string, double>();

    public void Init()
    {
        if (ready) return;
        if (PdhOpenQuery(null, IntPtr.Zero, out query) != 0) return;
        PdhAddEnglishCounter(query, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out gpuCounter);
        if (PdhAddEnglishCounter(query, @"\Processor Information(_Total)\% Processor Utility", IntPtr.Zero, out cpuCounter) != 0)
            PdhAddEnglishCounter(query, @"\Processor(_Total)\% Processor Time", IntPtr.Zero, out cpuCounter);
        PdhAddEnglishCounter(query, @"\Network Interface(*)\Bytes Received/sec", IntPtr.Zero, out downCounter);
        PdhAddEnglishCounter(query, @"\Network Interface(*)\Bytes Sent/sec", IntPtr.Zero, out upCounter);
        PdhCollectQueryData(query);
        ready = true;
    }

    // cpu and gpu in percent, temp in degrees C, down and up in bytes a second; -1 means not available.
    public void Sample(out double cpu, out double gpu, out int temp, out double down, out double up)
    {
        cpu = -1; gpu = -1; temp = -1; down = -1; up = -1;
        if (!ready) Init();
        if (ready && PdhCollectQueryData(query) == 0)
        {
            FmtValue v;
            if (cpuCounter != IntPtr.Zero && PdhGetFormattedCounterValue(cpuCounter, PDH_FMT_DOUBLE, IntPtr.Zero, out v) == 0)
                cpu = Math.Max(0, Math.Min(100, v.Value));
            if (gpuCounter != IntPtr.Zero) gpu = ReadGpu();
            if (downCounter != IntPtr.Zero) down = SumAll(downCounter);
            if (upCounter != IntPtr.Zero) up = SumAll(upCounter);
        }
        temp = GpuTemp();
    }

    // Adds up every instance of a counter (all network adapters).
    double SumAll(IntPtr counter)
    {
        uint size = 0, count = 0;
        if ((uint)PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero) != 0x800007D2) return -1;
        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArray(counter, PDH_FMT_DOUBLE, ref size, ref count, buf) != 0) return -1;
            double sum = 0;
            for (int i = 0; i < count; i++)
            {
                IntPtr item = buf + i * 24;
                if (Marshal.ReadInt32(item, 8) == 0) sum += BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            }
            return sum;
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    double ReadGpu()
    {
        uint size = bufferSize, count = 0;
        int r = PdhGetFormattedCounterArray(gpuCounter, PDH_FMT_DOUBLE, ref size, ref count, buffer);
        if ((uint)r == 0x800007D2)    // PDH_MORE_DATA
        {
            if (buffer != IntPtr.Zero) Marshal.FreeHGlobal(buffer);
            bufferSize = size + 4096;
            buffer = Marshal.AllocHGlobal((int)bufferSize);
            size = bufferSize;
            r = PdhGetFormattedCounterArray(gpuCounter, PDH_FMT_DOUBLE, ref size, ref count, buffer);
        }
        if (r != 0) return -1;

        // Like Task Manager: add up each engine type per adapter, then take the busiest.
        engines.Clear();
        for (int i = 0; i < count; i++)
        {
            IntPtr item = buffer + i * 24;
            if (Marshal.ReadInt32(item, 8) != 0) continue;
            string name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(item));
            double value = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(item, 16));
            int luid = name.IndexOf("luid_", StringComparison.Ordinal);
            int phys = name.IndexOf("_phys", StringComparison.Ordinal);
            int type = name.IndexOf("engtype_", StringComparison.Ordinal);
            if (luid < 0 || phys < luid || type < 0) continue;
            string key = name.Substring(luid, phys - luid) + name.Substring(type);
            double sum;
            engines.TryGetValue(key, out sum);
            engines[key] = sum + value;
        }
        double best = 0;
        foreach (var v in engines.Values) if (v > best) best = v;
        return Math.Min(100, best);
    }

    int GpuTemp()
    {
        try
        {
            if (!nvmlTried)
            {
                nvmlTried = true;
                nvmlOk = nvmlInit_v2() == 0 && nvmlDeviceGetHandleByIndex_v2(0, out nvDevice) == 0;
            }
            uint t;
            if (nvmlOk && nvmlDeviceGetTemperature(nvDevice, 0, out t) == 0) return (int)t;
        }
        catch (Exception) { nvmlOk = false; }
        return -1;
    }
}
