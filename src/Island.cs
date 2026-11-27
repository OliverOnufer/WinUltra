// Ostrov: the island. A thin glowing line at the top centre of the screen that grows into
// a pill for music, timers, charging, volume and notifications. Hover it (or press the open shortcut)
// to open the tabs. Started by Ostrov.cs. This file: the window, its states and animation, the
// collapsed pill, pop-ups and notifications. The tabs live in Tabs.cs, Clipboard.cs, Shelf.cs, Timer.cs
// and Claude.cs; Ostrov's own additions in Extras.cs, ClipboardExtras.cs and Updates.cs.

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

partial class Island : Window
{
    // Sizes are in WPF units (1.25 screen pixels each on this laptop).
    const double LineW = 124, LineH = 6, PillW = 236, PillH = 34, PopW = 340, PopH = 44, NoteW = 392, NoteH = 62;
    const double ExpW = 520, ExpH = 262, WinW = 580, Gap = 5, SmallWinH = 84, BigWinH = ExpH + 40;
    const int TabMedia = 0, TabControls = 1, TabStats = 2, TabClipboard = 3, TabShelf = 4, TabTimer = 5, TabClaude = 6, TabToday = 7, TabCount = 8;
    // Animations draw as many frames as the island's screen shows (60, 120, 144 Hz...), see PlaceOnScreen.
    static int Fps = Display.RefreshRate();
    const string ClockGlyph = "";

    enum Mode { Collapsed, Popup, Expanded }
    Mode mode = Mode.Collapsed;
    int animGen;
    IntPtr hwnd;
    uint openMessage;
    uint fmtExclude, fmtCanInclude, fmtViewerIgnore;

    readonly Grid root = new Grid();
    readonly Border island = new Border();
    readonly Border hitStrip = new Border();
    readonly Border lineGlow = new Border();
    readonly Grid aurora = new Grid();
    readonly Border rimOverlay = new Border();
    readonly Border baseLayer = new Border();
    readonly Border pillBadge = UI.GlassBadge(24, 12);
    readonly Grid glass = new Grid();
    readonly ImageBrush glassBrush = new ImageBrush { Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute };
    readonly RadialGradientBrush auroraA, auroraB;
    readonly RectangleGeometry clip = new RectangleGeometry();
    readonly Grid collapsedLayer = new Grid(), popupLayer = new Grid(), expandedLayer = new Grid();
    bool built;
    DispatcherTimer hoverTimer, leaveTimer, popupTimer, pollTimer, tickTimer, trimTimer, clipTimer, noteTimer, tabHoverTimer;
    int tabHoverTarget = -1;
    System.Threading.Timer sensorTimer;
    bool pinnedOpen, dragInside, draggingOut, hidden, lineMode = true;
    DateTime pinnedAt, forceShowUntil, ignoreClipUntil;
    int clipAttempts;

    // collapsed status
    readonly Border pillArt = new Border { Width = 22, Height = 22, CornerRadius = new CornerRadius(6) };
    readonly TextBlock pillIcon = UI.Icon("", 12.8, UI.Fg);
    readonly TextBlock pillText = UI.Text("", 14, UI.Fg, FontWeights.SemiBold);
    readonly StackPanel pillBars = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    bool barsRunning;

    // tabs
    readonly Border[] tabButtons = new Border[TabCount];
    readonly TextBlock[] tabLabels = new TextBlock[TabCount];
    readonly Grid[] pages = new Grid[TabCount];
    int tab;
    TextBlock batteryLabel;

    // media page
    Border artBig;
    TextBlock mediaApp, mediaTitle, mediaArtist, playGlyph, posText, durText;
    Grid progressRow;
    Border progressFill;

    // controls page
    Border wifiTile, btTile, nightTile, muteTile;
    VerticalBarSlider brightSlider, volSlider;

    // stats page
    Graph cpuGraph, gpuGraph, netGraph;
    TextBlock netDown, netUp;
    TextBlock cpuValue, gpuValue, battBig, battStatus;
    Border battFill;

    // media state
    MediaManager mediaManager;
    MediaSession session;
    bool playing;
    string mediaKey, title, artist, appName;
    ImageSource artwork;
    Color tint = Color.FromRgb(0x4A, 0x6C, 0xFF);
    int mediaVersion;
    Windows.Foundation.TypedEventHandler<MediaSession, Windows.Media.Control.MediaPropertiesChangedEventArgs> propsHandler;
    Windows.Foundation.TypedEventHandler<MediaSession, Windows.Media.Control.PlaybackInfoChangedEventArgs> playbackHandler;

    // controls
    readonly Volume volume = new Volume();

    // camera and microphone dot
    readonly PrivacyWatch privacy = new PrivacyWatch();
    readonly System.Windows.Shapes.Ellipse privacyDot = new System.Windows.Shapes.Ellipse { Width = 11, Height = 11, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly TranslateTransform privacyShift = new TranslateTransform();
    // A soft glow around the dot, so it stands out next to the bright line (camera green, microphone orange).
    readonly System.Windows.Media.Effects.DropShadowEffect privacyGlow = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 14, ShadowDepth = 0, Opacity = 0.95, Color = Color.FromRgb(0x30, 0xD1, 0x58) };
    bool privacyPulsing;
    List<string> camApps = new List<string>(), micApps = new List<string>();
    TextBlock privacyLabel;
    DispatcherTimer privacyTimer;

    // Bluetooth connect pop-ups
    const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    readonly List<Windows.Devices.Enumeration.DeviceWatcher> btWatchers = new List<Windows.Devices.Enumeration.DeviceWatcher>();
    readonly Dictionary<string, string> btNames = new Dictionary<string, string>();
    int btCompleted;
    string lastBtName;
    DateTime lastBtAt;

    // brightness keys and Caps Lock
    ManagementEventWatcher brightWatcher;
    DateTime ownBrightnessUntil;
    Popup brightPopupCache;
    readonly IntPtr rawBuffer = Marshal.AllocHGlobal(64);

    // clipboard picker hotkey
    bool pickerMode;
    IntPtr pasteTarget;
    string pickerKeys = "";

    // focus timer
    bool focusMode;
    Radio wifi, bluetooth;
    readonly Sensors sensors = new Sensors();
    readonly object sensorGate = new object();

    // power
    bool onAc, wasOnAc;
    int batteryPercent = -1, lowWarned = 101;

    // notifications
    Windows.UI.Notifications.Management.UserNotificationListener listener;
    HashSet<uint> seenNotes;
    bool notePolling;

    // clipboard
    readonly List<Clip> clips = new List<Clip>();
    StackPanel clipList;
    TextBlock clipCount;

    // shelf
    readonly List<ShelfItem> shelf = new List<ShelfItem>();
    StackPanel shelfList;
    Point dragStart;
    ShelfItem dragCandidate;

    // timer and stopwatch
    bool timerRunning, timerPaused;
    DateTime timerEnd;
    TimeSpan timerLeft;
    int customMinutes = 15;
    readonly Stopwatch stopwatch = new Stopwatch();
    TextBlock timerText, timerPauseLabel, swText, swStartLabel, customLabel;
    Popup volumePopupCache;

    class Popup { public Grid Root; public Border Fill; public TextBlock Value; public TextBlock Glyph; }

    public Island()
    {
        Title = Ostrov.App.IslandTitle;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        Width = WinW;
        Height = SmallWinH;
        PlaceOnScreen(false);
        FontFamily = UI.TextFont;
        UseLayoutRounding = true;
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        TextOptions.SetTextHintingMode(this, TextHintingMode.Fixed);

        // Every pixel of the island is opaque: this screen blends see-through layered-window
        // pixels in linear light, which washes dark glass out. The glass is a blurred copy of
        // the screen behind (see Backdrop) under a dark tint, with a bright rim on top.
        island.HorizontalAlignment = HorizontalAlignment.Center;
        island.VerticalAlignment = VerticalAlignment.Top;
        island.Margin = new Thickness(0, Gap, 0, 0);
        island.Width = LineW;
        island.Height = LineH;
        // The solid dark base is its own layer, faded out while the glass shows: painted as the
        // island's background it left a dark fringe round the anti-aliased edge of the glass.
        baseLayer.Background = new LinearGradientBrush(Color.FromRgb(0x1C, 0x1C, 0x24), Color.FromRgb(0x07, 0x07, 0x0A), 90);
        baseLayer.IsHitTestVisible = false;
        island.Background = Brushes.Transparent;
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x9A, 255, 255, 255), 0));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, 255, 255, 255), 0.45));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x10, 255, 255, 255), 0.7));
        rim.GradientStops.Add(new GradientStop(Color.FromArgb(0x55, 255, 255, 255), 1));
        // The bright rim is drawn just inside the shape: on the edge itself the rounded clip
        // cut it in half along the curves, which made the corners look stepped.
        rimOverlay.BorderBrush = rim;
        rimOverlay.BorderThickness = new Thickness(1);
        rimOverlay.Margin = new Thickness(0.75);
        rimOverlay.IsHitTestVisible = false;
        rimOverlay.Opacity = 0;

        glass.Children.Add(new Border { Background = glassBrush });
        var tintBrush = new LinearGradientBrush(Color.FromArgb(0x8C, 0x10, 0x10, 0x16), Color.FromArgb(0xB8, 0x08, 0x08, 0x0C), 90);
        glass.Children.Add(new Border { Background = tintBrush });
        glass.Opacity = 0;
        glass.IsHitTestVisible = false;
        RenderOptions.SetBitmapScalingMode(glass, BitmapScalingMode.Linear);
        island.Clip = clip;
        island.SizeChanged += delegate { Reshape(); };

        auroraA = Glow(tint);
        auroraB = Glow(Color.FromRgb(0xB0, 0x4B, 0xFF));
        aurora.Children.Add(new Border { Width = 360, Height = 240, Background = auroraA, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(-120, -110, 0, 0) });
        aurora.Children.Add(new Border { Width = 380, Height = 260, Background = auroraB, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -150, -140) });
        aurora.Opacity = 0;
        aurora.IsHitTestVisible = false;

        // The idle state: a thin line with a soft blue-violet-pink sheen.
        var lineBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 0) };
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0x6F, 0x8C, 0xFF), 0));
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0xB9, 0x7C, 0xFF), 0.5));
        lineBrush.GradientStops.Add(new GradientStop(Color.FromRgb(0xFF, 0x8F, 0xCF), 1));
        lineBrush.Freeze();
        lineGlow.Background = lineBrush;
        lineGlow.IsHitTestVisible = false;

        var sheen = new Border { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top, Height = 60 };
        sheen.Background = new LinearGradientBrush(Color.FromArgb(0x16, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);

        var layers = new Grid();
        layers.Children.Add(baseLayer);
        layers.Children.Add(glass);
        layers.Children.Add(aurora);
        layers.Children.Add(sheen);
        layers.Children.Add(lineGlow);
        layers.Children.Add(collapsedLayer);
        layers.Children.Add(popupLayer);
        layers.Children.Add(expandedLayer);
        layers.Children.Add(rimOverlay);
        island.Child = layers;

        // The line is too thin to aim at, so an invisible strip around it catches the mouse.
        hitStrip.Width = 200;
        hitStrip.Height = 16;
        hitStrip.VerticalAlignment = VerticalAlignment.Top;
        hitStrip.HorizontalAlignment = HorizontalAlignment.Center;
        hitStrip.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        root.Children.Add(hitStrip);
        root.Children.Add(island);
        privacyDot.RenderTransform = privacyShift;
        privacyDot.Effect = privacyGlow;
        root.Children.Add(privacyDot);
        root.AllowDrop = true;
        Content = root;

        hoverTimer = MakeTimer(120, delegate { hoverTimer.Stop(); if (!HoldingApproval) Expand(false); });
        leaveTimer = MakeTimer(380, delegate { leaveTimer.Stop(); MaybeCollapse(); });
        popupTimer = MakeTimer(2000, delegate { popupTimer.Stop(); EndPopup(); });
        pollTimer = MakeTimer(500, delegate { Poll(); });
        tickTimer = MakeTimer(1000, delegate { Tick(); });
        trimTimer = MakeTimer(3000, delegate { trimTimer.Stop(); if (mode != Mode.Expanded) Native.TrimMemory(); });
        clipTimer = MakeTimer(90, delegate { clipTimer.Stop(); ReadClipboard(); });
        noteTimer = MakeTimer(3000, delegate { PollNotifications(); });
        privacyTimer = MakeTimer(300, delegate { privacyTimer.Stop(); UpdatePrivacy(); });
        MakeTimer(2000, delegate { UpdatePrivacy(); }).Start();    // microphone sessions
        tabHoverTimer = MakeTimer(140, delegate { tabHoverTimer.Stop(); if (mode == Mode.Expanded && tabHoverTarget >= 0) SelectTab(tabHoverTarget); });

        BuildCollapsed();
        foreach (var layer in new[] { collapsedLayer, popupLayer, expandedLayer })
        {
            layer.Visibility = Visibility.Collapsed;
            layer.Opacity = 0;
            layer.RenderTransformOrigin = new Point(0.5, 0);
            layer.RenderTransform = new ScaleTransform(1, 1);
        }

        root.MouseEnter += delegate
        {
            leaveTimer.Stop();
            pinnedOpen = false;
            if (mode != Mode.Expanded && !HoldingApproval) hoverTimer.Start();
        };
        root.MouseLeave += delegate
        {
            hoverTimer.Stop();
            if (mode == Mode.Expanded) leaveTimer.Start();
        };
        root.MouseLeftButtonUp += delegate { if (mode != Mode.Expanded && !HoldingApproval) Expand(false); };
        root.DragEnter += OnDragOver;
        root.DragOver += OnDragOver;
        root.DragLeave += delegate { dragInside = false; leaveTimer.Stop(); leaveTimer.Start(); };
        root.Drop += OnDrop;

        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closed += delegate { Cleanup(); };
        Deactivated += delegate { if (typing) StopTyping(false); };
        SystemEvents.DisplaySettingsChanged += delegate
        {
            Dispatcher.BeginInvoke(new Action(delegate
            {
                PlaceOnScreen(true);
            }));
        };
    }

    static RadialGradientBrush Glow(Color c)
    {
        var b = new RadialGradientBrush();
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, c.R, c.G, c.B), 0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x18, c.R, c.G, c.B), 0.55));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1));
        return b;
    }

    void SetTint(Color c)
    {
        tint = c;
        var a = new ColorAnimation(Color.FromArgb(0x50, c.R, c.G, c.B), TimeSpan.FromMilliseconds(600));
        auroraA.GradientStops[0].BeginAnimation(GradientStop.ColorProperty, a);
        auroraA.GradientStops[1].BeginAnimation(GradientStop.ColorProperty, new ColorAnimation(Color.FromArgb(0x18, c.R, c.G, c.B), TimeSpan.FromMilliseconds(600)));
        auroraA.GradientStops[2].Color = Color.FromArgb(0, c.R, c.G, c.B);
    }

    DispatcherTimer MakeTimer(int ms, EventHandler tick)
    {
        var t = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += tick;
        return t;
    }

    void Later(int ms, Action action)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += delegate { t.Stop(); action(); };
        t.Start();
    }

    void Ui(Action a) { Dispatcher.BeginInvoke(a); }

    // Sizes the (mostly see-through) window around the island, keeping it centred.
    void Resize(double w, double h)
    {
        if (Math.Abs(Width - w) > 0.5) { Width = w; Left = area.Left + (area.Width - w) / 2; }
        if (Math.Abs(Height - h) > 0.5) Height = h;
    }

    void Reshape()
    {
        double w = island.ActualWidth, h = island.ActualHeight;
        double r = Math.Min(h / 2, 28);
        island.CornerRadius = new CornerRadius(r);
        clip.Rect = new Rect(0, 0, w, h);
        clip.RadiusX = r;
        clip.RadiusY = r;
        // Keep the glass pinned to the screen while the island grows around it.
        glassBrush.Viewport = new Rect((w - ExpW) / 2, 0, ExpW, ExpH);
        rimOverlay.CornerRadius = new CornerRadius(Math.Max(0, r - 0.75));
        // The camera/mic dot rides just right of the island, like the iPhone's.
        privacyShift.X = w / 2 + 14;
        privacyDot.Margin = new Thickness(0, Gap + h / 2 - 5.5, 0, 0);
    }

    // The solid base hides under the glass, unless frosted glass is switched off.
    double BaseUnderGlass
    {
        get
        {
#if FRIENDS
            return Ostrov.App.Options.FrostedGlass ? 0 : 1;
#else
            return 0;
#endif
        }
    }

    // Takes a fresh blurred copy of the screen where the open panel will be.
    void CaptureBackdrop()
    {
#if FRIENDS
        if (!Ostrov.App.Options.FrostedGlass) { glassBrush.ImageSource = null; return; }
#endif
        try
        {
            var source = PresentationSource.FromVisual(this);
            if (source == null) return;
            double s = source.CompositionTarget.TransformToDevice.M11;
            int x = (int)Math.Round((area.Left + (area.Width - ExpW) / 2) * s), y = (int)Math.Round((Top + Gap) * s);
            glassBrush.ImageSource = Backdrop.Capture(x, y, (int)Math.Round(ExpW * s), (int)Math.Round(ExpH * s));
        }
        catch (Exception ex) { Store.Log("backdrop: " + ex.Message); }
    }

    // ---------------------------------------------------------------- window setup

    void OnSourceInitialized(object sender, EventArgs e)
    {
        hwnd = new WindowInteropHelper(this).Handle;
        int ex = Native.GetWindowLong(hwnd, -20);
        Native.SetWindowLong(hwnd, -20, ex | 0x08000000 | 0x80);    // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        HwndSource.FromHwnd(hwnd).AddHook(WndProc);
        ApplyHotkeys();    // open (Ctrl+Alt+Space) and hide (Ctrl+Alt+H) by default, see Extras.cs
        // The clipboard picker. Not Ctrl+Alt+V, which is Paste Special in Word.
        if (Native.RegisterHotKey(hwnd, 2, 0x0008 | 0x0004 | 0x4000, 0x56)) pickerKeys = "Win+Shift+V";
        else if (Native.RegisterHotKey(hwnd, 2, 0x0001 | 0x0002 | 0x0004 | 0x4000, 0x56)) pickerKeys = "Ctrl+Alt+Shift+V";
#if !FRIENDS
        // Keyboard input in the background, only to notice Caps Lock (RIDEV_INPUTSINK).
        var kb = new[] { new Native.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = 0x100, Target = hwnd } };
        Native.RegisterRawInputDevices(kb, 1, (uint)Marshal.SizeOf(typeof(Native.RAWINPUTDEVICE)));
#endif
        openMessage = Native.RegisterWindowMessage("DynamicIslandOpenTab");
        fmtExclude = Native.RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
        fmtCanInclude = Native.RegisterClipboardFormat("CanIncludeInClipboardHistory");
        fmtViewerIgnore = Native.RegisterClipboardFormat("Clipboard Viewer Ignore");
#if FRIENDS
        if (Ostrov.App.Options.ClipboardHistory) Native.AddClipboardFormatListener(hwnd);
#else
        Native.AddClipboardFormatListener(hwnd);
#endif
    }

    void OnLoaded(object sender, EventArgs e)
    {
        LoadClips();
        LoadShelf();
        InitMedia();
        InitRadios();
        InitPower();
#if FRIENDS
        if (Ostrov.App.Options.Notifications) InitNotifications();
        if (Ostrov.App.Options.CapsLock) SetCapsLockPopup(true);
#else
        InitNotifications();
#endif
        volume.Changed += (level, muted, external) => Ui(delegate { OnVolumeChanged(level, muted, external); });
        volume.DefaultDeviceChanged += () => Ui(delegate { volume.Init(); });
        volume.Init();
        pollTimer.Start();
        InitExtras();
        ApplyCollapsed(false);
        try { privacy.Changed += () => Ui(delegate { privacyTimer.Stop(); privacyTimer.Start(); }); privacy.Start(); UpdatePrivacy(); }
        catch (Exception ex) { Store.Log("privacy: " + ex.Message); }
        InitBluetoothWatch();
        InitBrightnessWatch();
        Later(8000, delegate { if (mode != Mode.Expanded) Native.TrimMemory(); });
    }

    // ---------------------------------------------------------------- called from the tray menu

    public void OpenFromTray() { OpenPinned(-1); }

#if FRIENDS
    const string PickerHint = " otvorí tento zoznam";

    public void SetClipboardHistory(bool on)
    {
        if (on) Native.AddClipboardFormatListener(hwnd);
        else { Native.RemoveClipboardFormatListener(hwnd); clips.RemoveAll(c => !c.Pinned); RenderClips(); }
    }

    public void SetNotifications(bool on)
    {
        if (!on) { noteTimer.Stop(); return; }
        if (listener == null) InitNotifications(); else noteTimer.Start();
    }

    // Checks whether the Caps Lock light changed, a few times a second, only while this is switched on.
    DispatcherTimer capsTimer;
    bool capsWasOn;

    public void SetCapsLockPopup(bool on)
    {
        if (capsTimer == null)
        {
            capsTimer = MakeTimer(350, delegate
            {
                bool now = (Native.GetKeyState(0x14) & 1) != 0;
                if (now != capsWasOn) { capsWasOn = now; ShowCapsLock(); }
            });
        }
        capsWasOn = (Native.GetKeyState(0x14) & 1) != 0;
        if (on) capsTimer.Start(); else capsTimer.Stop();
    }

    public void SetFrostedGlass(bool on) { if (!on) glassBrush.ImageSource = null; }
#else
    const string PickerHint = " vloží odtiaľto";
#endif

    public void ShowWelcome()
    {
        var p = MakePopup("\uE945", UI.Purple, "Ostrov beží", false);
        p.Value.Text = "Prejdi myšou na čiaru";
        p.Value.Foreground = UI.Dim;
        ShowPopup(p.Root, 380, PopH, 4500, true);
    }

    void Cleanup()
    {
        try
        {
            Native.UnregisterHotKey(hwnd, 1);
            Native.UnregisterHotKey(hwnd, 2);
            if (brightWatcher != null) brightWatcher.Stop();
            foreach (var bw in btWatchers) bw.Stop();
            Native.RemoveClipboardFormatListener(hwnd);
        }
        catch (Exception) { }
    }

    IntPtr WndProc(IntPtr h, int msg, IntPtr w, IntPtr l, ref bool handled)
    {
        if (msg == 0x0312 && w.ToInt32() == 1)    // WM_HOTKEY
        {
            if (mode == Mode.Expanded) Collapse(); else OpenPinned(-1);
            handled = true;
        }
        else if (msg == 0x0312 && w.ToInt32() == 3)    // hide or show the island
        {
            SetUserHidden(!Ostrov.App.Options.UserHidden);
            handled = true;
        }
        else if (msg == 0x0312 && w.ToInt32() == 2)    // the clipboard picker hotkey
        {
            pasteTarget = Native.GetForegroundWindow();
            pickerMode = true;
            OpenPinned(TabClipboard);
            if (clipSearch != null) StartTyping();    // type to filter, Enter copies the first match
            handled = true;
        }
#if !FRIENDS
        else if (msg == 0x00FF)    // WM_INPUT: only Caps Lock matters
        {
            uint size = 64;
            if (Native.GetRawInputData(l, 0x10000003, rawBuffer, ref size, 24) != unchecked((uint)-1) && Marshal.ReadInt32(rawBuffer) == 1)
            {
                int flags = Marshal.ReadInt16(rawBuffer, 26), vk = Marshal.ReadInt16(rawBuffer, 30);
                if (vk == 0x14 && (flags & 1) == 1) Later(40, ShowCapsLock);
            }
        }
#endif
        else if (msg == 0x031D)    // WM_CLIPBOARDUPDATE
        {
            clipAttempts = 0;
            clipTimer.Stop();
            clipTimer.Start();
        }
        else if (openMessage != 0 && msg == (int)openMessage)
        {
            OpenPinned(w.ToInt32());
            handled = true;
        }
        return IntPtr.Zero;
    }

    void OpenPinned(int tabIndex)
    {
        forceShowUntil = DateTime.Now.AddSeconds(10);
        if (hidden) { hidden = false; Show(); }
        Expand(true);
        if (tabIndex >= 0 && tabIndex < TabCount) SelectTab(tabIndex);
    }

    // ---------------------------------------------------------------- states and animation

    static DoubleAnimation Anim(double to, double ms, IEasingFunction ease, double delayMs)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = ease, BeginTime = TimeSpan.FromMilliseconds(delayMs) };
        Timeline.SetDesiredFrameRate(a, Fps);
        return a;
    }

    void AnimateTo(double w, double h, bool bouncy, Action done)
    {
        int gen = ++animGen;
        double ms = bouncy ? 620 : 520;
        IEasingFunction ease = bouncy ? (IEasingFunction)Spring.Bouncy : Spring.Soft;
        var aw = Anim(w, ms, ease, 0);
        var ah = Anim(h, ms, ease, 0);
        ah.Completed += delegate
        {
            if (gen != animGen) return;
            // Hold the final size without keeping the animation clocks alive.
            island.BeginAnimation(WidthProperty, null);
            island.BeginAnimation(HeightProperty, null);
            island.Width = w;
            island.Height = h;
            if (done != null) done();
        };
        island.BeginAnimation(WidthProperty, aw);
        island.BeginAnimation(HeightProperty, ah);
    }

    // Content fades in while growing from 94% to full size, so it seems to bloom out of the island.
    void ShowLayer(Grid layer, int delayMs)
    {
        layer.Visibility = Visibility.Visible;
        layer.IsHitTestVisible = true;
        layer.BeginAnimation(OpacityProperty, Anim(1, 260, new CubicEase { EasingMode = EasingMode.EaseOut }, delayMs));
        var s = (ScaleTransform)layer.RenderTransform;
        s.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(1, 520, Spring.Soft, delayMs * 0.5));
        s.BeginAnimation(ScaleTransform.ScaleYProperty, Anim(1, 520, Spring.Soft, delayMs * 0.5));
        if (layer.Opacity < 0.05) { s.ScaleX = 0.94; s.ScaleY = 0.94; }
    }

    void HideLayer(Grid layer)
    {
        if (layer.Visibility != Visibility.Visible) return;
        layer.IsHitTestVisible = false;
        var a = Anim(0, 120, new CubicEase { EasingMode = EasingMode.EaseIn }, 0);
        a.Completed += delegate
        {
            if (layer.IsHitTestVisible) return;    // shown again meanwhile
            layer.Visibility = Visibility.Collapsed;
            var s = (ScaleTransform)layer.RenderTransform;
            s.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            s.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            s.ScaleX = 0.94;
            s.ScaleY = 0.94;
        };
        layer.BeginAnimation(OpacityProperty, a);
    }

    void FadeTo(UIElement e, double opacity, double ms)
    {
        e.BeginAnimation(OpacityProperty, Anim(opacity, ms, new CubicEase { EasingMode = EasingMode.EaseOut }, 0));
    }

    void Expand(bool pinned)
    {
        pinnedOpen = pinned;
        pinnedAt = DateTime.Now;
        if (mode == Mode.Expanded) return;
        if (!built) BuildExpanded();
        if (mode == Mode.Collapsed) CaptureBackdrop();    // from a pop-up, keep the glass it already has
        Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x13);    // back above any other always-on-top window
        popupTimer.Stop();
        mode = Mode.Expanded;
        Resize(WinW, BigWinH);
        hitStrip.Visibility = Visibility.Collapsed;
        HideLayer(collapsedLayer);
        HideLayer(popupLayer);
        StopBars();
        FadeTo(lineGlow, 0, 160);
        FadeTo(rimOverlay, 1, 300);
        FadeTo(glass, 1, 320);
        FadeTo(baseLayer, BaseUnderGlass, 320);
        FadeTo(aurora, 0.6, 500);
        ShowLayer(expandedLayer, 110);
        AnimateTo(ExpW, ExpH, true, null);
        StartLive();
    }

    void MaybeCollapse()
    {
        if (mode != Mode.Expanded || draggingOut || dragInside) return;
        if (pinnedOpen) return;
        if (CursorOverIsland()) return;
        Collapse();
    }

    void Collapse()
    {
        if (mode != Mode.Expanded) return;
        mode = Mode.Collapsed;
        pinnedOpen = false;
        pickerMode = false;
        StopTyping(true);    // the search box gives the keyboard back (ClipboardExtras.cs)
        StopLive();
        HideLayer(expandedLayer);
        ApplyCollapsed(true);
        ShowNextApproval();    // a Claude request that came while the island was open (Claude.cs)
    }

    bool CursorOverIsland()
    {
        Native.POINT p;
        if (!Native.GetCursorPos(out p) || PresentationSource.FromVisual(island) == null) return false;
        var local = island.PointFromScreen(new Point(p.X, p.Y));
        if (local.X >= 0 && local.Y >= -Gap && local.X <= island.ActualWidth && local.Y <= island.ActualHeight) return true;
        if (hitStrip.Visibility != Visibility.Visible) return false;
        local = hitStrip.PointFromScreen(new Point(p.X, p.Y));
        return local.X >= 0 && local.Y >= 0 && local.X <= hitStrip.ActualWidth && local.Y <= hitStrip.ActualHeight;
    }

    void ShowPopup(UIElement content, double w, double h, int ms, bool force)
    {
        if (mode == Mode.Expanded) return;
        if (hidden || Ostrov.App.Options.UserHidden) return;    // a game, full screen or hidden by hand: nothing pops up
        if (HoldingApproval && content != approvalCard) return;    // a Claude permission request stays until it is answered
        if (popupLayer.Children.Count != 1 || popupLayer.Children[0] != content)
        {
            popupLayer.Children.Clear();
            popupLayer.Children.Add(content);
            if (mode == Mode.Popup) { popupLayer.Opacity = 0; ShowLayer(popupLayer, 60); }
        }
        bool fresh = mode != Mode.Popup;
        if (fresh)
        {
            CaptureBackdrop();
            Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x13);    // back above any other always-on-top window
        }
        mode = Mode.Popup;
        hitStrip.Visibility = Visibility.Collapsed;
        if (fresh)
        {
            StopBars();
            HideLayer(collapsedLayer);
            FadeTo(lineGlow, 0, 140);
            FadeTo(rimOverlay, 1, 260);
            FadeTo(glass, 1, 260);
            FadeTo(baseLayer, BaseUnderGlass, 260);
            FadeTo(aurora, 0.5, 400);
            ShowLayer(popupLayer, 90);
        }
        if (fresh) Resize(WinW, SmallWinH);
        if (Math.Abs(island.Width - w) > 0.5 || Math.Abs(island.Height - h) > 0.5 || fresh) AnimateTo(w, h, true, null);
        popupTimer.Interval = TimeSpan.FromMilliseconds(ms);
        popupTimer.Stop();
        popupTimer.Start();
    }

    void EndPopup()
    {
        if (mode != Mode.Popup) return;
        mode = Mode.Collapsed;
        HideLayer(popupLayer);
        ApplyCollapsed(true);
    }

    // The resting state: a compact pill while something is live (music, a timer, charging), otherwise the line.
    void ApplyCollapsed(bool animate)
    {
        if (mode != Mode.Collapsed) return;
        bool line = !HasStatus();
        lineMode = line;
        hitStrip.Visibility = line ? Visibility.Visible : Visibility.Collapsed;
        double w = line ? LineW : PillW, h = line ? LineH : PillH;
        FadeTo(glass, 0, 300);    // the resting pill is solid black, like the iPhone's
        FadeTo(baseLayer, 1, 200);
        if (line)
        {
            HideLayer(collapsedLayer);
            StopBars();
            FadeTo(lineGlow, 0.9, 260);
            FadeTo(rimOverlay, 0, 200);
            FadeTo(aurora, 0, 260);
        }
        else
        {
            FadeTo(lineGlow, 0, 160);
            FadeTo(rimOverlay, 1, 300);
            FadeTo(aurora, 0.55, 400);
            ShowLayer(collapsedLayer, 140);
            if (playing && !timerRunning && !stopwatch.IsRunning && !hidden) StartBars();
        }
        Action done = delegate
        {
            // At rest the window hugs the line or pill, so the music bars redraw a small area.
            if (mode == Mode.Collapsed) Resize(line ? 262 : PillW + 84, line ? 30 : PillH + Gap + 14);
            trimTimer.Stop();
            trimTimer.Start();
        };
        if (!animate) { island.Width = w; island.Height = h; lineGlow.Opacity = line ? 0.9 : 0; done(); return; }
        Resize(Math.Max(Width, w + 30), Math.Max(Height, h + Gap + 12));    // room for the spring's overshoot
        if (Math.Abs(island.ActualWidth - w) > 0.5 || Math.Abs(island.ActualHeight - h) > 0.5) AnimateTo(w, h, false, done);
        else done();
    }

    // ---------------------------------------------------------------- full-screen check and the slow poll

    readonly StringBuilder className = new StringBuilder(64);

    void Poll()
    {
        bool full = DateTime.Now >= forceShowUntil && ShouldHide();
        FollowMouse();
        if (full && !hidden)
        {
            hidden = true;
            if (mode == Mode.Expanded) Collapse();
            StopBars();
            Hide();
        }
        else if (!full && hidden)
        {
            hidden = false;
            Show();
            Native.SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x13);    // HWND_TOPMOST, no move/size/activate
            if (mode == Mode.Collapsed && playing && !lineMode && !timerRunning && !stopwatch.IsRunning) StartBars();
        }

        if (pinnedOpen && mode == Mode.Expanded && (DateTime.Now - pinnedAt).TotalSeconds > 12 && !CursorOverIsland())
            Collapse();
        if (mode == Mode.Expanded && !pinnedOpen && !draggingOut && !dragInside && !CursorOverIsland())
            Collapse();
    }

    bool FullScreenInFront()
    {
        IntPtr fg = Native.GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd) return false;
        className.Length = 0;
        Native.GetClassName(fg, className, className.Capacity);
        string cls = className.ToString();
        if (cls == "Progman" || cls == "WorkerW" || cls == "Shell_TrayWnd" || cls == "Shell_SecondaryTrayWnd" || cls == "XamlExplorerHostIslandWindow") return false;

        int state;
        if (Native.SHQueryUserNotificationState(out state) == 0 && (state == 3 || state == 4)) return true;    // D3D full screen, presentation mode

        Native.RECT r;
        // A maximised window with an auto-hide taskbar also covers the screen, but it is not full screen.
        if (Native.IsZoomed(fg) || !Native.GetWindowRect(fg, out r)) return false;
        var mi = new Native.MONITORINFO { cbSize = Marshal.SizeOf(typeof(Native.MONITORINFO)) };
        // Only a full-screen window on the island's own screen counts.
        IntPtr screen = Native.MonitorFromWindow(fg, 2);
        if (screen != Native.MonitorFromWindow(hwnd, 2) || !Native.GetMonitorInfo(screen, ref mi)) return false;
        return r.Left <= mi.rcMonitor.Left && r.Top <= mi.rcMonitor.Top && r.Right >= mi.rcMonitor.Right && r.Bottom >= mi.rcMonitor.Bottom;
    }

    // ---------------------------------------------------------------- collapsed pill

    void BuildCollapsed()
    {
        var g = UI.Columns(UI.Auto, UI.Star, UI.Auto);
        g.Margin = new Thickness(7, 0, 14, 0);
        var left = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(pillBadge);
        left.Children.Add(pillArt);
        left.Children.Add(pillIcon);
        g.Children.Add(UI.At(left, 0));
        var right = new Grid { VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(pillText);
        right.Children.Add(pillBars);
        g.Children.Add(UI.At(right, 2));
        pillText.FontFeatures();
        double[] speeds = { 0.42, 0.33, 0.51, 0.38 };
        foreach (double s in speeds)
        {
            var bar = new Border { Width = 3, Height = 14, Margin = new Thickness(1.5, 0, 1.5, 0), CornerRadius = new CornerRadius(1.5), Background = UI.Green, RenderTransformOrigin = new Point(0.5, 0.5), RenderTransform = new ScaleTransform(1, 0.4), Tag = s };
            pillBars.Children.Add(bar);
        }
        collapsedLayer.Children.Add(g);
        UpdateCollapsed();
    }

    bool HasStatus() { return timerRunning || stopwatch.IsRunning || playing || ClaudeStatus() != ClaudeState.None || (onAc && batteryPercent >= 0 && batteryPercent < 100 && charging); }

    bool charging;

    // Decides what the compact pill shows: a running timer, the stopwatch, music, or charging.
    void UpdateCollapsed()
    {
        bool wasLine = lineMode;
        pillArt.Visibility = Visibility.Collapsed;
        pillIcon.Visibility = Visibility.Collapsed;
        pillText.Visibility = Visibility.Collapsed;
        pillBars.Visibility = Visibility.Collapsed;

        var claude = ClaudeStatus();
        if (timerRunning)
        {
            var tone = TimerTone();
            pillIcon.Text = TimerGlyph(); pillIcon.Foreground = tone; pillIcon.Visibility = Visibility.Visible;
            pillText.Text = Format(TimerLeft()); pillText.Foreground = tone; pillText.Visibility = Visibility.Visible;
        }
        else if (stopwatch.IsRunning)
        {
            pillIcon.Text = ClockGlyph; pillIcon.Foreground = UI.Fg; pillIcon.Visibility = Visibility.Visible;
            pillText.Text = Format(stopwatch.Elapsed); pillText.Foreground = UI.Fg; pillText.Visibility = Visibility.Visible;
        }
        else if (claude == ClaudeState.Waiting)
        {
            pillIcon.Text = ClaudeGlyph; pillIcon.Foreground = UI.Orange; pillIcon.Visibility = Visibility.Visible;
            pillText.Text = "Claude čaká"; pillText.Foreground = UI.Orange; pillText.Visibility = Visibility.Visible;
        }
        else if (playing)
        {
            if (artwork != null) { pillArt.Background = new ImageBrush(artwork) { Stretch = Stretch.UniformToFill }; pillArt.Visibility = Visibility.Visible; }
            else { pillIcon.Text = ""; pillIcon.Foreground = UI.Fg; pillIcon.Visibility = Visibility.Visible; }
            pillBars.Visibility = Visibility.Visible;
        }
        else if (claude == ClaudeState.Working)
        {
            pillIcon.Text = ClaudeGlyph; pillIcon.Foreground = ClaudeColor; pillIcon.Visibility = Visibility.Visible;
            pillText.Text = "Claude pracuje"; pillText.Foreground = ClaudeColor; pillText.Visibility = Visibility.Visible;
        }
        else if (HasStatus())
        {
            pillIcon.Text = ""; pillIcon.Foreground = UI.Green; pillIcon.Visibility = Visibility.Visible;
            pillText.Text = batteryPercent + "%"; pillText.Foreground = UI.Green; pillText.Visibility = Visibility.Visible;
        }

        pillBadge.Visibility = pillIcon.Visibility;
        if (!playing || timerRunning || stopwatch.IsRunning) StopBars();
        if (mode == Mode.Collapsed && (wasLine != !HasStatus() || (playing && !barsRunning && !timerRunning && !stopwatch.IsRunning))) ApplyCollapsed(true);
    }

    void StartBars()
    {
        if (barsRunning) return;
        barsRunning = true;
        foreach (Border bar in pillBars.Children)
        {
            var a = new DoubleAnimation(0.25, 1, TimeSpan.FromSeconds((double)bar.Tag)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            Timeline.SetDesiredFrameRate(a, 15);
            ((ScaleTransform)bar.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, a);
        }
    }

    void StopBars()
    {
        if (!barsRunning) return;
        barsRunning = false;
        foreach (Border bar in pillBars.Children) ((ScaleTransform)bar.RenderTransform).BeginAnimation(ScaleTransform.ScaleYProperty, null);
    }

    static string Format(TimeSpan t)
    {
        if (t < TimeSpan.Zero) t = TimeSpan.Zero;
        return t.TotalHours >= 1 ? string.Format("{0}:{1:00}:{2:00}", (int)t.TotalHours, t.Minutes, t.Seconds) : string.Format("{0}:{1:00}", t.Minutes, t.Seconds);
    }

    // ---------------------------------------------------------------- pop-ups

    Popup MakePopup(string glyph, Brush color, string text, bool withBar)
    {
        var p = new Popup();
        var g = UI.Columns(UI.Auto, UI.Auto, UI.Star, UI.Auto);
        g.Margin = new Thickness(16, 0, 18, 0);
        p.Glyph = UI.Icon(glyph, 17, color);
        g.Children.Add(UI.At(p.Glyph, 0));
        if (text.Length > 0)
        {
            var label = UI.Text(text, 14, UI.Fg, FontWeights.SemiBold);
            label.Margin = new Thickness(10, 0, 12, 0);
            label.MaxWidth = 200;
            g.Children.Add(UI.At(label, 1));
        }
        if (withBar)
        {
            // The bar fills the space between the icon and the number; the fill is scaled, so it
            // is right however wide that space turns out.
            var track = new Grid { Height = 6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(text.Length > 0 ? 0 : 14, 0, 14, 0) };
            track.Children.Add(new Border { Background = UI.B("#33FFFFFF"), CornerRadius = new CornerRadius(3) });
            p.Fill = new Border { Background = color, CornerRadius = new CornerRadius(3), RenderTransformOrigin = new Point(0, 0.5), RenderTransform = new ScaleTransform(0, 1) };
            track.Children.Add(p.Fill);
            g.Children.Add(UI.At(track, 2));
        }
        p.Value = UI.Text("", 14, color, FontWeights.SemiBold);
        g.Children.Add(UI.At(p.Value, 3));
        p.Root = g;
        return p;
    }

    void OnVolumeChanged(float level, bool muted, bool external)
    {
        if (mode == Mode.Expanded)
        {
            if (built && !volSlider.Dragging) volSlider.Value = level;
            if (built) SetVolumeGlyph(level, muted);
            return;
        }
        if (!external) return;
        if (volumePopupCache == null) volumePopupCache = MakePopup("", UI.Fg, "", true);
        var p = volumePopupCache;
        p.Glyph.Text = muted ? "" : "";
        p.Value.Text = muted ? "Stlmené" : ((int)Math.Round(level * 100)).ToString();
        p.Fill.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(muted ? 0 : level, 260, Spring.Soft, 0));
        p.Fill.Opacity = muted ? 0.4 : 1;
        ShowPopup(p.Root, PopW, PopH, 1800, false);
    }

    void InitPower()
    {
        ReadPower();
        wasOnAc = onAc;
        try
        {
            Windows.Devices.Power.Battery.AggregateBattery.ReportUpdated += (s, a) => Ui(OnPowerChanged);
        }
        catch (Exception ex) { Store.Log("battery: " + ex.Message); }
        SystemEvents.PowerModeChanged += (s, a) => { if (a.Mode == PowerModes.StatusChange) Ui(OnPowerChanged); };
        UpdateCollapsed();
        Later(60000, PowerPoll);
    }

    void PowerPoll()
    {
        OnPowerChanged();
        Later(60000, PowerPoll);
    }

    void ReadPower()
    {
        Native.SYSTEM_POWER_STATUS s;
        if (!Native.GetSystemPowerStatus(out s)) return;
        onAc = s.ACLineStatus == 1;
        charging = (s.BatteryFlag & 8) != 0;
        batteryPercent = s.BatteryLifePercent == 255 || (s.BatteryFlag & 128) != 0 ? -1 : s.BatteryLifePercent;
    }

    void OnPowerChanged()
    {
        int before = batteryPercent;
        ReadPower();
        if (built) UpdateBattery();
        if (onAc != wasOnAc)
        {
            wasOnAc = onAc;
            var p = onAc ? MakePopup("", UI.Green, "Nabíjačka pripojená", false) : MakePopup("", UI.Fg, "Na batérii", false);
            p.Value.Text = batteryPercent >= 0 ? batteryPercent + "%" : "";
            ShowPopup(p.Root, PopW, PopH, 2400, false);
            lowWarned = 101;
        }
        else if (!onAc && batteryPercent >= 0 && before != batteryPercent && (batteryPercent <= 20 && lowWarned > 20 || batteryPercent <= 10 && lowWarned > 10))
        {
            lowWarned = batteryPercent;
            var p = MakePopup("", UI.Red, "Slabá batéria", false);
            p.Value.Text = batteryPercent + "%";
            ShowPopup(p.Root, PopW, PopH, 3000, false);
        }
        UpdateCollapsed();
    }

    // ---------------------------------------------------------------- camera/mic dot, Bluetooth, brightness, Caps Lock

    void UpdatePrivacy()
    {
        var cam = PrivacyWatch.InUse("webcam").Concat(PrivacyWatch.LiveCamera()).Distinct().ToList();
        var mic = PrivacyWatch.InUse("microphone").Concat(PrivacyWatch.LiveMicrophone()).Distinct().ToList();
        string started = cam.FirstOrDefault(a => !camApps.Contains(a));
        bool camStarted = started != null;
        if (started == null) started = mic.FirstOrDefault(a => !micApps.Contains(a));
        camApps = cam;
        micApps = mic;
        bool any = cam.Count > 0 || mic.Count > 0;
        // Green for the camera, orange for the microphone alone, as on the iPhone.
        privacyDot.Fill = cam.Count > 0 ? UI.Green : UI.Orange;
        privacyGlow.Color = cam.Count > 0 ? Color.FromRgb(0x30, 0xD1, 0x58) : Color.FromRgb(0xFF, 0x9F, 0x0A);
        privacyDot.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        if (any && !privacyPulsing)
        {
            var pulse = new DoubleAnimation(1, 0.45, TimeSpan.FromSeconds(0.9)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
            Timeline.SetDesiredFrameRate(pulse, 20);
            privacyDot.BeginAnimation(UIElement.OpacityProperty, pulse);
            privacyPulsing = true;
        }
        else if (!any && privacyPulsing)
        {
            privacyDot.BeginAnimation(UIElement.OpacityProperty, null);    // stops the pulse, so nothing redraws while idle
            privacyPulsing = false;
        }
        if (privacyLabel != null)
        {
            privacyLabel.Text = any ? "● " + string.Join(", ", cam.Concat(mic).Distinct()) : "";
            privacyLabel.Foreground = cam.Count > 0 ? UI.Green : UI.Orange;
        }
        if (started != null)
        {
            var p = camStarted ? MakePopup("", UI.Green, "Kamera sa používa", false) : MakePopup("", UI.Orange, "Mikrofón sa používa", false);
            p.Value.Text = started;
            ShowPopup(p.Root, PopW, PopH, 2600, false);
        }
    }

    void InitBluetoothWatch()
    {
        try
        {
            var selectors = new[]
            {
                Windows.Devices.Bluetooth.BluetoothDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected),
                Windows.Devices.Bluetooth.BluetoothLEDevice.GetDeviceSelectorFromConnectionStatus(Windows.Devices.Bluetooth.BluetoothConnectionStatus.Connected),
            };
            foreach (var selector in selectors)
            {
                var watcher = Windows.Devices.Enumeration.DeviceInformation.CreateWatcher(selector, new[] { "System.Devices.Aep.ContainerId" }, Windows.Devices.Enumeration.DeviceInformationKind.AssociationEndpoint);
                watcher.Added += (s, info) =>
                {
                    string id = info.Id, name = info.Name;
                    object container;
                    info.Properties.TryGetValue("System.Devices.Aep.ContainerId", out container);
                    Ui(delegate { OnBluetoothAdded(id, name, container); });
                };
                watcher.Removed += (s, update) => { string id = update.Id; Ui(delegate { OnBluetoothRemoved(id); }); };
                watcher.Updated += (s, update) => { };
                watcher.EnumerationCompleted += (s, o) => Ui(delegate { btCompleted++; });    // devices already connected at start-up don't pop
                btWatchers.Add(watcher);
                watcher.Start();
            }
        }
        catch (Exception ex) { Store.Log("bluetooth watch: " + ex.Message); }
    }

    bool BluetoothReady { get { return btWatchers.Count > 0 && btCompleted >= btWatchers.Count; } }

    async void OnBluetoothAdded(string id, string name, object container)
    {
        bool known = btNames.ContainsKey(id);
        btNames[id] = name;
        if (!BluetoothReady || known || string.IsNullOrEmpty(name)) return;
        if (name == lastBtName && (DateTime.Now - lastBtAt).TotalSeconds < 5) return;    // dual-mode devices arrive twice
        lastBtName = name;
        lastBtAt = DateTime.Now;
        string battery = "";
        try
        {
            if (container is Guid)
            {
                var found = await Windows.Devices.Enumeration.DeviceInformation.FindAllAsync("System.Devices.ContainerId:=\"{" + container + "}\"", new[] { BatteryKey }, Windows.Devices.Enumeration.DeviceInformationKind.Device);
                foreach (var d in found)
                {
                    object v;
                    if (d.Properties.TryGetValue(BatteryKey, out v) && v is byte) { battery = (byte)v + "%"; break; }
                }
            }
        }
        catch (Exception) { }
        var p = MakePopup("", UI.Blue, name, false);
        p.Value.Text = battery.Length > 0 ? battery : "Pripojené";
        ShowPopup(p.Root, PopW, PopH, 2600, false);
    }

    void OnBluetoothRemoved(string id)
    {
        string name;
        if (!btNames.TryGetValue(id, out name)) return;
        btNames.Remove(id);
        if (!BluetoothReady || string.IsNullOrEmpty(name)) return;
        if (name == lastBtName && (DateTime.Now - lastBtAt).TotalSeconds < 2) return;
        lastBtName = name;
        lastBtAt = DateTime.Now;
        var p = MakePopup("", UI.Dim, name, false);
        p.Value.Text = "Odpojené";
        p.Value.Foreground = UI.Dim;
        ShowPopup(p.Root, PopW, PopH, 2200, false);
    }

    // The brightness keys raise a WMI event from the display driver; nothing is polled.
    void InitBrightnessWatch()
    {
        try
        {
            brightWatcher = new ManagementEventWatcher(new ManagementScope(@"root\WMI"), new EventQuery("SELECT * FROM WmiMonitorBrightnessEvent"));
            brightWatcher.EventArrived += (s, e) =>
            {
                int level = Convert.ToInt32(e.NewEvent["Brightness"]);
                Ui(delegate { OnBrightnessChanged(level); });
            };
            brightWatcher.Start();
        }
        catch (Exception ex) { brightWatcher = null; Store.Log("brightness watch: " + ex.Message); }
    }

    void OnBrightnessChanged(int level)
    {
        if (mode == Mode.Expanded)
        {
            if (built && !brightSlider.Dragging) brightSlider.Value = level / 100.0;
            return;
        }
        if (DateTime.Now < ownBrightnessUntil) return;
        if (brightPopupCache == null) brightPopupCache = MakePopup("", UI.Fg, "", true);
        var p = brightPopupCache;
        p.Value.Text = level.ToString();
        p.Fill.RenderTransform.BeginAnimation(ScaleTransform.ScaleXProperty, Anim(level / 100.0, 260, Spring.Soft, 0));
        ShowPopup(p.Root, PopW, PopH, 1800, false);
    }

    void ShowCapsLock()
    {
        bool on = (Native.GetKeyState(0x14) & 1) != 0;
        var p = MakePopup("", on ? UI.Orange : UI.Dim, "Caps Lock", false);
        p.Value.Text = on ? "Zapnutý" : "Vypnutý";
        p.Value.Foreground = on ? UI.Orange : UI.Dim;
        ShowPopup(p.Root, 250, PopH, 1400, false);
    }

    // ---------------------------------------------------------------- notifications

    async void InitNotifications()
    {
        try
        {
            listener = Windows.UI.Notifications.Management.UserNotificationListener.Current;
            if (await listener.RequestAccessAsync() != Windows.UI.Notifications.Management.UserNotificationListenerAccessStatus.Allowed) { listener = null; return; }
            var list = await listener.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast);
            seenNotes = new HashSet<uint>(list.Select(n => n.Id));
            // Windows offers no change event to unpackaged apps, so the island asks for the list.
            // Each ask costs about 35 ms of CPU, so it asks every 3 s while you are using the PC,
            // every 20 s once you have been idle for 2 minutes, and not at all behind a full-screen app.
            noteTimer.Start();
        }
        catch (Exception ex) { listener = null; Store.Log("notifications: " + ex.Message); }
    }

    async void PollNotifications()
    {
        var input = new Native.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf(typeof(Native.LASTINPUTINFO)) };
        bool idle = Native.GetLastInputInfo(ref input) && (uint)Environment.TickCount - input.dwTime > 120000;
        var interval = TimeSpan.FromMilliseconds(idle ? 20000 : 3000);
        if (noteTimer.Interval != interval) noteTimer.Interval = interval;
        if (listener == null || notePolling || hidden) return;
#if FRIENDS
        if (!Ostrov.App.Options.Notifications) return;
#endif
        notePolling = true;
        try
        {
            var list = await listener.GetNotificationsAsync(Windows.UI.Notifications.NotificationKinds.Toast);
            var ids = new HashSet<uint>();
            Windows.UI.Notifications.UserNotification newest = null;
            foreach (var n in list)
            {
                ids.Add(n.Id);
                if (!seenNotes.Contains(n.Id) && (newest == null || n.CreationTime > newest.CreationTime)) newest = n;
            }
            seenNotes = ids;
            int state;
            bool quiet = Native.SHQueryUserNotificationState(out state) == 0 && state != 5 && state != 7;    // busy, full screen or quiet time
            if (newest != null && !quiet && !hidden && !focusMode) await ShowNotification(newest);    // Focus holds them back
        }
        catch (Exception ex) { Store.Log("notification poll: " + ex.Message); }
        notePolling = false;
    }

    async Task ShowNotification(Windows.UI.Notifications.UserNotification n)
    {
        string app = "", head = "", body = "";
        ImageSource logo = null;
        try { app = n.AppInfo.DisplayInfo.DisplayName; } catch (Exception) { }
        try
        {
            var binding = n.Notification.Visual.GetBinding(Windows.UI.Notifications.KnownNotificationBindings.ToastGeneric);
            if (binding != null)
            {
                var texts = binding.GetTextElements().Select(t => t.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
                if (texts.Count > 0) head = texts[0];
                if (texts.Count > 1) body = string.Join("  ", texts.Skip(1));
            }
        }
        catch (Exception) { }
        try
        {
            var reference = n.AppInfo.DisplayInfo.GetLogo(new Windows.Foundation.Size(48, 48));
            var ms = new MemoryStream();
            using (var ras = await reference.OpenReadAsync())
            using (var st = ras.AsStreamForRead())
                st.CopyTo(ms);
            ms.Position = 0;
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelWidth = 64;
            bi.StreamSource = ms;
            bi.EndInit();
            bi.Freeze();
            logo = bi;
        }
        catch (Exception) { }
        if (string.IsNullOrEmpty(head)) head = "Nové upozornenie";

        var g = UI.Columns(UI.Px(38), UI.Star);
        g.Margin = new Thickness(14, 0, 22, 0);
        var icon = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(10), VerticalAlignment = VerticalAlignment.Center, Background = UI.Panel_ };
        if (logo != null) icon.Child = new Image { Source = logo, Width = 26, Height = 26 };
        else icon.Child = UI.Icon("", 16, UI.Fg);
        g.Children.Add(UI.At(icon, 0));
        var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
        s.Children.Add(UI.Text(app, 11, UI.Dim, FontWeights.SemiBold));
        s.Children.Add(UI.Text(head, 13.5, UI.Fg, FontWeights.SemiBold));
        if (body.Length > 0) s.Children.Add(UI.Text(body.Replace('\n', ' '), 12, UI.Dim, FontWeights.Normal));
        g.Children.Add(UI.At(s, 1));
        ShowPopup(g, NoteW, NoteH, 4200, false);
    }
}
