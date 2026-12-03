// Ostrov.exe --perftest out.txt: opens the island, goes through every tab and closes it again three
// times, timing each frame, then writes what it saw and quits. Ostrov must not be running already.
// OSTROV_FPS=72 tries another frame rate; OSTROV_PERF_OFF=aurora,glass,rim,pages leaves layers out.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

partial class Island
{
    public static string PerfOut;

    class PerfPhase { public string Name; public double Start, Sync; public List<double> Frames = new List<double>(); }

    readonly Stopwatch perfClock = new Stopwatch();
    readonly List<PerfPhase> perfPhases = new List<PerfPhase>();
    PerfPhase perfNow;
    double perfLastFrame = -1;
    string perfOff;

    void StartPerfTest()
    {
        perfClock.Start();
        var off = (Environment.GetEnvironmentVariable("OSTROV_PERF_OFF") ?? "").Split(',');
        if (off.Contains("aurora")) aurora.Visibility = Visibility.Collapsed;
        if (off.Contains("glass")) glass.Visibility = Visibility.Collapsed;
        if (off.Contains("rim")) rimOverlay.Visibility = Visibility.Collapsed;
        if (off.Contains("pages")) Later(3000, delegate { expandedLayer.Visibility = Visibility.Hidden; expandedLayer.IsVisibleChanged += delegate { expandedLayer.Visibility = Visibility.Hidden; }; });
        perfOff = string.Join(",", off);
        int fps;
        if (int.TryParse(Environment.GetEnvironmentVariable("OSTROV_FPS"), out fps)) Fps = fps;
        CompositionTarget.Rendering += PerfFrame;
        var steps = new List<Tuple<int, string, Action>>();
        for (int round = 0; round < 3; round++)
        {
            steps.Add(Tuple.Create(150, "príprava", (Action)delegate { PrepareExpand(); }));    // the mouse arrives
            steps.Add(Tuple.Create(1500, "rozbalenie", (Action)delegate { Expand(true); }));
            for (int i = 0; i < TabCount; i++)
            {
                int t = (tab + 1 + i) % TabCount;
                steps.Add(Tuple.Create(1000, "karta " + t, (Action)delegate { SelectTab(t); }));
            }
            steps.Add(Tuple.Create(1000, "zbalenie", (Action)delegate { pinnedOpen = false; Collapse(); }));
        }
        int k = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(6000) };    // after the panel is built ahead of time
        timer.Tick += delegate
        {
            if (k == steps.Count) { timer.Stop(); FinishPerfTest(); return; }
            var s = steps[k++];
            timer.Interval = TimeSpan.FromMilliseconds(s.Item1);
            var p = new PerfPhase { Name = s.Item2, Start = perfClock.Elapsed.TotalMilliseconds };
            perfNow = p;
            perfPhases.Add(p);
            s.Item3();
            p.Sync = perfClock.Elapsed.TotalMilliseconds - p.Start;
        };
        timer.Start();
    }

    void PerfFrame(object sender, EventArgs e)
    {
        double now = perfClock.Elapsed.TotalMilliseconds;
        if (perfNow != null && now - perfNow.Start < 700) perfNow.Frames.Add(now);
        perfLastFrame = now;
    }

    void FinishPerfTest()
    {
        CompositionTarget.Rendering -= PerfFrame;
        double frame = 1000.0 / Fps;
        var r = new StringBuilder();
        r.AppendLine("Ostrov perftest " + DateTime.Now + ", " + Fps + " Hz (snímka " + frame.ToString("0.0") + " ms), tier " + (RenderCapability.Tier >> 16) + ", vypnuté: " + perfOff);
        var all = perfPhases.SelectMany(p => { var g = new List<double>(); for (int i = 1; i < p.Frames.Count; i++) g.Add(p.Frames[i] - p.Frames[i - 1]); return g; }).ToList();
        double mean = all.Average(), sd = Math.Sqrt(all.Sum(g => (g - mean) * (g - mean)) / all.Count);
        r.AppendLine(string.Format("SPOLU: priemer {0:0.0} ms, odchýlka {4:0.0} ms, max {1:0.0} ms, pomalých {2} z {3}, nad 25 ms {5}", mean, all.Max(), all.Count(g => g > frame * 1.5), all.Count, sd, all.Count(g => g > 25)));
        r.AppendLine("fáza            sync ms  1. snímka ms  snímok/700ms  priemer ms  max ms  > 1,5× snímky");
        foreach (var p in perfPhases)
        {
            var f = p.Frames;
            var gaps = new List<double>();
            for (int i = 1; i < f.Count; i++) gaps.Add(f[i] - f[i - 1]);
            double first = f.Count > 0 ? f[0] - p.Start : -1;
            r.AppendLine(string.Format("{0,-15} {1,7:0.0}  {2,12:0.0}  {3,12}  {4,10:0.0}  {5,6:0.0}  {6,5}",
                p.Name, p.Sync, first, f.Count, gaps.Count > 0 ? gaps.Average() : 0, gaps.Count > 0 ? gaps.Max() : 0, gaps.Count(g => g > frame * 1.5)));
        }
        File.WriteAllText(PerfOut, r.ToString(), Encoding.UTF8);
        Application.Current.Shutdown();
    }
}
