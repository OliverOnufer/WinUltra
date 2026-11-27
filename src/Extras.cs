// Ostrov's additions to the island (the rest is WinUltra's Island.cs):
//   - a hotkey and tray item that hide or show the island by hand (remembered across restarts)
//   - game mode: the island and every pop-up stay away while a game is in front, even a windowed one
//   - which screen the island sits on: the main one, the one with the mouse, or one picked by hand
//   - Pomodoro: focus, short break, long break every few blocks, and a count of today's blocks
//   - Claude: what each Claude Code session is doing (from its hooks, sent to 127.0.0.1 only)
//     and the plan's usage limits (read by the person's own claude-limits.py script)

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Media;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

static class NativeExtra
{
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);

    // The full path of the program that owns a window, or null.
    public static string ProcessPath(IntPtr window)
    {
        uint pid;
        GetWindowThreadProcessId(window, out pid);
        if (pid == 0) return null;
        IntPtr p = OpenProcess(0x1000, false, pid);    // PROCESS_QUERY_LIMITED_INFORMATION
        if (p == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(p, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(p); }
    }
}

// The refresh rate of a screen, so animations draw as many frames as it shows (60, 120, 144 Hz...).
static class Display
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public int dmFields, dmPositionX, dmPositionY, dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public int dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettings(string device, int mode, ref DEVMODE dm);

    public static int Cached = RefreshRate();    // for small animations outside the island (sliders, buttons)

    // The current mode's rate (not the momentary one: dynamic refresh drops to 60 Hz while nothing moves).
    public static int RefreshRate(string device = null)
    {
        try
        {
            var dm = new DEVMODE();
            dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
            if (EnumDisplaySettings(string.IsNullOrEmpty(device) ? null : device, -1, ref dm) && dm.dmDisplayFrequency > 1)
                return Math.Max(60, Math.Min(165, dm.dmDisplayFrequency));
        }
        catch (Exception) { }
        return 120;
    }
}

partial class Island
{
    const string ClaudeGlyph = "";
    const string BreakGlyph = "";
    static readonly Brush ClaudeColor = UI.B("#D97757");
    static Ostrov.Options Opt { get { return Ostrov.App.Options; } }

    void InitExtras()
    {
        LoadPomodoro();
        Poll();    // hidden by hand last time, or a game already in front: hide at once
        StartClaude();
    }

    // Called after the settings window was saved.
    public void SettingsChanged()
    {
        PlaceOnScreen(true);
        lastFg = IntPtr.Zero;    // look at the game list again
        Poll();
        FillPresets();
        RenderTimer();
        StartClaude();
        UpdateCollapsed();
        if (built && tab == TabClaude) RenderClaude();
    }

    // ---------------------------------------------------------------- hotkeys

    // Registers "open" (id 1) and "hide or show" (id 3). Returns the shortcuts Windows refused.
    public string ApplyHotkeys()
    {
        var refused = new List<string>();
        Native.UnregisterHotKey(hwnd, 1);
        Native.UnregisterHotKey(hwnd, 3);
        uint mods, vk;
        if (ParseKeys(Opt.OpenKey, out mods, out vk) && !Native.RegisterHotKey(hwnd, 1, mods | 0x4000, vk)) refused.Add(Opt.OpenKey);
        if (ParseKeys(Opt.HideKey, out mods, out vk) && !Native.RegisterHotKey(hwnd, 3, mods | 0x4000, vk)) refused.Add(Opt.HideKey);
        return string.Join(", ", refused);
    }

    public void SuspendHotkeys() { Native.UnregisterHotKey(hwnd, 1); Native.UnregisterHotKey(hwnd, 3); }

    // "Ctrl+Alt+H" -> MOD_CONTROL | MOD_ALT and the H key. Needs at least one modifier.
    public static bool ParseKeys(string text, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var raw in text.Split('+'))
        {
            string part = raw.Trim();
            string low = part.ToLowerInvariant();
            if (low == "ctrl" || low == "control") mods |= 0x2;
            else if (low == "alt") mods |= 0x1;
            else if (low == "shift") mods |= 0x4;
            else if (low == "win") mods |= 0x8;
            else if (part.Length == 1 && char.IsDigit(part[0])) vk = (uint)part[0];
            else if (part.Length == 1 && char.IsLetter(part[0])) vk = (uint)char.ToUpperInvariant(part[0]);
            else
            {
                Key key;
                if (Enum.TryParse(part, true, out key)) vk = (uint)KeyInterop.VirtualKeyFromKey(key);
            }
        }
        return mods != 0 && vk != 0;
    }

    // ---------------------------------------------------------------- hiding: by hand, games, full screen

    public void SetUserHidden(bool on)
    {
        Opt.UserHidden = on;
        Opt.Save();
        forceShowUntil = DateTime.MinValue;
        if (on && mode == Mode.Expanded) Collapse();
        Poll();
        if (!on && !hidden)
        {
            var p = MakePopup("", UI.Blue, "Ostrovček je späť", false);
            p.Value.Text = Opt.HideKey + " ho skryje";
            p.Value.Foreground = UI.Dim;
            ShowPopup(p.Root, 330, PopH, 1800, false);
        }
    }

    bool ShouldHide()
    {
        if (Opt.UserHidden) return true;
        if (FullScreenInFront()) return true;
        return Opt.GameMode && GameInFront();
    }

    // Folders that game stores install into. Their launchers live elsewhere (or are listed below) and don't count.
    static readonly string[] GameFolders =
    {
        @"\steamapps\common\", @"\epic games\", @"\xboxgames\", @"\riot games\", @"\ea games\", @"\electronic arts\",
        @"\ubisoft game launcher\games\", @"\gog games\", @"\gog galaxy\games\", @"\rockstar games\", @"\battlestate games\",
        @"\program files\windowsapps\microsoft.minecraft",
    };
    static readonly string[] LauncherFolders = { @"\epic games\launcher\", @"\riot games\riot client\", @"\electronic arts\ea desktop\", @"\rockstar games\launcher\" };

    IntPtr lastFg;
    bool lastFgGame, gameNow;

    bool GameInFront()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd) return gameNow = false;
        if (fg == lastFg) return gameNow = lastFgGame;
        lastFg = fg;
        lastFgGame = false;
        string path = NativeExtra.ProcessPath(fg);
        if (path != null)
        {
            string low = path.ToLowerInvariant();
            if (Opt.Games().Contains(Path.GetFileName(low))) lastFgGame = true;
            else if (GameFolders.Any(f => low.Contains(f)) && !LauncherFolders.Any(f => low.Contains(f))) lastFgGame = true;
        }
        return gameNow = lastFgGame;
    }

    // ---------------------------------------------------------------- which screen

    Rect area = new Rect(0, 0, SystemParameters.PrimaryScreenWidth, SystemParameters.PrimaryScreenHeight);
    string areaDevice = "";

    static Forms.Screen TargetScreen()
    {
        string m = Opt.Monitor;
        if (m == "mouse") return Forms.Screen.FromPoint(Forms.Cursor.Position);
        if (m != "primary") foreach (var s in Forms.Screen.AllScreens) if (s.DeviceName == m) return s;
        return Forms.Screen.PrimaryScreen;
    }

    static double DeviceScale()
    {
        using (var g = System.Drawing.Graphics.FromHwnd(IntPtr.Zero)) return g.DpiX / 96.0;
    }

    // Puts the island at the top centre of its screen (in WPF units: the app is system-DPI aware).
    public void PlaceOnScreen(bool collapseFirst)
    {
        var s = TargetScreen();
        if (collapseFirst && s.DeviceName != areaDevice && mode == Mode.Expanded) Collapse();
        double k = DeviceScale();
        area = new Rect(s.Bounds.X / k, s.Bounds.Y / k, s.Bounds.Width / k, s.Bounds.Height / k);
        areaDevice = s.DeviceName;
#if !HIGHFPS && !LOWFPS
        Fps = Display.Cached = Display.RefreshRate(s.DeviceName);
#endif
        Top = area.Top;
        Left = area.Left + (area.Width - Width) / 2;
    }

    void FollowMouse()
    {
        if (Opt.Monitor != "mouse" || mode != Mode.Collapsed) return;
        if (Forms.Screen.FromPoint(Forms.Cursor.Position).DeviceName != areaDevice) PlaceOnScreen(false);
    }

    // ---------------------------------------------------------------- Pomodoro

    enum PomoPhase { None, Focus, Break }
    PomoPhase pomoPhase;
    int pomoBlock, pomoToday;
    string pomoDay = "";
    TextBlock pomoLabel, focusLabel;
    StackPanel presetPanel;

    static string PomoFile { get { return Path.Combine(Store.Dir, "pomodoro.txt"); } }
    static string Today { get { return DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); } }

    void LoadPomodoro()
    {
        try
        {
            var parts = File.ReadAllText(PomoFile).Trim().Split('=');
            if (parts.Length == 2 && parts[0] == Today) { pomoDay = Today; pomoToday = int.Parse(parts[1]); }
        }
        catch (Exception) { }
    }

    void CountFocusDone()
    {
        if (pomoDay != Today) { pomoDay = Today; pomoToday = 0; }
        pomoToday++;
        try { Directory.CreateDirectory(Store.Dir); File.WriteAllText(PomoFile, pomoDay + "=" + pomoToday); } catch (Exception) { }
    }

    int TodayCount() { return pomoDay == Today ? pomoToday : 0; }

    void StartPlain(int minutes)
    {
        pomoPhase = PomoPhase.None;
        pomoBlock = 0;
        focusMode = false;
        StartTimer(minutes);
    }

    Brush TimerTone() { return pomoPhase == PomoPhase.Break ? UI.Green : focusMode ? UI.Purple : UI.Orange; }
    string TimerGlyph() { return pomoPhase == PomoPhase.Break ? BreakGlyph : focusMode ? "" : ClockGlyph; }

    // When a Pomodoro phase ends, starts the next one. Returns false to let the plain "done" pop-up show.
    bool PomodoroNext()
    {
        var o = Opt;
        if (pomoPhase == PomoPhase.Focus)
        {
            CountFocusDone();
            pomoBlock++;
            if (!o.AutoCycle) { pomoPhase = PomoPhase.None; pomoBlock = 0; return false; }
            bool longBreak = pomoBlock % o.LongBreakEvery == 0;
            int minutes = longBreak ? o.LongBreakMinutes : o.BreakMinutes;
            focusMode = false;
            pomoPhase = PomoPhase.Break;
            StartTimer(minutes);
            Chime();
            Announce(BreakGlyph, UI.Green, longBreak ? "Dlhá pauza" : "Pauza", minutes + " min · dnes " + TodayCount() + "×", 4500);
            return true;
        }
        if (pomoPhase == PomoPhase.Break)
        {
            pomoPhase = PomoPhase.Focus;
            focusMode = true;
            StartTimer(o.FocusMinutes);
            Chime();
            Announce("", UI.Purple, "Späť do práce", "Focus " + o.FocusMinutes + " min", 4500);
            return true;
        }
        return false;
    }

    static void Chime()
    {
        try { new SoundPlayer(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Media\Windows Notify Calendar.wav")).Play(); }
        catch (Exception) { SystemSounds.Asterisk.Play(); }
    }

    // A pop-up, or the matching tab when the island is open. Nothing shows while hidden or in a game.
    void Announce(string glyph, Brush color, string title, string value, int ms)
    {
        RenderTimer();
        if (mode == Mode.Expanded) return;
        var p = MakePopup(glyph, color, title, false);
        p.Value.Text = value;
        p.Value.Foreground = UI.Dim;
        ShowPopup(p.Root, 340, PopH, ms, false);
    }

    void RenderPomodoro()
    {
        if (pomoLabel == null) return;
        int every = Opt.LongBreakEvery;
        int today = TodayCount();
        if (pomoPhase == PomoPhase.Focus) pomoLabel.Text = "Focus · blok " + (pomoBlock % every + 1) + "/" + every + " · dnes " + today + "×";
        else if (pomoPhase == PomoPhase.Break) pomoLabel.Text = "Pauza · dnes " + today + "× focus";
        else pomoLabel.Text = today > 0 ? "Dnes " + today + "× focus" : "Pomodoro: stlač Focus";
        pomoLabel.Foreground = pomoPhase == PomoPhase.Break ? UI.Green : pomoPhase == PomoPhase.Focus ? UI.Purple : UI.Dim;
        if (focusLabel != null) focusLabel.Text = "Focus " + Opt.FocusMinutes;
    }

    void FillPresets()
    {
        if (presetPanel == null) return;
        presetPanel.Children.Clear();
        foreach (int m in Opt.Presets())
        {
            int minutes = m;
            presetPanel.Children.Add(Pad(UI.Button(Centered(UI.Text(m + " min", 12, UI.Fg, FontWeights.SemiBold)), 56, 28, 14, UI.Card, delegate { StartPlain(minutes); })));
        }
    }

    // ---------------------------------------------------------------- Claude Code sessions

    public const int ClaudePort = 47821;
    enum ClaudeState { None, Working, Waiting, Done }

    class ClaudeSession
    {
        public string Id, Folder = "Claude Code";
        public ClaudeState State;
        public DateTime At;
    }

    readonly Dictionary<string, ClaudeSession> claudeSessions = new Dictionary<string, ClaudeSession>();
    TcpListener claudeServer;
    string claudeServerError;
    DispatcherTimer claudeTimer;

    void StartClaude()
    {
        if (Opt.ClaudeCode && claudeServer == null)
        {
            try
            {
                var server = new TcpListener(IPAddress.Loopback, ClaudePort);    // this PC only
                server.Start();
                claudeServer = server;
                claudeServerError = null;
                new Thread(ClaudeLoop) { IsBackground = true, Name = "Ostrov Claude" }.Start(server);
            }
            catch (Exception ex) { claudeServerError = "Port " + ClaudePort + " je obsadený"; Store.Log("claude server: " + ex.Message); }
        }
        else if (!Opt.ClaudeCode && claudeServer != null)
        {
            try { claudeServer.Stop(); } catch (Exception) { }
            claudeServer = null;
            claudeSessions.Clear();
        }
        if (claudeTimer == null)
        {
            claudeTimer = MakeTimer(60000, delegate { ClaudeHousekeeping(); });
            claudeTimer.Start();
        }
        FetchLimits();
    }

    void ClaudeLoop(object state)
    {
        var server = (TcpListener)state;
        while (true)
        {
            TcpClient client;
            try { client = server.AcceptTcpClient(); }
            catch (Exception) { return; }    // stopped
            ThreadPool.QueueUserWorkItem(delegate { HandleClaude(client); });
        }
    }

    static int IndexOf(byte[] data, int length, byte[] what)
    {
        for (int i = 0; i + what.Length <= length; i++)
        {
            int j = 0;
            while (j < what.Length && data[i + j] == what[j]) j++;
            if (j == what.Length) return i;
        }
        return -1;
    }

    // One hook call: POST /claude with the hook's JSON. Answers at once with an empty 200,
    // which Claude Code reads as "fine, carry on". Requires the X-Ostrov header, so a web page can't post here.
    void HandleClaude(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                var stream = client.GetStream();
                var buf = new byte[1 << 16];
                int have = 0, headEnd = -1;
                var sep = Encoding.ASCII.GetBytes("\r\n\r\n");
                while (headEnd < 0)
                {
                    if (have == buf.Length) return;    // headers too long
                    int n = stream.Read(buf, have, buf.Length - have);
                    if (n <= 0) return;
                    have += n;
                    headEnd = IndexOf(buf, have, sep);
                }
                string head = Encoding.ASCII.GetString(buf, 0, headEnd);
                bool ok = head.StartsWith("POST /claude ", StringComparison.Ordinal) && Regex.IsMatch(head, @"(?im)^x-ostrov:\s*1\s*$");
                var m = Regex.Match(head, @"(?im)^content-length:\s*(\d+)\s*$");
                int length = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                if (!ok || length > 32 << 20) { Reply(stream, "403 Forbidden"); return; }
                var body = new MemoryStream();
                body.Write(buf, headEnd + 4, have - headEnd - 4);
                while (body.Length < length)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    body.Write(buf, 0, n);
                }
                Reply(stream, "200 OK");
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
                var d = ser.DeserializeObject(Encoding.UTF8.GetString(body.ToArray())) as Dictionary<string, object>;
                if (d == null) return;
                string ev = Field(d, "hook_event_name"), id = Field(d, "session_id"), cwd = Field(d, "cwd"), kind = Field(d, "notification_type");
                Ui(delegate { OnClaudeEvent(ev, id, cwd, kind); });
            }
            catch (Exception) { }
        }
    }

    static void Reply(Stream s, string status)
    {
        var bytes = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
        s.Write(bytes, 0, bytes.Length);
    }

    static string Field(Dictionary<string, object> d, string key)
    {
        object v;
        return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
    }

    void OnClaudeEvent(string ev, string id, string cwd, string kind)
    {
        if (!Opt.ClaudeCode) return;
        if (string.IsNullOrEmpty(id)) id = "?";
        if (ev == "SessionEnd") { claudeSessions.Remove(id); AfterClaudeChange(); return; }
        ClaudeSession s;
        if (!claudeSessions.TryGetValue(id, out s)) { s = new ClaudeSession { Id = id }; claudeSessions[id] = s; }
        if (!string.IsNullOrEmpty(cwd))
        {
            string name = Path.GetFileName(cwd.TrimEnd('\\', '/'));
            s.Folder = string.IsNullOrEmpty(name) ? cwd : name;
        }
        var before = s.State;
        switch (ev)
        {
            case "UserPromptSubmit":
            case "PreToolUse":
            case "PostToolUse":
            case "SubagentStart":
                s.State = ClaudeState.Working; break;
            case "PermissionRequest":
            case "Elicitation":
                s.State = ClaudeState.Waiting; break;
            case "Notification":
                if (kind == "permission_prompt" || kind == "elicitation_dialog" || kind == "elicitation_url_dialog" || kind == "agent_needs_input") s.State = ClaudeState.Waiting;
                else if (kind == "idle_prompt" && s.State != ClaudeState.Waiting) s.State = ClaudeState.Done;
                break;
            case "Stop":
            case "StopFailure":
                s.State = ClaudeState.Done; break;
        }
        s.At = DateTime.Now;
        if (s.State == ClaudeState.Waiting && before != ClaudeState.Waiting)
            ClaudePopup(UI.Orange, "Claude čaká na teba", s.Folder, 5000);
        else if (s.State == ClaudeState.Done && before == ClaudeState.Working)
            ClaudePopup(UI.Green, "Claude dokončil", s.Folder, 3000);
        AfterClaudeChange();
    }

    void ClaudePopup(Brush color, string title, string folder, int ms)
    {
        if (mode == Mode.Expanded) return;
        var p = MakePopup(ClaudeGlyph, color, title, false);
        p.Value.Text = folder;
        p.Value.Foreground = UI.Dim;
        ShowPopup(p.Root, 380, PopH, ms, false);
    }

    void AfterClaudeChange()
    {
        UpdateCollapsed();
        if (built && mode == Mode.Expanded && tab == TabClaude) RenderClaude();
    }

    ClaudeState ClaudeStatus()
    {
        if (!Opt.ClaudeCode) return ClaudeState.None;
        if (claudeSessions.Values.Any(s => s.State == ClaudeState.Waiting)) return ClaudeState.Waiting;
        if (claudeSessions.Values.Any(s => s.State == ClaudeState.Working)) return ClaudeState.Working;
        return ClaudeState.None;
    }

    // Once a minute: forget stale sessions (a closed terminal sends no SessionEnd), refresh the limits.
    void ClaudeHousekeeping()
    {
        var now = DateTime.Now;
        foreach (var s in claudeSessions.Values.ToList())
        {
            if (s.State == ClaudeState.Working && (now - s.At).TotalMinutes > 20) s.State = ClaudeState.None;
            if (s.State != ClaudeState.Working && s.State != ClaudeState.Waiting && (now - s.At).TotalHours > 3) claudeSessions.Remove(s.Id);
        }
        FetchLimits();
        AfterClaudeChange();
    }

    // Are Ostrov's hooks in ~/.claude/settings.json?
    static bool HooksInstalled()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\settings.json");
            return File.Exists(f) && File.ReadAllText(f).Contains("127.0.0.1:" + ClaudePort);
        }
        catch (Exception) { return false; }
    }

    // ---------------------------------------------------------------- Claude usage limits

    class ClaudeLimit { public string Label; public int Percent; public DateTime Resets; }

    List<ClaudeLimit> limits;
    string limitsError;
    bool limitsBusy, limitsStale;
    DateTime nextLimits = DateTime.MinValue;    // asks at most every 5 minutes, 15 after a "too many requests"
    DateTime limitsAt = DateTime.MinValue;
    readonly Dictionary<string, int> limitWarned = new Dictionary<string, int>();

    public static string LimitsScript
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\bin\claude-limits.py"); }
    }

    // Runs the person's own claude-limits.py (it reads the Claude Code login and asks Anthropic).
    // Ostrov itself never connects to the internet or touches the login. Skipped while a game is in front.
    void FetchLimits()
    {
        if (!Opt.ClaudeLimits || limitsBusy || gameNow || (hidden && !Opt.UserHidden) || DateTime.Now < nextLimits) return;
        nextLimits = DateTime.Now.AddMinutes(5);
        string script = LimitsScript;
        if (!File.Exists(script)) { limitsError = "Skript claude-limits.py sa nenašiel"; AfterClaudeChange(); return; }
        limitsBusy = true;
        limitsAt = DateTime.Now;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null, output = null;
            try
            {
                var psi = new ProcessStartInfo("python", "-X utf8 \"" + script + "\" --json")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(30000)) { try { p.Kill(); } catch (Exception) { } error = "Skript neodpovedal"; }
                    else if (p.ExitCode != 0) error = LimitsErrorText(errTask.Result + outTask.Result);
                    else output = outTask.Result;
                }
            }
            catch (Exception) { error = "Python sa nedá spustiť"; }
            Ui(delegate
            {
                limitsBusy = false;
                if (output != null)
                {
                    bool stale;
                    var list = ParseLimits(output, out stale);
                    if (list != null) { limits = list; limitsStale = stale; limitsCachedAt = DateTime.MinValue; limitsError = null; WarnLimits(); }
                    else limitsError = "Neznámy formát limitov";
                }
                else
                {
                    limitsError = error;
                    if (error != null && error.Contains("obmedzil")) nextLimits = DateTime.Now.AddMinutes(15);
                    if (limits == null) LimitsFromCache();
                }
                AfterClaudeChange();
            });
        });
    }

    static string LimitsErrorText(string text)
    {
        if (text.Contains("expired")) return "Prihlásenie vypršalo – otvor Claude Code";
        if (text.Contains("credentials")) return "Claude Code nie je prihlásený";
        if (text.Contains("HTTP 429")) return "Anthropic dočasne obmedzil dopyty, skúsim neskôr";
        if (text.Contains("HTTP")) return "Anthropic odmietol požiadavku";
        return "Limity sa nepodarilo načítať";
    }

    // After an error: the last values the script saved, marked as old.
    void LimitsFromCache()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".cache\claude-limits.json");
            if (!File.Exists(f)) return;
            bool stale;
            var list = ParseLimits(File.ReadAllText(f), out stale);
            if (list == null) return;
            limits = list;
            limitsStale = true;
            limitsCachedAt = File.GetLastWriteTime(f);
        }
        catch (Exception) { }
    }

    DateTime limitsCachedAt;

    static List<ClaudeLimit> ParseLimits(string json, out bool stale)
    {
        stale = false;
        try
        {
            var d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            if (d == null) return null;
            object st;
            stale = d.TryGetValue("_stale", out st) && st is bool && (bool)st;
            object raw;
            if (!d.TryGetValue("limits", out raw) || !(raw is IEnumerable)) return null;
            var list = new List<ClaudeLimit>();
            foreach (var item in (IEnumerable)raw)
            {
                var l = item as Dictionary<string, object>;
                if (l == null) continue;
                string kind = Field(l, "kind");
                string label = kind == "session" ? "5 hodín" : kind == "weekly_all" ? "Týždeň" : kind == "weekly_scoped" ? "Týždeň · " + ScopedModel(l) : kind;
                double pct;
                double.TryParse(Field(l, "percent"), NumberStyles.Float, CultureInfo.InvariantCulture, out pct);
                DateTime resets = DateTime.MinValue;
                DateTimeOffset when;
                if (DateTimeOffset.TryParse(Field(l, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) resets = when.LocalDateTime;
                list.Add(new ClaudeLimit { Label = label, Percent = (int)Math.Round(pct), Resets = resets });
            }
            return list;
        }
        catch (Exception) { return null; }
    }

    static string ScopedModel(Dictionary<string, object> l)
    {
        try
        {
            var scope = l["scope"] as Dictionary<string, object>;
            var model = scope["model"] as Dictionary<string, object>;
            return Field(model, "display_name");
        }
        catch (Exception) { return "model"; }
    }

    // A pop-up the first time a limit passes 80 % and 95 %.
    void WarnLimits()
    {
        foreach (var l in limits)
        {
            int warned;
            limitWarned.TryGetValue(l.Label, out warned);
            int level = l.Percent >= 95 ? 95 : l.Percent >= 80 ? 80 : 0;
            if (level > warned)
            {
                var p = MakePopup(ClaudeGlyph, level >= 95 ? UI.Red : UI.Orange, "Claude limit " + l.Label, false);
                p.Value.Text = l.Percent + " %";
                p.Value.Foreground = level >= 95 ? UI.Red : UI.Orange;
                if (mode != Mode.Expanded) ShowPopup(p.Root, 340, PopH, 4000, false);
            }
            limitWarned[l.Label] = level;
        }
    }

    // ---------------------------------------------------------------- Claude tab

    StackPanel claudeList, limitList;

    Grid BuildClaude()
    {
        var page = UI.Columns(UI.Star, UI.Px(8), UI.Star);
        var left = new StackPanel();
        left.Children.Add(UI.Text("Claude Code", 12, UI.Dim, FontWeights.SemiBold));
        claudeList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        left.Children.Add(claudeList);
        page.Children.Add(UI.At(UI.Panel(left, new Thickness(14, 12, 14, 12)), 0));
        var right = new StackPanel();
        right.Children.Add(UI.Text("Limity plánu", 12, UI.Dim, FontWeights.SemiBold));
        limitList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        right.Children.Add(limitList);
        page.Children.Add(UI.At(UI.Panel(right, new Thickness(14, 12, 14, 12)), 2));
        return page;
    }

    static TextBlock Small(string text, Brush color)
    {
        var t = UI.Text(text, 11.5, color, FontWeights.Normal);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "práve teraz";
        if (d.TotalMinutes < 60) return "pred " + (int)d.TotalMinutes + " min";
        return "pred " + (int)d.TotalHours + " h";
    }

    static string Until(DateTime t)
    {
        var d = t - DateTime.Now;
        if (d.TotalMinutes < 1) return "teraz";
        if (d.TotalHours < 1) return "o " + (int)d.TotalMinutes + " min";
        if (d.TotalDays < 1) return "o " + (int)d.TotalHours + " h " + d.Minutes + " min";
        return "o " + (int)d.TotalDays + " d " + d.Hours + " h";
    }

    void RenderClaude()
    {
        if (claudeList == null) return;
        claudeList.Children.Clear();
        if (!Opt.ClaudeCode) claudeList.Children.Add(Small("Sledovanie je vypnuté v Nastaveniach.", UI.Dim));
        else if (claudeServerError != null) claudeList.Children.Add(Small(claudeServerError + ".", UI.Red));
        else if (!HooksInstalled()) claudeList.Children.Add(Small("Hooky v Claude Code ešte nie sú pridané. Pozri Nastavenia → Claude.", UI.Orange));
        else if (claudeSessions.Count == 0) claudeList.Children.Add(Small("Žiadna session. Keď spustíš Claude Code, objaví sa tu.", UI.Dim));
        foreach (var s in claudeSessions.Values.OrderByDescending(x => x.At).Take(4))
        {
            var row = UI.Columns(UI.Px(14), UI.Star, UI.Auto);
            row.Margin = new Thickness(0, 4, 0, 4);
            Brush color = s.State == ClaudeState.Working ? ClaudeColor : s.State == ClaudeState.Waiting ? UI.Orange : s.State == ClaudeState.Done ? UI.Green : UI.Dim;
            string state = s.State == ClaudeState.Working ? "pracuje" : s.State == ClaudeState.Waiting ? "čaká na teba" : s.State == ClaudeState.Done ? "hotovo" : "nečinný";
            row.Children.Add(UI.At(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center }, 0));
            var name = UI.Text(s.Folder, 13, UI.Fg, FontWeights.SemiBold);
            name.TextTrimming = TextTrimming.CharacterEllipsis;
            row.Children.Add(UI.At(name, 1));
            var info = UI.Text(state + " · " + Ago(s.At), 11.5, color, FontWeights.Normal);
            info.Margin = new Thickness(8, 1, 0, 0);
            row.Children.Add(UI.At(info, 2));
            claudeList.Children.Add(row);
        }

        limitList.Children.Clear();
        if (!Opt.ClaudeLimits) { limitList.Children.Add(Small("Limity sú vypnuté v Nastaveniach.", UI.Dim)); return; }
        if (limits == null)
        {
            limitList.Children.Add(Small(limitsError ?? (limitsBusy ? "Načítavam…" : "Zatiaľ nenačítané."), limitsError != null ? UI.Orange : UI.Dim));
            if (!limitsBusy) FetchLimits();
            return;
        }
        foreach (var l in limits.Take(3))
        {
            var head = UI.Columns(UI.Star, UI.Auto);
            head.Children.Add(UI.At(UI.Text(l.Label, 12.5, UI.Fg, FontWeights.SemiBold), 0));
            Brush tone = l.Percent >= 90 ? UI.Red : l.Percent >= 75 ? UI.Orange : UI.Green;
            head.Children.Add(UI.At(UI.Text(l.Percent + " %", 12.5, tone, FontWeights.SemiBold), 1));
            limitList.Children.Add(head);
            var track = new Grid { Height = 6, Margin = new Thickness(0, 4, 0, 3) };
            track.Children.Add(new Border { Background = UI.B("#2EFFFFFF"), CornerRadius = new CornerRadius(3) });
            var fill = new Border { Background = tone, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            track.SizeChanged += delegate { fill.Width = track.ActualWidth * Math.Max(0, Math.Min(100, l.Percent)) / 100.0; };
            track.Children.Add(fill);
            limitList.Children.Add(track);
            var reset = Small(l.Resets > DateTime.MinValue ? (l.Resets < DateTime.Now ? "reset už prebehol" : "reset " + Until(l.Resets)) + " (" + l.Resets.ToString("ddd HH:mm", new CultureInfo("sk-SK")) + ")" : "", UI.Dim);
            reset.Margin = new Thickness(0, 0, 0, 7);
            limitList.Children.Add(reset);
        }
        string foot = limitsStale && limitsCachedAt > DateTime.MinValue ? "staré údaje (" + Ago(limitsCachedAt) + ")" + (limitsError != null ? " · " + limitsError : "")
            : limitsError ?? (limitsStale ? "offline, staršie údaje" : "aktualizované " + Ago(limitsAt));
        limitList.Children.Add(Small(foot, limitsError != null ? UI.Orange : UI.Dim));
    }
}
