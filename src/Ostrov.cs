// Ostrov: a glass Dynamic Island for Windows 11, in one exe.
//
// Ostrov.exe runs from wherever it is kept and never copies itself anywhere. On first run a setup
// window (Setup.cs) explains each part and lets the person choose: start when they sign in (a normal
// Start-up folder shortcut), a desktop shortcut, clipboard history, notification pop-ups, frosted glass
// and the Caps Lock pop-up. The tray icon switches any of these later, reopens the setup window, quits,
// or removes Ostrov. No admin rights are needed. Settings, clipboard pins and the shelf live in
// %LOCALAPPDATA%\Ostrov.
//
// Build.cmd compiles with /define:FRIENDS, which selects this opt-in behaviour. The code outside
// FRIENDS is the older self-installing variant and is not part of the published build.
//
// Extra command lines:
//   Ostrov.exe --open N                opens island tab N (0 Media, 1 Controls, 2 Stats, 3 Clipboard, 4 Shelf, 5 Timer, 6 Claude, 7 Dnes)
//   Ostrov.exe --selftest out.txt      checks media, volume, brightness, radios, sensors and notifications
//   Ostrov.exe --perftest out.txt      times every frame of opening, tab switches and closing (Perf.cs)

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("Ostrov")]
[assembly: AssemblyProduct("Ostrov")]
[assembly: AssemblyDescription("Sklenený Dynamic Island pre Windows 11")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
#if FRIENDS
[assembly: AssemblyCompany("Ostrov")]
[assembly: AssemblyCopyright("Copyright (c) 2026 Gamindu Sasmitha (WinUltra). MIT License.")]
#endif

namespace Ostrov
{
    // Everything the settings window and tray menu switch, saved as %LOCALAPPDATA%\Ostrov\settings.json.
    // Every public field is saved by name, so a new option only needs a field here (and a clamp in Clean).
    // An older settings.txt (key=value lines) is read once and replaced by settings.json.
    class Options
    {
        public bool ShortcutsMade;
#if FRIENDS
        public bool ClipboardHistory = true, Notifications = true, FrostedGlass = true, CapsLock = false, SetupDone;
        // Ostrov additions.
        public string OpenKey = "Ctrl+Alt+Space", HideKey = "Ctrl+Alt+H";
        public bool UserHidden;
        public bool GameMode = true;
        public string GameExes = "";                 // extra games, "a.exe;b.exe"
        public string Monitor = "primary";            // "primary", "mouse" or a screen's device name
        public int FocusMinutes = 25, BreakMinutes = 5, LongBreakMinutes = 15, LongBreakEvery = 4;
        public bool AutoCycle = true;
        public string TimerPresets = "1, 5, 10, 25";
        public bool ClaudeCode = true, ClaudeLimits = true;
        public bool ClipForgetSecrets = true;        // copies that look like a password or key vanish after a minute
        public bool ClaudeApprove = false;           // allow or deny Claude Code's permission requests from the island
        public int ClaudeApproveSeconds = 45;        // how long the island holds a request before the terminal asks
        public string ClaudeToken = "";              // the secret the approval hook sends, made on first run
        public bool UpdateCheck = false;             // once a day, ask GitHub for the newest release
        public string UpdateRepo = "Gxmi2006/WinUltra";
        public string UpdateSeen = "";               // the newest release already announced
        public string UpdateCheckedDay = "";
        public string UpdateUrl = "";                // a new release not opened yet (shown in the tray menu)
        public bool CalendarReminders = true;        // a pop-up before Google Calendar events
        public int CalendarReminderMinutes = 10;
#endif

        static string FilePath { get { return Path.Combine(App.DataDir, "settings.json"); } }
        static string OldFilePath { get { return Path.Combine(App.DataDir, "settings.txt"); } }

        static int Num(string s, int fallback, int min, int max)
        {
            int n;
            return int.TryParse(s, out n) ? Math.Max(min, Math.Min(max, n)) : fallback;
        }

        static int Clamp(int v, int min, int max) { return Math.Max(min, Math.Min(max, v)); }

        public static Options Load()
        {
            Options o = null;
            if (File.Exists(FilePath))
            {
                try { o = new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Options>(File.ReadAllText(FilePath, System.Text.Encoding.UTF8)); }
                catch (Exception ex) { Store.Log("settings.json: " + ex.Message); }
            }
            bool migrated = false;
            if (o == null && File.Exists(OldFilePath)) { o = LoadOld(); migrated = true; }
            if (o == null) o = new Options();
            o.Clean();
            if (migrated)
            {
                o.Save();
                try { File.Move(OldFilePath, OldFilePath + ".old"); } catch (Exception ex) { Store.Log("settings.txt: " + ex.Message); }
            }
            return o;
        }

        // Keeps every value in its range, whatever the file said.
        void Clean()
        {
#if FRIENDS
            if (string.IsNullOrEmpty(OpenKey)) OpenKey = "Ctrl+Alt+Space";
            if (string.IsNullOrEmpty(HideKey)) HideKey = "Ctrl+Alt+H";
            if (string.IsNullOrEmpty(Monitor)) Monitor = "primary";
            if (string.IsNullOrEmpty(TimerPresets)) TimerPresets = "1, 5, 10, 25";
            if (GameExes == null) GameExes = "";
            FocusMinutes = Clamp(FocusMinutes, 1, 180);
            BreakMinutes = Clamp(BreakMinutes, 1, 60);
            LongBreakMinutes = Clamp(LongBreakMinutes, 1, 90);
            LongBreakEvery = Clamp(LongBreakEvery, 2, 12);
            CalendarReminderMinutes = Clamp(CalendarReminderMinutes, 1, 60);
            ClaudeApproveSeconds = Clamp(ClaudeApproveSeconds, 10, 110);    // the hook itself gives up after 120 s
            if (string.IsNullOrEmpty(ClaudeToken) || ClaudeToken.Length < 16) ClaudeToken = NewToken();
            if (string.IsNullOrEmpty(UpdateRepo)) UpdateRepo = "Gxmi2006/WinUltra";
            if (UpdateSeen == null) UpdateSeen = "";
            if (UpdateCheckedDay == null) UpdateCheckedDay = "";
            if (UpdateUrl == null) UpdateUrl = "";
#endif
        }

        static string NewToken()
        {
            var bytes = new byte[18];
            using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            return Convert.ToBase64String(bytes).Replace('+', 'A').Replace('/', 'B');
        }

        // The settings.txt of older versions.
        static Options LoadOld()
        {
            var o = new Options();
            try
            {
                foreach (var line in File.ReadAllLines(OldFilePath))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(), value = line.Substring(eq + 1).Trim();
                    bool on = value == "1";
                    if (key == "shortcuts") o.ShortcutsMade = on;
#if FRIENDS
                    if (key == "clipboard") o.ClipboardHistory = on;
                    if (key == "notifications") o.Notifications = on;
                    if (key == "glass") o.FrostedGlass = on;
                    if (key == "capslock") o.CapsLock = on;
                    if (key == "setup") o.SetupDone = on;
                    if (key == "openkey" && value.Length > 0) o.OpenKey = value;
                    if (key == "hidekey" && value.Length > 0) o.HideKey = value;
                    if (key == "hidden") o.UserHidden = on;
                    if (key == "gamemode") o.GameMode = on;
                    if (key == "games") o.GameExes = value;
                    if (key == "monitor" && value.Length > 0) o.Monitor = value;
                    if (key == "focus") o.FocusMinutes = Num(value, 25, 1, 180);
                    if (key == "break") o.BreakMinutes = Num(value, 5, 1, 60);
                    if (key == "longbreak") o.LongBreakMinutes = Num(value, 15, 1, 90);
                    if (key == "longevery") o.LongBreakEvery = Num(value, 4, 2, 12);
                    if (key == "autocycle") o.AutoCycle = on;
                    if (key == "presets" && value.Length > 0) o.TimerPresets = value;
                    if (key == "claudecode") o.ClaudeCode = on;
                    if (key == "claudelimits") o.ClaudeLimits = on;
#endif
                }
            }
            catch (Exception ex) { Store.Log("settings.txt: " + ex.Message); }
            return o;
        }

#if FRIENDS
        // The timer's quick-start buttons, at most four whole minutes between 1 and 600.
        public int[] Presets()
        {
            var list = TimerPresets.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => Num(s, -1, -1, 600)).Where(n => n >= 1).Distinct().Take(4).ToArray();
            return list.Length > 0 ? list : new[] { 1, 5, 10, 25 };
        }

        public string[] Games()
        {
            return GameExes.Split(new[] { ';', ',', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim().ToLowerInvariant()).Where(s => s.Length > 0)
                .Select(s => s.EndsWith(".exe") ? s : s + ".exe").Distinct().ToArray();
        }
#endif

        // The tray thread and the island's thread both save, so one at a time.
        static readonly object saveGate = new object();

        public void Save()
        {
            lock (saveGate)
            {
#if FRIENDS
                GameExes = (GameExes ?? "").Replace("\r", "").Replace("\n", ";");
#endif
                Store.Save(FilePath, this);
            }
        }
    }

    static class App
    {
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        public const string IslandTitle = "Ostrov Island";
#if FRIENDS
        const string MutexName = @"Local\OstrovFriends", QuitEventName = @"Local\OstrovFriendsQuit";
#else
        const string MutexName = @"Local\Ostrov", QuitEventName = @"Local\OstrovQuit";
#endif
#if !FRIENDS
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
#endif
        static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
#if FRIENDS
        // OSTROV_DATA can point Ostrov at another data folder (handy for testing).
        public static readonly string DataDir = Environment.GetEnvironmentVariable("OSTROV_DATA") ?? Path.Combine(LocalAppData, "Ostrov");
        public static string ExePath { get { return ThisExe; } }
        static bool removeData;
#else
        public static readonly string DataDir = Path.Combine(LocalAppData, "Ostrov");
#endif
        public static readonly string InstallDir = Path.Combine(LocalAppData, "Programs", "Ostrov");
        public static string InstalledExe { get { return Path.Combine(InstallDir, "Ostrov.exe"); } }
        static string ThisExe { get { return Process.GetCurrentProcess().MainModule.FileName; } }

        public static Options Options = new Options();
        static Island island;
        static Tray tray;
        static SynchronizationContext trayThread;

        [STAThread]
        static void Main(string[] args)
        {
            SetProcessDPIAware();

            if (args.Length >= 2 && args[0] == "--selftest") { SelfTest.Run(args[1]); return; }
            if (args.Length >= 2 && args[0] == "--perftest") Island.PerfOut = Path.GetFullPath(args[1]);
            if (args.Length == 2 && args[0] == "--open")
            {
                int n;
                if (int.TryParse(args[1], out n)) OpenRunning(n);
                return;
            }

#if FRIENDS
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created) { OpenRunning(-1); return; }    // already running: just open the island
                Options = Options.Load();
                bool firstRun = !Options.SetupDone;
                if (firstRun)
                {
                    System.Windows.Forms.Application.EnableVisualStyles();
                    if (!SetupForm.Run(Options, true)) return;    // cancelled: nothing was changed
                }
                Run(firstRun);
            }
            if (removeData) FinishUninstall();
#else
            bool portable = args.Contains("--portable");
            if (!portable && !string.Equals(Path.GetFullPath(ThisExe), Path.GetFullPath(InstalledExe), StringComparison.OrdinalIgnoreCase))
            {
                Install();
                return;
            }

            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created) { OpenRunning(-1); return; }    // already running: just open the island
                Run(args.Contains("--welcome"));
            }
#endif
        }

        static void Run(bool welcome)
        {
            Options = Options.Load();

            // The tray icon runs on its own thread with a WinForms message loop;
            // the island runs on this one with WPF.
            var ready = new ManualResetEvent(false);
            var thread = new Thread(TrayThread) { IsBackground = true, Name = "Ostrov tray" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start(ready);
            ready.WaitOne(5000);

            var app = new System.Windows.Application { ShutdownMode = System.Windows.ShutdownMode.OnMainWindowClose };
            app.DispatcherUnhandledException += (s, e) => { Store.Log(e.Exception.ToString()); e.Handled = true; };
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Store.Log(e.ExceptionObject.ToString());
            island = new Island();

            // A newer copy being installed asks this one to close.
            var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
            ThreadPool.RegisterWaitForSingleObject(quit, delegate { Quit(); }, null, -1, true);

            if (welcome)
            {
                island.Loaded += delegate
                {
                    var t = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                    t.Tick += delegate { t.Stop(); island.ShowWelcome(); };
                    t.Start();
                };
            }

            app.Run(island);

            // Take the tray icon away before the process ends, or a dead icon stays in the tray.
            if (trayThread != null) trayThread.Send(delegate { if (tray != null) tray.Dispose(); }, null);
        }

        static void TrayThread(object ready)
        {
            System.Windows.Forms.Application.EnableVisualStyles();
            trayThread = new System.Windows.Forms.WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(trayThread);
            try { tray = new Tray(); }
            catch (Exception ex) { Store.Log("tray thread: " + ex); }
            ((ManualResetEvent)ready).Set();
            System.Windows.Forms.Application.Run();
        }

        public static void OnIsland(Action a) { if (island != null) island.Dispatcher.BeginInvoke(a); }

        // ---------------------------------------------------------------- tray menu actions

        public static void OpenIsland() { OnIsland(delegate { island.OpenFromTray(); }); }

#if FRIENDS
        public static bool StartsWithWindows { get { return File.Exists(Shortcut.StartupLink); } }

        public static void SetStartup(bool on)
        {
            if (on) Shortcut.Make(Shortcut.StartupLink, ThisExe); else Shortcut.Remove(Shortcut.StartupLink);
        }

        public static void SetClipboardHistory(bool on) { Options.ClipboardHistory = on; Options.Save(); OnIsland(delegate { island.SetClipboardHistory(on); }); }
        public static void SetNotifications(bool on) { Options.Notifications = on; Options.Save(); OnIsland(delegate { island.SetNotifications(on); }); }
        public static void SetFrostedGlass(bool on) { Options.FrostedGlass = on; Options.Save(); OnIsland(delegate { island.SetFrostedGlass(on); }); }
        public static void SetCapsLock(bool on) { Options.CapsLock = on; Options.Save(); OnIsland(delegate { island.SetCapsLockPopup(on); }); }

        public static void SetUserHidden(bool on) { OnIsland(delegate { island.SetUserHidden(on); }); }
        public static void GoogleChanged() { OnIsland(delegate { island.GoogleChanged(); }); }
        public static void SetMonitor(string m) { Options.Monitor = m; Options.Save(); OnIsland(delegate { island.PlaceOnScreen(true); }); }

        // Runs on the island's thread and waits for the answer (the tray and settings live on another thread).
        public static T OnIslandWait<T>(Func<T> f)
        {
            if (island == null) return default(T);
            return (T)island.Dispatcher.Invoke(f);
        }

        // Registers the island's two hotkeys. Returns the ones Windows refused (already taken), or "".
        public static void SuspendHotkeys() { OnIslandWait(() => { island.SuspendHotkeys(); return 0; }); }

        public static string ApplyHotkeys() { return OnIslandWait(() => island.ApplyHotkeys()) ?? ""; }

        // The settings window again, from the tray. Applies whatever changed.
        public static void ShowSettings()
        {
            var before = new[] { Options.ClipboardHistory, Options.Notifications, Options.FrostedGlass, Options.CapsLock };
            if (!SetupForm.Run(Options, false)) return;
            if (before[0] != Options.ClipboardHistory) SetClipboardHistory(Options.ClipboardHistory);
            if (before[1] != Options.Notifications) SetNotifications(Options.Notifications);
            if (before[2] != Options.FrostedGlass) SetFrostedGlass(Options.FrostedGlass);
            if (before[3] != Options.CapsLock) SetCapsLock(Options.CapsLock);
            string refused = ApplyHotkeys();
            if (refused.Length > 0)
                System.Windows.Forms.MessageBox.Show("Túto skratku už používa iná appka: " + refused + "\n\nVyber v Nastaveniach inú.", "Ostrov",
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            OnIsland(delegate { island.SettingsChanged(); });
        }

        public static void OpenDataFolder()
        {
            Directory.CreateDirectory(DataDir);
            Process.Start("explorer.exe", "\"" + DataDir + "\"");
        }

        public static void Uninstall()
        {
            var answer = System.Windows.Forms.MessageBox.Show(
                "Odstrániť Ostrov?\n\nPrestane sa spúšťať po prihlásení, zmaže sa odkaz na ploche a jeho nastavenia, pripnuté položky schránky a zoznam na polici. "
                + "Potom môžeš Ostrov.exe zmazať sám.",
                "Ostrov", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
            if (answer != System.Windows.Forms.DialogResult.Yes) return;
            SetStartup(false);
            Shortcut.Remove(Shortcut.DesktopLink);
            removeData = true;
            Quit();
        }

        // After the island has closed: delete the data folder and show the exe so it can be deleted.
        static void FinishUninstall()
        {
            try { if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true); } catch (Exception ex) { Store.Log("uninstall data: " + ex.Message); }
            System.Windows.Forms.MessageBox.Show("Ostrov je odstránený. Teraz môžeš zmazať Ostrov.exe.", "Ostrov",
                System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Information);
            try { Process.Start("explorer.exe", "/select,\"" + ThisExe + "\""); } catch (Exception qe) { Store.Quiet("Ostrov:402", qe); }
        }
#else
        public static bool StartsWithWindows
        {
            get
            {
                try { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("Ostrov") != null; }
                catch (Exception) { return false; }
            }
        }

        public static void SetStartup(bool on)
        {
            try
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                {
                    if (on) k.SetValue("Ostrov", "\"" + ThisExeOrInstalled() + "\"");
                    else if (k.GetValue("Ostrov") != null) k.DeleteValue("Ostrov");
                }
            }
            catch (Exception ex) { Store.Log("startup: " + ex.Message); }
        }

        static string ThisExeOrInstalled() { return File.Exists(InstalledExe) ? InstalledExe : ThisExe; }
#endif

        public static void Quit() { OnIsland(delegate { island.Close(); }); }

#if !FRIENDS
        public static void Uninstall()
        {
            var answer = System.Windows.Forms.MessageBox.Show(
                "Uninstall Ostrov?\n\nIt will stop starting with Windows, remove its shortcuts, and delete its settings, clipboard pins and shelf list.",
                "Ostrov", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question);
            if (answer != System.Windows.Forms.DialogResult.Yes) return;
            SetStartup(false);
            foreach (var link in new[] { DesktopShortcut, StartMenuShortcut })
                try { if (File.Exists(link)) File.Delete(link); } catch (Exception qe) { Store.Quiet("Ostrov:441", qe); }
            try
            {
                // Remove the files a few seconds after this process has gone.
                var cmd = "/c timeout /t 3 /nobreak >nul & rmdir /s /q \"" + InstallDir + "\" & rmdir /s /q \"" + DataDir + "\"";
                Process.Start(new ProcessStartInfo("cmd.exe", cmd) { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            }
            catch (Exception qe) { Store.Quiet("Ostrov:448", qe); }
            Quit();
        }

        // ---------------------------------------------------------------- install and update

        static void Install()
        {
            try
            {
                bool firstInstall = !File.Exists(InstalledExe);

                // Close a copy that is already running, so its file can be replaced.
                try { using (var ev = EventWaitHandle.OpenExisting(QuitEventName)) ev.Set(); } catch (Exception qe) { Store.Quiet("Ostrov:461", qe); }
                try
                {
                    using (var m = Mutex.OpenExisting(MutexName))
                    {
                        try { if (m.WaitOne(8000)) m.ReleaseMutex(); }
                        catch (AbandonedMutexException) { m.ReleaseMutex(); }
                    }
                }
                catch (Exception qe) { Store.Quiet("Ostrov:470", qe); }

                Directory.CreateDirectory(InstallDir);
                for (int attempt = 0; ; attempt++)
                {
                    try { File.Copy(ThisExe, InstalledExe, true); break; }
                    catch (IOException) { if (attempt >= 15) throw; Thread.Sleep(300); }
                }
                if (firstInstall || StartsWithWindows) SetStartup(true);

                // A desktop shortcut and a Start menu entry, made once: if you delete them they stay deleted.
                var options = Options.Load();
                if (!options.ShortcutsMade)
                {
                    MakeShortcut(DesktopShortcut);
                    MakeShortcut(StartMenuShortcut);
                    options.ShortcutsMade = true;
                    options.Save();
                }
                Process.Start(new ProcessStartInfo(InstalledExe, "--welcome") { UseShellExecute = false });
            }
            catch (Exception ex)
            {
                System.Windows.Forms.MessageBox.Show("Ostrov couldn't install itself:\n\n" + ex.Message, "Ostrov",
                    System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Warning);
            }
        }

        static string DesktopShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Ostrov.lnk"); } }
        static string StartMenuShortcut { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Ostrov.lnk"); } }

        // Uses Windows Script Host's shortcut maker, which every Windows 11 PC has.
        static void MakeShortcut(string path)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                object shell = Activator.CreateInstance(shellType);
                object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                var linkType = link.GetType();
                linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { InstalledExe });
                linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { InstallDir });
                linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { InstalledExe + ",0" });
                linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Otvoriť Ostrov" });
                linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
                Marshal.FinalReleaseComObject(link);
                Marshal.FinalReleaseComObject(shell);
            }
            catch (Exception ex) { Store.Log("shortcut: " + ex.Message); }
        }
#endif

        static void OpenRunning(int tab)
        {
            IntPtr h = Native.FindWindow(null, IslandTitle);
            if (h != IntPtr.Zero) Native.PostMessage(h, Native.RegisterWindowMessage("DynamicIslandOpenTab"), new IntPtr(tab), IntPtr.Zero);
        }
    }

    // The tray icon and its menu. Lives on the tray thread.
    class Tray : IDisposable
    {
        readonly System.Windows.Forms.NotifyIcon icon = new System.Windows.Forms.NotifyIcon();

        public Tray()
        {
            using (var s = typeof(Tray).Assembly.GetManifestResourceStream("Ostrov.ico"))
                icon.Icon = new System.Drawing.Icon(s, System.Windows.Forms.SystemInformation.SmallIconSize);
            icon.Text = "Ostrov";

#if FRIENDS
            BuildMenu();
            icon.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) App.OpenIsland(); };
            icon.Visible = true;
        }

        void BuildMenu()
        {
            var menu = new System.Windows.Forms.ContextMenuStrip();
            var open = new System.Windows.Forms.ToolStripMenuItem("Otvoriť ostrovček", null, delegate { App.OpenIsland(); }) { ShortcutKeyDisplayString = "Ctrl+Alt+Space" };
            var clip =new System.Windows.Forms.ToolStripMenuItem("História schránky", null, delegate { App.SetClipboardHistory(!App.Options.ClipboardHistory); });
            var notes = new System.Windows.Forms.ToolStripMenuItem("Upozornenia v ostrovčeku", null, delegate { App.SetNotifications(!App.Options.Notifications); });
            var glass = new System.Windows.Forms.ToolStripMenuItem("Matné sklo", null, delegate { App.SetFrostedGlass(!App.Options.FrostedGlass); });
            var caps = new System.Windows.Forms.ToolStripMenuItem("Upozornenie na Caps Lock", null, delegate { App.SetCapsLock(!App.Options.CapsLock); });
            var startup = new System.Windows.Forms.ToolStripMenuItem("Spustiť po prihlásení", null, delegate { App.SetStartup(!App.StartsWithWindows); });
            var hide = new System.Windows.Forms.ToolStripMenuItem("Skryť ostrovček", null, delegate { App.SetUserHidden(!App.Options.UserHidden); });
            var games = new System.Windows.Forms.ToolStripMenuItem("Skrývať pri hrách", null, delegate { App.Options.GameMode = !App.Options.GameMode; App.Options.Save(); });
            var monitor = new System.Windows.Forms.ToolStripMenuItem("Monitor");
            var update = new System.Windows.Forms.ToolStripMenuItem("Nová verzia na GitHube…", null, delegate
            {
                string url = App.Options.UpdateUrl;
                App.Options.UpdateUrl = "";
                App.Options.Save();
                if (url.StartsWith("https://github.com/")) try { Process.Start(url); } catch (Exception ex) { Store.Log("open update: " + ex.Message); }
            });
            menu.Items.Add(update);
            menu.Items.Add(open);
            menu.Items.Add(hide);
            menu.Items.Add(games);
            menu.Items.Add(monitor);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(clip);
            menu.Items.Add(notes);
            menu.Items.Add(glass);
            menu.Items.Add(caps);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(startup);
            menu.Items.Add("Nastavenia...", null, delegate { App.ShowSettings(); });
            menu.Items.Add("Otvoriť priečinok s dátami", null, delegate { App.OpenDataFolder(); });
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Ukončiť Ostrov", null, delegate { App.Quit(); });
            menu.Items.Add("Odstrániť Ostrov...", null, delegate { App.Uninstall(); });
            menu.Opening += delegate
            {
                open.ShortcutKeyDisplayString = App.Options.OpenKey;
                hide.ShortcutKeyDisplayString = App.Options.HideKey;
                hide.Checked = App.Options.UserHidden;
                update.Visible = App.Options.UpdateUrl.Length > 0;
                games.Checked = App.Options.GameMode;
                monitor.DropDownItems.Clear();
                var choices = new System.Collections.Generic.List<Tuple<string, string>> { Tuple.Create("primary", "Hlavný monitor"), Tuple.Create("mouse", "Ide za myšou") };
                foreach (var s in System.Windows.Forms.Screen.AllScreens) choices.Add(Tuple.Create(s.DeviceName, ScreenName(s)));
                foreach (var c in choices)
                {
                    string value = c.Item1;
                    var item = new System.Windows.Forms.ToolStripMenuItem(c.Item2, null, delegate { App.SetMonitor(value); }) { Checked = App.Options.Monitor == value };
                    monitor.DropDownItems.Add(item);
                    if (value == "mouse") monitor.DropDownItems.Add(new System.Windows.Forms.ToolStripSeparator());
                }
                clip.Checked = App.Options.ClipboardHistory;
                notes.Checked = App.Options.Notifications;
                glass.Checked = App.Options.FrostedGlass;
                caps.Checked = App.Options.CapsLock;
                startup.Checked = App.StartsWithWindows;
            };
            icon.ContextMenuStrip = menu;
#else
            var menu = new System.Windows.Forms.ContextMenuStrip();
            var open = new System.Windows.Forms.ToolStripMenuItem("Otvoriť ostrovček", null, delegate { App.OpenIsland(); }) { ShortcutKeyDisplayString = "Ctrl+Alt+Space" };
            var startup = new System.Windows.Forms.ToolStripMenuItem("Start with Windows", null, delegate { App.SetStartup(!App.StartsWithWindows); });
            menu.Items.Add(open);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add(startup);
            menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
            menu.Items.Add("Ukončiť Ostrov", null, delegate { App.Quit(); });
            menu.Items.Add("Uninstall...", null, delegate { App.Uninstall(); });
            menu.Opening += delegate { startup.Checked = App.StartsWithWindows; };
            icon.ContextMenuStrip = menu;
            icon.MouseClick += (s, e) => { if (e.Button == System.Windows.Forms.MouseButtons.Left) App.OpenIsland(); };
            icon.Visible = true;
#endif
        }

        // "Monitor 2 (1920 × 1080)", with "hlavný" on the main one.
        public static string ScreenName(System.Windows.Forms.Screen s)
        {
            int n = Array.FindIndex(System.Windows.Forms.Screen.AllScreens, x => x.DeviceName == s.DeviceName) + 1;
            return "Monitor " + n + " (" + s.Bounds.Width + " × " + s.Bounds.Height + ")" + (s.Primary ? ", hlavný" : "");
        }

        public void Dispose()
        {
            icon.Visible = false;
            icon.Dispose();
        }
    }
}
