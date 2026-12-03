// The open island: its tab bar, and the Media, Controls and Stats tabs.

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

partial class Island
{
    // ---------------------------------------------------------------- expanded panel

    void BuildExpanded()
    {
        built = true;
        expandedLayer.Width = ExpW;
        expandedLayer.Height = ExpH;
        expandedLayer.HorizontalAlignment = HorizontalAlignment.Center;
        expandedLayer.VerticalAlignment = VerticalAlignment.Top;

        var panel = new Grid { Margin = new Thickness(16, 14, 16, 12) };
        panel.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        panel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Tab bar: icons, with the name shown only on the open tab.
        var bar = UI.Columns(UI.Star, UI.Auto);
        var tabs = new StackPanel { Orientation = Orientation.Horizontal };
        string[] names = { "Hudba", "Ovládanie", "Systém", "Schránka", "Polica", "Časovač", "Claude", "Dnes" };
        string[] glyphs = { "", "", "", "", "", ClockGlyph, ClaudeGlyph, CalendarGlyph };
        for (int i = 0; i < TabCount; i++)
        {
            int index = i;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(11, 0, 11, 0), VerticalAlignment = VerticalAlignment.Center };
            content.Children.Add(UI.Icon(glyphs[i], 13, UI.Fg));
            tabLabels[i] = UI.Text(names[i], 12.5, UI.Fg, FontWeights.SemiBold);
            tabLabels[i].Margin = new Thickness(7, 0, 0, 0);
            content.Children.Add(tabLabels[i]);
            tabButtons[i] = UI.Button(content, 0, 28, 14, Brushes.Transparent, delegate { SelectTab(index); });
            tabButtons[i].Margin = new Thickness(0, 0, 2, 0);
            // Resting the mouse on a tab for a moment opens it; no click needed.
            tabButtons[i].MouseEnter += delegate
            {
                tabHoverTimer.Stop();
                if (index == tab) return;
                tabHoverTarget = index;
                tabHoverTimer.Start();
            };
            tabButtons[i].MouseLeave += delegate { if (tabHoverTarget == index) tabHoverTimer.Stop(); };
            tabs.Children.Add(tabButtons[i]);
        }
        bar.Children.Add(UI.At(tabs, 0));
        privacyLabel = UI.Text("", 12, UI.Orange, FontWeights.SemiBold);
        privacyLabel.Margin = new Thickness(0, 0, 12, 0);
        privacyLabel.HorizontalAlignment = HorizontalAlignment.Right;
        privacyLabel.MaxWidth = 150;
        bar.Children.Add(UI.At(privacyLabel, 0));
        batteryLabel = UI.Text("", 12.5, UI.Dim, FontWeights.SemiBold);
        batteryLabel.Margin = new Thickness(0, 0, 4, 0);
        bar.Children.Add(UI.At(batteryLabel, 1));
        panel.Children.Add(UI.Row(bar, 1));

        var host = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        pages[TabMedia] = BuildMedia();
        pages[TabControls] = BuildControls();
        pages[TabStats] = BuildStats();
        pages[TabClipboard] = BuildClipboard();
        pages[TabShelf] = BuildShelf();
        pages[TabTimer] = BuildTimer();
        pages[TabClaude] = BuildClaude();
        pages[TabToday] = BuildToday();    // Google Calendar and Tasks (Today.cs)
        foreach (var p in pages)
        {
            p.RenderTransform = new TranslateTransform();
            host.Children.Add(p);
        }
        panel.Children.Add(UI.Row(host, 0));
        expandedLayer.Children.Add(panel);
        SelectTab(playing ? TabMedia : TabControls);
        UpdateMediaUi();
    }

    void SelectTab(int index)
    {
        if (!built) BuildExpanded();
        int from = tab;
        tab = index;
        for (int i = 0; i < TabCount; i++)
        {
            tabButtons[i].Background = i == index ? UI.GlassFill(Color.FromRgb(0x8A, 0x8A, 0x9A), 0x40) : Brushes.Transparent;
            tabButtons[i].BorderBrush = i == index ? UI.Specular : null;
            tabButtons[i].BorderThickness = new Thickness(i == index ? 1 : 0);
            tabLabels[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
            pages[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        }
        // Fill the page first: work done after the slide starts would eat its first frames.
        if (index == TabClipboard) RenderClips();
        if (index == TabShelf) RenderShelf();
        if (index == TabTimer) RenderTimer();
        if (index == TabClaude) RenderClaude();
        if (index == TabToday) RenderToday();
        if (index == TabMedia) UpdateProgress();
        UpdateSensors();
        UpdateTickRate();
        if (from != index && mode == Mode.Expanded)
        {
            // Slide in a little from the side the tab sits on, with a quick fade.
            var page = pages[index];
            page.Opacity = 0;
            page.BeginAnimation(OpacityProperty, Anim(1, 200, new CubicEase { EasingMode = EasingMode.EaseOut }, 0));
            var t = (TranslateTransform)page.RenderTransform;
            t.X = index > from ? 14 : -14;
            t.BeginAnimation(TranslateTransform.XProperty, Anim(0, 460, Spring.Soft, 0));
        }
    }

    // ---------------------------------------------------------------- Media

    Grid BuildMedia()
    {
        var page = UI.Columns(UI.Px(150), UI.Px(18), UI.Star);
        artBig = new Border { Width = 150, Height = 150, CornerRadius = new CornerRadius(20), VerticalAlignment = VerticalAlignment.Center, BorderThickness = new Thickness(1), BorderBrush = UI.B("#22FFFFFF") };
        RenderOptions.SetBitmapScalingMode(artBig, BitmapScalingMode.HighQuality);
        page.Children.Add(UI.At(artBig, 0));

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        mediaApp = UI.Text("", 11.5, UI.Dim, FontWeights.SemiBold);
        mediaTitle = UI.Text("Nič nehrá", 18, UI.Fg, FontWeights.SemiBold);
        mediaTitle.Margin = new Thickness(0, 2, 0, 0);
        mediaArtist = UI.Text("", 13.5, UI.Dim, FontWeights.Normal);
        info.Children.Add(mediaApp);
        info.Children.Add(mediaTitle);
        info.Children.Add(mediaArtist);

        progressRow = new Grid { Margin = new Thickness(0, 14, 0, 0) };
        progressRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        progressRow.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var track = new Grid { Height = 5 };
        track.Children.Add(new Border { Background = UI.B("#2EFFFFFF"), CornerRadius = new CornerRadius(2.5) });
        progressFill = new Border { Background = UI.Fg, CornerRadius = new CornerRadius(2.5), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Children.Add(progressFill);
        progressRow.Children.Add(UI.Row(track, 0));
        var times = UI.Columns(UI.Star, UI.Auto);
        times.Margin = new Thickness(0, 5, 0, 0);
        posText = UI.Text("", 11, UI.Dim, FontWeights.Normal);
        durText = UI.Text("", 11, UI.Dim, FontWeights.Normal);
        times.Children.Add(UI.At(posText, 0));
        times.Children.Add(UI.At(durText, 1));
        progressRow.Children.Add(UI.Row(times, 1));
        info.Children.Add(progressRow);

        var controls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        controls.Children.Add(UI.Button(UI.Icon("", 20, UI.Fg), 52, 42, 21, null, delegate { MediaCommand(0); }));
        playGlyph = UI.Icon("", 26, UI.Fg);
        controls.Children.Add(UI.Button(playGlyph, 62, 42, 21, null, delegate { MediaCommand(1); }));
        controls.Children.Add(UI.Button(UI.Icon("", 20, UI.Fg), 52, 42, 21, null, delegate { MediaCommand(2); }));
        info.Children.Add(controls);
        page.Children.Add(UI.At(info, 2));
        return page;
    }

    void UpdateMediaUi()
    {
        if (!built) return;
        mediaApp.Text = appName ?? "";
        mediaTitle.Text = title ?? "Nič nehrá";
        mediaArtist.Text = artist ?? "";
        playGlyph.Text = playing ? "" : "";
        if (artwork != null) { artBig.Background = new ImageBrush(artwork) { Stretch = Stretch.UniformToFill }; artBig.Child = null; }
        else { artBig.Background = UI.Panel_; artBig.Child = UI.Icon("", 40, UI.Dim); }
        UpdateProgress();
    }

    void UpdateProgress()
    {
        if (!built) return;
        var s = session;
        TimeSpan pos = TimeSpan.Zero, len = TimeSpan.Zero;
        try
        {
            if (s != null && title != null)
            {
                var tl = s.GetTimelineProperties();
                len = tl.EndTime - tl.StartTime;
                pos = tl.Position - tl.StartTime;
                if (playing) pos += DateTimeOffset.Now - tl.LastUpdatedTime;
            }
        }
        catch (Exception qe) { Store.Quiet("Tabs:211", qe); }    // the timeline comes and goes with the player
        if (len.TotalSeconds < 1) { progressRow.Visibility = Visibility.Collapsed; return; }
        if (pos > len) pos = len;
        if (pos < TimeSpan.Zero) pos = TimeSpan.Zero;
        progressRow.Visibility = Visibility.Visible;
        double w = Math.Max(0, ((FrameworkElement)progressFill.Parent).ActualWidth) * pos.TotalSeconds / len.TotalSeconds;
        progressFill.BeginAnimation(WidthProperty, Anim(w, 900, null, 0));
        posText.Text = Format(pos);
        durText.Text = "-" + Format(len - pos);
    }

    // ---------------------------------------------------------------- Controls

    Grid BuildControls()
    {
        // iOS Control Center: a 2x2 grid of toggles on the left, two tall sliders on the right.
        var page = UI.Columns(UI.Star, UI.Px(12), UI.Px(72), UI.Px(10), UI.Px(72));
        var grid = UI.Columns(UI.Star, UI.Px(10), UI.Star);
        grid.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        grid.RowDefinitions.Add(new RowDefinition { Height = UI.Px(10) });
        grid.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        wifiTile = Tile("\uE701", "Wi-Fi", delegate { ToggleRadio(wifi); });
        btTile = Tile("\uE702", "Bluetooth", delegate { ToggleRadio(bluetooth); });
        nightTile = Tile("\uE708", "Nočné svetlo", ToggleNightLight);
        muteTile = Tile("\uE74F", "Stlmiť", delegate { if (volume.Available) { volume.Muted = !volume.Muted; SetVolumeGlyph(volume.Level, volume.Muted); } });
        grid.Children.Add(UI.Row(UI.At(wifiTile, 0), 0));
        grid.Children.Add(UI.Row(UI.At(btTile, 2), 0));
        grid.Children.Add(UI.Row(UI.At(nightTile, 0), 2));
        grid.Children.Add(UI.Row(UI.At(muteTile, 2), 2));
        page.Children.Add(UI.At(grid, 0));

        brightSlider = new VerticalBarSlider("\uE706", null);
        brightSlider.Changed += v => { ownBrightnessUntil = DateTime.Now.AddSeconds(1.5); Brightness.SetLater((int)Math.Round(v * 100)); };
        page.Children.Add(UI.At(brightSlider, 2));
        volSlider = new VerticalBarSlider("\uE767", delegate { if (volume.Available) { volume.Muted = !volume.Muted; SetVolumeGlyph(volume.Level, volume.Muted); } });
        volSlider.Changed += v => { if (volume.Available) { volume.Level = (float)v; SetVolumeGlyph((float)v, volume.Muted); } };
        page.Children.Add(UI.At(volSlider, 4));
        return page;
    }

    // A glass tile: a round icon badge that lights up in colour when on, the name, and "On"/"Off".
    Border Tile(string glyph, string label, Action click)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var badge = new Border { Width = 36, Height = 36, CornerRadius = new CornerRadius(18), Background = UI.B("#2EFFFFFF"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = UI.Icon(glyph, 15, UI.Fg) };
        g.Children.Add(UI.Row(badge, 0));
        var words = new StackPanel();
        words.Children.Add(UI.Text(label, 12.8, UI.Fg, FontWeights.SemiBold));
        var state = UI.Text("Vypnuté", 11.2, UI.Dim, FontWeights.Normal);
        words.Children.Add(state);
        g.Children.Add(UI.Row(words, 1));
        var b = UI.Button(g, 0, 0, 22, UI.Card, click);
        b.Padding = new Thickness(12, 11, 12, 10);
        b.BorderThickness = new Thickness(1);
        b.BorderBrush = UI.Rim;
        b.Tag = Tuple.Create(badge, state);
        return b;
    }

    void SetTile(Border tile, int state, Brush onColor)
    {
        var parts = (Tuple<Border, TextBlock>)tile.Tag;
        parts.Item1.Background = state == 1 ? onColor : UI.B("#2EFFFFFF");
        parts.Item2.Text = state < 0 ? "Nedostupné" : state == 1 ? "Zapnuté" : "Vypnuté";
        tile.Background = state == 1 ? UI.B("#24FFFFFF") : UI.Card;
        tile.Opacity = state < 0 ? 0.45 : 1;
    }

    void SetVolumeGlyph(float level, bool muted)
    {
        if (muteTile != null) SetTile(muteTile, muted ? 1 : 0, UI.Red);
        volSlider.Glyph.Text = muted ? "" : level < 0.01 ? "" : level < 0.34 ? "" : level < 0.67 ? "" : "";
    }

    // ---------------------------------------------------------------- Stats

    Grid BuildStats()
    {
        var page = UI.Columns(UI.Star, UI.Px(8), UI.Star, UI.Px(8), UI.Star, UI.Px(8), UI.Star);
        cpuGraph = new Graph(Color.FromRgb(0x6F, 0x8C, 0xFF));
        gpuGraph = new Graph(Color.FromRgb(0xB9, 0x7C, 0xFF));
        netGraph = new Graph(Color.FromRgb(0x5E, 0xD0, 0xE0)) { AutoScale = true };
        cpuValue = UI.Text("–", 20, UI.Fg, FontWeights.Light);
        gpuValue = UI.Text("–", 20, UI.Fg, FontWeights.Light);
        netDown = UI.Text("–", 14.4, UI.Fg, FontWeights.Normal);
        page.Children.Add(UI.At(GraphCard("CPU", cpuValue, null, cpuGraph), 0));
        var gpuTemp = UI.Text("", 11.2, UI.Dim, FontWeights.SemiBold);
        gpuValue.Tag = gpuTemp;
        page.Children.Add(UI.At(GraphCard("GPU", gpuValue, gpuTemp, gpuGraph), 2));
        netUp = UI.Text("", 11.2, UI.Dim, FontWeights.Normal);
        page.Children.Add(UI.At(GraphCard("Sieť", netDown, netUp, netGraph, true), 4));

        var b = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        b.Children.Add(UI.Text("Batéria", 12, UI.Dim, FontWeights.SemiBold));
        battBig = UI.Text("–", 20, UI.Fg, FontWeights.Light);
        b.Children.Add(battBig);
        battStatus = UI.Text("", 12, UI.Dim, FontWeights.Normal);
        b.Children.Add(battStatus);
        var track = new Grid { Height = 8, Margin = new Thickness(0, 34, 0, 0) };
        track.Children.Add(new Border { Background = UI.B("#2EFFFFFF"), CornerRadius = new CornerRadius(4) });
        battFill = new Border { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        track.Children.Add(battFill);
        b.Children.Add(track);
        var card = UI.Panel(b, new Thickness(12, 12, 12, 12));
        page.Children.Add(UI.At(card, 6));
        return page;
    }

    Border GraphCard(string label, TextBlock value, TextBlock extra, Graph graph) { return GraphCard(label, value, extra, graph, false); }

    // extraBelow puts the second reading under the first (upload under download) instead of beside it.
    Border GraphCard(string label, TextBlock value, TextBlock extra, Graph graph, bool extraBelow)
    {
        var g = new Grid();
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        g.Children.Add(UI.Row(UI.Text(label, 12, UI.Dim, FontWeights.SemiBold), 0));
        if (extraBelow)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 3, 0, 0) };
            stack.Children.Add(value);
            stack.Children.Add(extra);
            g.Children.Add(UI.Row(stack, 1));
        }
        else
        {
            var line = UI.Columns(UI.Auto, UI.Star);
            line.Children.Add(UI.At(value, 0));
            if (extra != null) { extra.Margin = new Thickness(6, 4, 0, 0); line.Children.Add(UI.At(extra, 1)); }
            g.Children.Add(UI.Row(line, 1));
        }
        graph.Margin = new Thickness(0, 8, 0, 0);
        graph.Height = double.NaN;
        g.Children.Add(UI.Row(graph, 2));
        return UI.Panel(g, new Thickness(12, 12, 12, 12));
    }

    // 1536 -> "1.5 KB/s", 2500000 -> "2.4 MB/s".
    public static string Speed(double bytes)
    {
        if (bytes < 0) return "–";
        if (bytes < 1024 * 1024) return Math.Round(bytes / 1024) + " KB/s";
        return (bytes / 1024 / 1024).ToString("0.0") + " MB/s";
    }

    void UpdateBattery()
    {
        if (!built) return;
        batteryLabel.Text = batteryPercent < 0 ? "" : batteryPercent + "%" + (onAc ? "  ⚡" : "");
        batteryLabel.Foreground = onAc ? UI.Green : (batteryPercent >= 0 && batteryPercent <= 20 ? UI.Red : UI.Dim);
        battBig.Text = batteryPercent < 0 ? "Bez batérie" : batteryPercent + "%";
        battStatus.Text = !onAc ? "Na batérii" : charging ? "Nabíja sa" : "Pripojené";
        var color = batteryPercent >= 0 && batteryPercent <= 20 && !onAc ? UI.Red : UI.Green;
        battFill.Background = color;
        double full = Math.Max(0, ((FrameworkElement)battFill.Parent).ActualWidth);
        if (full <= 0) full = 120;
        battFill.BeginAnimation(WidthProperty, Anim(full * Math.Max(0, batteryPercent) / 100.0, 600, Spring.Soft, 0));
    }

    // Starts readings that only matter while the panel is open.
    void StartLive()
    {
        UpdateBattery();
        UpdateRadioTiles();
        SetTile(nightTile, NightLight.State() == 1 ? 1 : 0, UI.Orange);
        SetTile(muteTile, volume.Available ? (volume.Muted ? 1 : 0) : -1, UI.Red);
        if (volume.Available)
        {
            volSlider.Value = volume.Level;
            SetVolumeGlyph(volume.Level, volume.Muted);
        }
        ThreadPool.QueueUserWorkItem(delegate
        {
            int b = Brightness.Get();
            Ui(delegate
            {
                brightSlider.IsEnabled = b >= 0;
                brightSlider.Opacity = b >= 0 ? 1 : 0.4;
                if (b >= 0 && !brightSlider.Dragging) brightSlider.Value = b / 100.0;
            });
        });
        UpdateSensors();
        UpdateProgress();
        UpdateTickRate();
    }

    void StopLive()
    {
        UpdateSensors();
        UpdateTickRate();
    }

    // CPU, GPU and network readings (including the GPU temperature) run only while the Stats tab is on screen.
    void UpdateSensors()
    {
        bool want = mode == Mode.Expanded && tab == TabStats;
        if (want && sensorTimer == null) sensorTimer = new System.Threading.Timer(SensorTick, null, 0, 1500);
        else if (!want && sensorTimer != null) { sensorTimer.Dispose(); sensorTimer = null; }
    }

    void SensorTick(object state)
    {
        if (!Monitor.TryEnter(sensorGate)) return;
        try
        {
            double cpu, gpu, down, up;
            int temp;
            sensors.Sample(out cpu, out gpu, out temp, out down, out up);
            Ui(delegate
            {
                if (down >= 0) { netGraph.Add(down); netDown.Text = "\u2193 " + Speed(down); netUp.Text = "\u2191 " + Speed(up); }
                if (cpu >= 0) { cpuGraph.Add(cpu); cpuValue.Text = Math.Round(cpu) + "%"; }
                if (gpu >= 0) { gpuGraph.Add(gpu); gpuValue.Text = Math.Round(gpu) + "%"; }
                ((TextBlock)gpuValue.Tag).Text = temp >= 0 ? temp + " °C" : "";
            });
        }
        catch (Exception ex) { Store.Log("sensors: " + ex.Message); }
        finally { Monitor.Exit(sensorGate); }
    }

    // ---------------------------------------------------------------- media

    async void InitMedia()
    {
        try
        {
            mediaManager = await MediaManager.RequestAsync();
            propsHandler = (s, a) => Ui(RefreshMedia);
            playbackHandler = (s, a) => Ui(RefreshMedia);
            mediaManager.CurrentSessionChanged += (s, a) => Ui(HookSession);
            HookSession();
        }
        catch (Exception ex) { Store.Log("media: " + ex.Message); }
    }

    void HookSession()
    {
        try
        {
            if (session != null)
            {
                session.MediaPropertiesChanged -= propsHandler;
                session.PlaybackInfoChanged -= playbackHandler;
            }
            session = mediaManager.GetCurrentSession();
            if (session != null)
            {
                session.MediaPropertiesChanged += propsHandler;
                session.PlaybackInfoChanged += playbackHandler;
            }
        }
        catch (Exception ex) { Store.Log("media session: " + ex.Message); session = null; }
        RefreshMedia();
    }

    static string PrettyApp(string id)
    {
        if (string.IsNullOrEmpty(id)) return "";
        string s = id;
        int bang = s.LastIndexOf('!');
        if (bang >= 0) s = s.Substring(bang + 1);
        int slash = s.LastIndexOfAny(new[] { '\\', '/' });
        if (slash >= 0) s = s.Substring(slash + 1);
        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);
        if (s.Length > 0) s = char.ToUpper(s[0]) + s.Substring(1);
        return s == "App" ? "" : s;
    }

    // The average colour of the artwork, brightened, tints the island's glow.
    static Color AverageColor(BitmapSource art)
    {
        var small = new FormatConvertedBitmap(new TransformedBitmap(art, new ScaleTransform(8.0 / art.PixelWidth, 8.0 / art.PixelHeight)), PixelFormats.Bgra32, null, 0);
        int w = small.PixelWidth, h = small.PixelHeight;
        var px = new byte[w * h * 4];
        small.CopyPixels(px, w * 4, 0);
        double r = 0, g = 0, b = 0;
        for (int i = 0; i < px.Length; i += 4) { b += px[i]; g += px[i + 1]; r += px[i + 2]; }
        double n = w * h, max = Math.Max(1, Math.Max(r, Math.Max(g, b)) / n);
        double k = 255 / max;
        return Color.FromRgb((byte)Math.Min(255, r / n * k), (byte)Math.Min(255, g / n * k), (byte)Math.Min(255, b / n * k));
    }

    async void RefreshMedia()
    {
        int version = ++mediaVersion;
        var s = session;
        string newTitle = null, newArtist = null;
        bool isPlaying = false;
        ImageSource art = artwork;
        try
        {
            if (s != null)
            {
                isPlaying = s.GetPlaybackInfo().PlaybackStatus == PlaybackStatus.Playing;
                var props = await s.TryGetMediaPropertiesAsync();
                if (version != mediaVersion) return;
                newTitle = props.Title;
                newArtist = props.Artist;
                string key = s.SourceAppUserModelId + "|" + newTitle + "|" + newArtist;
                if (key != mediaKey)
                {
                    art = null;
                    if (props.Thumbnail != null)
                    {
                        var ms = new MemoryStream();
                        using (var ras = await props.Thumbnail.OpenReadAsync())
                        using (var st = ras.AsStreamForRead())
                            st.CopyTo(ms);
                        ms.Position = 0;
                        var bi = new BitmapImage();
                        bi.BeginInit();
                        bi.CacheOption = BitmapCacheOption.OnLoad;
                        bi.DecodePixelWidth = 300;
                        bi.StreamSource = ms;
                        bi.EndInit();
                        bi.Freeze();
                        art = bi;
                    }
                    if (version != mediaVersion) return;
                    mediaKey = key;
                    try { SetTint(art != null ? AverageColor((BitmapSource)art) : Color.FromRgb(0x4A, 0x6C, 0xFF)); } catch (Exception qe) { Store.Quiet("Tabs:534", qe); }
                }
                appName = PrettyApp(s.SourceAppUserModelId);
            }
        }
        catch (Exception ex) { Store.Log("media read: " + ex.Message); }
        if (version != mediaVersion) return;

        if (s == null || string.IsNullOrEmpty(newTitle)) { newTitle = null; newArtist = null; art = null; mediaKey = null; isPlaying = false; appName = null; }
        artwork = art;
        playing = isPlaying;
        title = newTitle;
        artist = newArtist;
        UpdateMediaUi();
        UpdateCollapsed();
        UpdateTickRate();
    }

    async void MediaCommand(int which)
    {
        var s = session;
        if (s == null) return;
        try
        {
            if (which == 0) await s.TrySkipPreviousAsync();
            else if (which == 1) await s.TryTogglePlayPauseAsync();
            else await s.TrySkipNextAsync();
        }
        catch (Exception ex) { Store.Log("media button: " + ex.Message); }
    }

    // ---------------------------------------------------------------- radios and night light

    async void InitRadios()
    {
        try
        {
            await Radio.RequestAccessAsync();
            var all = await Radio.GetRadiosAsync();
            foreach (var r in all)
            {
                if (r.Kind == RadioKind.WiFi && wifi == null) wifi = r;
                else if (r.Kind == RadioKind.Bluetooth && bluetooth == null) bluetooth = r;
            }
            if (wifi != null) wifi.StateChanged += (s, a) => Ui(UpdateRadioTiles);
            if (bluetooth != null) bluetooth.StateChanged += (s, a) => Ui(UpdateRadioTiles);
        }
        catch (Exception ex) { Store.Log("radios: " + ex.Message); }
        UpdateRadioTiles();
    }

    void UpdateRadioTiles()
    {
        if (!built) return;
        SetTile(wifiTile, wifi == null ? -1 : wifi.State == RadioState.On ? 1 : 0, UI.Blue);
        SetTile(btTile, bluetooth == null ? -1 : bluetooth.State == RadioState.On ? 1 : 0, UI.Blue);
    }

    async void ToggleRadio(Radio r)
    {
        if (r == null) return;
        try { await r.SetStateAsync(r.State == RadioState.On ? RadioState.Off : RadioState.On); }
        catch (Exception ex) { Store.Log("radio toggle: " + ex.Message); }
        UpdateRadioTiles();
    }

    void ToggleNightLight()
    {
        int state = NightLight.State();
        if (state < 0 || !NightLight.Set(state == 0))
        {
            try { Process.Start("ms-settings:nightlight"); } catch (Exception qe) { Store.Quiet("Tabs:605", qe); }
            return;
        }
        SetTile(nightTile, state == 0 ? 1 : 0, UI.Orange);
    }
}
