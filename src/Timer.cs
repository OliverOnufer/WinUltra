// The timer tab: countdown, Pomodoro buttons and the stopwatch (the Pomodoro cycle itself is in Extras.cs).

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
    // ---------------------------------------------------------------- timer and stopwatch

    Grid BuildTimer()
    {
        var page = UI.Columns(UI.Px(300), UI.Px(10), UI.Star);

        var t = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        pomoLabel = UI.Text("", 11.5, UI.Dim, FontWeights.SemiBold);
        pomoLabel.HorizontalAlignment = HorizontalAlignment.Center;
        t.Children.Add(pomoLabel);
        timerText = UI.Text("15:00", 30, UI.Fg, FontWeights.Light);
        timerText.HorizontalAlignment = HorizontalAlignment.Center;
        timerText.FontFeatures();
        t.Children.Add(timerText);
        var presets = presetPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0) };
        foreach (int m in Ostrov.App.Options.Presets())
        {
            int minutes = m;
            presets.Children.Add(Pad(UI.Button(Centered(UI.Text(m + " min", 12, UI.Fg, FontWeights.SemiBold)), 56, 28, 14, UI.Card, delegate { StartPlain(minutes); })));
        }
        t.Children.Add(presets);
        var custom = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        custom.Children.Add(Pad(UI.Button(UI.Icon("", 11, UI.Fg), 28, 28, 14, UI.Card, delegate { customMinutes = Math.Max(1, customMinutes - (customMinutes > 10 ? 5 : 1)); RenderTimer(); })));
        customLabel = UI.Text("15 min", 12.5, UI.Fg, FontWeights.SemiBold);
        customLabel.Width = 52;
        customLabel.TextAlignment = TextAlignment.Center;
        custom.Children.Add(customLabel);
        custom.Children.Add(Pad(UI.Button(UI.Icon("", 11, UI.Fg), 28, 28, 14, UI.Card, delegate { customMinutes = Math.Min(600, customMinutes + (customMinutes >= 10 ? 5 : 1)); RenderTimer(); })));
        custom.Children.Add(Pad(UI.Button(Centered(UI.Text("Štart", 12, UI.Fg, FontWeights.SemiBold)), 56, 28, 14, UI.Orange, delegate { StartPlain(customMinutes); })));
        t.Children.Add(custom);
        var tControls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        timerPauseLabel = UI.Text("Pauza", 12, UI.Fg, FontWeights.SemiBold);
        tControls.Children.Add(Pad(UI.Button(Centered(focusLabel = UI.Text("Focus " + Ostrov.App.Options.FocusMinutes, 12, UI.Fg, FontWeights.SemiBold)), 78, 28, 14, UI.Purple, StartFocus)));
        tControls.Children.Add(Pad(UI.Button(Centered(timerPauseLabel), 72, 28, 14, UI.Card, PauseTimer)));
        tControls.Children.Add(Pad(UI.Button(Centered(UI.Text("Zrušiť", 12, UI.Fg, FontWeights.SemiBold)), 72, 28, 14, UI.Card, CancelTimer)));
        t.Children.Add(tControls);
        page.Children.Add(UI.At(UI.Panel(t, new Thickness(8)), 0));

        var w = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        w.Children.Add(Centered(UI.Text("Stopky", 12, UI.Dim, FontWeights.SemiBold)));
        swText = UI.Text("0:00.0", 30, UI.Fg, FontWeights.Light);
        swText.HorizontalAlignment = HorizontalAlignment.Center;
        swText.FontFeatures();
        w.Children.Add(swText);
        var wControls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 10, 0, 0) };
        swStartLabel = UI.Text("Štart", 12, UI.Fg, FontWeights.SemiBold);
        wControls.Children.Add(Pad(UI.Button(Centered(swStartLabel), 66, 28, 14, UI.Green, delegate
        {
            if (stopwatch.IsRunning) stopwatch.Stop(); else stopwatch.Start();
            RenderTimer();
            UpdateTickRate();
            UpdateCollapsed();
        })));
        wControls.Children.Add(Pad(UI.Button(Centered(UI.Text("Vynuluj", 12, UI.Fg, FontWeights.SemiBold)), 66, 28, 14, UI.Card, delegate { stopwatch.Reset(); RenderTimer(); UpdateTickRate(); UpdateCollapsed(); })));
        w.Children.Add(wControls);
        w.Children.Add(BuildWeek());    // focus blocks of the last 7 days (Extras.cs)
        page.Children.Add(UI.At(UI.Panel(w, new Thickness(8)), 2));
        return page;
    }

    static UIElement Centered(TextBlock t) { t.HorizontalAlignment = HorizontalAlignment.Center; return t; }
    static Border Pad(Border b) { b.Margin = new Thickness(3, 0, 3, 0); return b; }

    TimeSpan TimerLeft() { return timerPaused ? timerLeft : timerEnd - DateTime.Now; }

    void StartTimer(int minutes)
    {
        timerRunning = true;
        timerPaused = false;
        timerEnd = DateTime.Now.AddMinutes(minutes);
        RenderTimer();
        UpdateTickRate();
        UpdateCollapsed();
        SaveTimerState();
    }

    void PauseTimer()
    {
        if (!timerRunning) return;
        if (timerPaused) { timerEnd = DateTime.Now + timerLeft; timerPaused = false; }
        else { timerLeft = timerEnd - DateTime.Now; timerPaused = true; }
        RenderTimer();
        SaveTimerState();
    }

    // A 25-minute focus session: the pill turns purple and the island holds back notification pop-ups.
    void StartFocus()
    {
        pomoPhase = PomoPhase.Focus;
        StartTimer(Ostrov.App.Options.FocusMinutes);
        focusMode = true;
        RenderTimer();
        UpdateCollapsed();
        SaveTimerState();
    }

    void CancelTimer()
    {
        focusMode = false;
        pomoPhase = PomoPhase.None;
        pomoBlock = 0;
        timerRunning = false;
        timerPaused = false;
        RenderTimer();
        UpdateTickRate();
        UpdateCollapsed();
        SaveTimerState();
    }

    void RenderTimer()
    {
        if (!built) return;
        timerText.Text = timerRunning ? Format(TimerLeft()) : Format(TimeSpan.FromMinutes(customMinutes));
        timerText.Foreground = timerRunning ? TimerTone() : UI.Fg;
        RenderPomodoro();
        timerPauseLabel.Text = timerPaused ? "Pokračuj" : "Pauza";
        customLabel.Text = customMinutes + " min";
        var e = stopwatch.Elapsed;
        swText.Text = string.Format("{0}:{1:00}.{2}", (int)e.TotalMinutes, e.Seconds, e.Milliseconds / 100);
        swStartLabel.Text = stopwatch.IsRunning ? "Zastav" : "Štart";
    }

    // The tick only runs while something on screen needs it: a timer, the stopwatch, or the song position.
    void UpdateTickRate()
    {
        bool songVisible = mode == Mode.Expanded && tab == TabMedia && playing;
        bool needed = timerRunning || stopwatch.IsRunning || songVisible;
        if (!needed) { tickTimer.Stop(); return; }
        int ms = mode == Mode.Expanded && tab == TabTimer && stopwatch.IsRunning ? 100 : 1000;
        if (tickTimer.Interval.TotalMilliseconds != ms) tickTimer.Interval = TimeSpan.FromMilliseconds(ms);
        if (!tickTimer.IsEnabled) tickTimer.Start();
    }

    void Tick()
    {
        if (timerRunning && !timerPaused && DateTime.Now >= timerEnd)
        {
            timerRunning = false;
            TimerDone();
            UpdateCollapsed();
        }
        if (mode == Mode.Expanded && tab == TabTimer) RenderTimer();
        if (mode == Mode.Expanded && tab == TabMedia) UpdateProgress();
        if (mode == Mode.Collapsed && !hidden)
        {
            if (timerRunning) pillText.Text = Format(TimerLeft());
            else if (stopwatch.IsRunning) pillText.Text = Format(stopwatch.Elapsed);
        }
        UpdateTickRate();
    }

    void TimerDone()
    {
        if (PomodoroNext()) return;    // Pomodoro: the next focus or break starts by itself (Extras.cs)
        SaveTimerState();
        bool wasFocus = focusMode;
        focusMode = false;
        try { new SoundPlayer(System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), @"Media\Alarm01.wav")).Play(); }
        catch (Exception) { SystemSounds.Exclamation.Play(); }
        RenderTimer();
        if (mode == Mode.Expanded) { SelectTab(TabTimer); return; }
        var p = wasFocus ? MakePopup("\uE708", UI.Purple, "Focus skončil", false) : MakePopup(ClockGlyph, UI.Orange, "Časovač skončil", false);
        p.Value.Text = "";
        ShowPopup(p.Root, 240, PopH, 6000, true);
    }
}
