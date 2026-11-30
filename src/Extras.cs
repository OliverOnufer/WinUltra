// Ostrov's additions to the island (the rest is WinUltra's Island.cs):
//   - a hotkey and tray item that hide or show the island by hand (remembered across restarts)
//   - game mode: the island and every pop-up stay away while a game is in front, even a windowed one
//   - which screen the island sits on: the main one, the one with the mouse, or one picked by hand
//   - Pomodoro: focus, short break, long break every few blocks, and focus blocks per day (last 7 days shown)
//   - a running timer carries on after Ostrov or the PC restarts
//   (the Claude tab is in Claude.cs)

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
        catch (Exception qe) { Store.Quiet("Extras:86", qe); }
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
        RestoreTimer();
        StartUpdateCheck();
        StartGoogle();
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
        CheckForUpdate();
        UpdateCollapsed();
        if (built && tab == TabClaude) RenderClaude();
        if (built && tab == TabClipboard) RenderClips();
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
        Fps = Display.Cached = Display.RefreshRate(s.DeviceName);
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
    int pomoBlock;
    // Focus blocks done per day ("2026-11-27" -> 3), kept for 60 days in pomodoro.json.
    Dictionary<string, int> pomoDays = new Dictionary<string, int>();
    TextBlock pomoLabel, focusLabel, weekLabel;
    StackPanel presetPanel;
    Grid weekBars;

    static string PomoFile { get { return Path.Combine(Store.Dir, "pomodoro.json"); } }
    static string OldPomoFile { get { return Path.Combine(Store.Dir, "pomodoro.txt"); } }
    static string TimerFile { get { return Path.Combine(Store.Dir, "timer.json"); } }
    static string Day(DateTime d) { return d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }
    static string Today { get { return Day(DateTime.Today); } }

    void LoadPomodoro()
    {
        var saved = Store.Load<Dictionary<string, int>>(PomoFile);
        if (saved != null) pomoDays = saved;
        else if (File.Exists(OldPomoFile))
        {
            // Older versions kept only today's count, as "2026-11-27=3".
            try
            {
                var parts = File.ReadAllText(OldPomoFile).Trim().Split('=');
                int n;
                if (parts.Length == 2 && int.TryParse(parts[1], out n)) pomoDays[parts[0]] = n;
                SavePomodoro();
                File.Move(OldPomoFile, OldPomoFile + ".old");
            }
            catch (Exception ex) { Store.Log("pomodoro.txt: " + ex.Message); }
        }
    }

    void SavePomodoro()
    {
        string oldest = Day(DateTime.Today.AddDays(-60));
        foreach (var k in pomoDays.Keys.Where(k => string.CompareOrdinal(k, oldest) < 0).ToList()) pomoDays.Remove(k);
        Store.Save(PomoFile, pomoDays);
    }

    void CountFocusDone()
    {
        pomoDays[Today] = TodayCount() + 1;
        SavePomodoro();
        RenderWeek();
    }

    int CountOn(DateTime day) { int n; return pomoDays.TryGetValue(Day(day), out n) ? n : 0; }
    int TodayCount() { return CountOn(DateTime.Today); }

    // ---- the running timer, kept in timer.json so it carries on after a restart

    public class SavedTimer
    {
        public bool Running { get; set; }
        public bool Paused { get; set; }
        public string End { get; set; }          // round-trip local time
        public double LeftSeconds { get; set; }
        public string Phase { get; set; }
        public int Block { get; set; }
        public bool Focus { get; set; }
    }

    void SaveTimerState()
    {
        if (!timerRunning) { try { if (File.Exists(TimerFile)) File.Delete(TimerFile); } catch (Exception ex) { Store.Log("timer.json: " + ex.Message); } return; }
        Store.Save(TimerFile, new SavedTimer
        {
            Running = true, Paused = timerPaused, End = timerEnd.ToString("o", CultureInfo.InvariantCulture),
            LeftSeconds = timerLeft.TotalSeconds, Phase = pomoPhase.ToString(), Block = pomoBlock, Focus = focusMode,
        });
    }

    // At start: a timer that was running goes on. One that ran out while Ostrov was off just says so.
    void RestoreTimer()
    {
        var t = Store.Load<SavedTimer>(TimerFile);
        if (t == null || !t.Running) return;
        DateTime end;
        if (!DateTime.TryParse(t.End, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out end)) return;
        PomoPhase phase;
        if (!Enum.TryParse(t.Phase, out phase)) phase = PomoPhase.None;
        if (t.Paused || end > DateTime.Now)
        {
            pomoPhase = phase;
            pomoBlock = t.Block;
            focusMode = t.Focus;
            timerRunning = true;
            timerPaused = t.Paused;
            timerEnd = end;
            timerLeft = TimeSpan.FromSeconds(Math.Max(0, t.LeftSeconds));
            UpdateTickRate();
            UpdateCollapsed();
            return;
        }
        SaveTimerState();    // timerRunning is false: removes the file
        if ((DateTime.Now - end).TotalHours < 12)
            Later(2500, delegate { Announce(ClockGlyph, UI.Orange, phase == PomoPhase.Focus ? "Focus skončil" : "Časovač skončil", "o " + end.ToString("HH:mm") + ", kým Ostrov nebežal", 5000); });
    }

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
        ShowPopup(p.Root, 380, PopH, ms, false);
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

    // Seven small bars under the stopwatch: focus blocks per day, today on the right.
    UIElement BuildWeek()
    {
        var s = new StackPanel { Margin = new Thickness(14, 12, 14, 0) };
        weekLabel = UI.Text("", 11.5, UI.Dim, FontWeights.SemiBold);
        weekLabel.HorizontalAlignment = HorizontalAlignment.Center;
        s.Children.Add(weekLabel);
        weekBars = new Grid { Height = 46, Margin = new Thickness(0, 6, 0, 0) };
        for (int i = 0; i < 7; i++) weekBars.ColumnDefinitions.Add(new ColumnDefinition { Width = UI.Star });
        s.Children.Add(weekBars);
        RenderWeek();
        return s;
    }

    void RenderWeek()
    {
        if (weekBars == null) return;
        weekBars.Children.Clear();
        var sk = new CultureInfo("sk-SK");
        var days = Enumerable.Range(0, 7).Select(i => DateTime.Today.AddDays(i - 6)).ToList();
        int max = Math.Max(1, days.Max(d => CountOn(d)));
        int total = days.Sum(d => CountOn(d));
        for (int i = 0; i < 7; i++)
        {
            int n = CountOn(days[i]);
            var col = new Grid();
            col.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
            col.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bar = new Border
            {
                Width = 12, Height = Math.Max(3, 30.0 * n / max), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Bottom,
                Background = n == 0 ? UI.B("#26FFFFFF") : i == 6 ? UI.Purple : UI.B("#8C9F7BFF"),
                ToolTip = days[i].ToString("dddd d. M.", sk) + ": " + n + "× focus",
            };
            col.Children.Add(UI.Row(bar, 0));
            var letter = UI.Text(days[i].ToString("ddd", sk).Substring(0, 2), 10, i == 6 ? UI.Fg : UI.Dim, FontWeights.Normal);
            letter.HorizontalAlignment = HorizontalAlignment.Center;
            letter.Margin = new Thickness(0, 3, 0, 0);
            col.Children.Add(UI.Row(letter, 1));
            weekBars.Children.Add(UI.At(col, i));
        }
        weekLabel.Text = "7 dní: " + total + "× focus";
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
}
