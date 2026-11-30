// Saved data, the data folder (Store), and the small UI pieces the island is built from:
// buttons, panels, sliders, graphs and the spring easing.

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

// ---------------------------------------------------------------- Saved data

public class SavedClip { public string Kind { get; set; } public string Text { get; set; } public string File { get; set; } }
public class SavedShelfItem { public string Path { get; set; } public bool Pinned { get; set; } }

class Clip
{
    public bool IsImage;
    public string Text;
    public byte[] Png;
    public ImageSource Thumb;
    public string Hash;
    public bool Pinned;
    public string File;
    public bool Secret;          // looks like a password or key: shown masked (ClipboardExtras.cs)
    public DateTime Expires;     // MinValue: stays; otherwise forgotten then, unless pinned
}

class ShelfItem
{
    public string Path;
    public bool Pinned;
    public ImageSource Icon;
}

static class Store
{
    public static readonly string Dir = Ostrov.App.DataDir;
    public static string ClipsFile { get { return System.IO.Path.Combine(Dir, "clipboard-pins.json"); } }
    public static string ShelfFile { get { return System.IO.Path.Combine(Dir, "shelf.json"); } }
    public static string ImageDir { get { return System.IO.Path.Combine(Dir, "clip-images"); } }

    // A file that can't be read is kept as "name.bad" (so the next save doesn't wipe it) and logged.
    public static T Load<T>(string file) where T : class
    {
        try { if (File.Exists(file)) return new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Deserialize<T>(File.ReadAllText(file, Encoding.UTF8)); }
        catch (Exception ex)
        {
            Log("load " + System.IO.Path.GetFileName(file) + ": " + ex.Message);
            try { File.Copy(file, file + ".bad", true); } catch (Exception qe) { Store.Quiet("UIParts:73", qe); }
        }
        return null;
    }

    // Writes a temporary file first, so a crash mid-save never leaves half a file.
    public static void Save(string file, object value)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            string tmp = file + ".tmp";
            File.WriteAllText(tmp, new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.Serialize(value), Encoding.UTF8);
            if (File.Exists(file)) File.Replace(tmp, file, null, true); else File.Move(tmp, file);
        }
        catch (Exception ex) { Log("save " + System.IO.Path.GetFileName(file) + ": " + ex.Message); }
    }

    static readonly object logGate = new object();

    // error.log in the data folder. Past 512 KB the old half is kept as error.old.log.
    public static void Log(string text)
    {
        lock (logGate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                string f = System.IO.Path.Combine(Dir, "error.log");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024)
                {
                    string old = System.IO.Path.Combine(Dir, "error.old.log");
                    if (File.Exists(old)) File.Delete(old);
                    File.Move(f, old);
                }
                File.AppendAllText(f, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + text + Environment.NewLine);
            }
            catch (Exception) { }    // nowhere left to report it
        }
    }

    static readonly Dictionary<string, DateTime> quietSeen = new Dictionary<string, DateTime>();

    // For errors that are expected now and then and handled by skipping: logged at most once an hour per place and kind,
    // so a repeating failure leaves one line instead of filling error.log.
    public static void Quiet(string where, Exception ex)
    {
        string key = where + "|" + ex.GetType().Name;
        lock (logGate)
        {
            DateTime last;
            if (quietSeen.TryGetValue(key, out last) && DateTime.Now - last < TimeSpan.FromHours(1)) return;
            quietSeen[key] = DateTime.Now;
        }
        Log(where + ": " + ex.GetType().Name + ": " + ex.Message);
    }
}

// ---------------------------------------------------------------- Small UI pieces

static class UI
{
    public static readonly FontFamily TextFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
    public static readonly FontFamily IconFont = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
    public static readonly Brush Fg = B("#F5F5F7"), Dim = B("#9A9AA6"), Card = B("#14FFFFFF"), Rim = B("#1CFFFFFF"), Panel_ = B("#2A2A33"),
        Selected = B("#30FFFFFF"), Blue = B("#3D7BFF"), Orange = B("#FF9F0A"), Green = B("#30D158"), Red = B("#FF453A"), Purple = B("#9F7BFF");

    static void Spring(ScaleTransform s, double to, double ms)
    {
        var a = new DoubleAnimation(to, TimeSpan.FromMilliseconds(ms)) { EasingFunction = global::Spring.Soft };
        Timeline.SetDesiredFrameRate(a, Display.Cached);
        s.BeginAnimation(ScaleTransform.ScaleXProperty, a);
        s.BeginAnimation(ScaleTransform.ScaleYProperty, a);
    }

    // A bright edge that catches the light at the top-left and fades round to the bottom-right.
    public static readonly Brush Specular = MakeSpecular();

    static Brush MakeSpecular()
    {
        var b = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0xB0, 255, 255, 255), 0));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x1A, 255, 255, 255), 0.5));
        b.GradientStops.Add(new GradientStop(Color.FromArgb(0x50, 255, 255, 255), 1));
        b.Freeze();
        return b;
    }

    // A tinted glass fill: a lighter top fading to the colour itself.
    public static Brush GlassFill(Color c, byte alpha)
    {
        var top = Color.FromArgb(alpha, (byte)(c.R + (255 - c.R) * 0.3), (byte)(c.G + (255 - c.G) * 0.3), (byte)(c.B + (255 - c.B) * 0.3));
        var bottom = Color.FromArgb((byte)(alpha * 0.8), c.R, c.G, c.B);
        var b = new LinearGradientBrush(top, bottom, 90);
        b.Freeze();
        return b;
    }

    // A round glass badge for an icon: tinted fill, bright rim and a soft shine across the top.
    // Icons go into the Grid that is its Child.
    public static Border GlassBadge(double size, double shine)
    {
        var shineBrush = new LinearGradientBrush(Color.FromArgb(0x66, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90);
        shineBrush.Freeze();
        var g = new Grid();
        g.Children.Add(new System.Windows.Shapes.Ellipse { Height = shine, Margin = new Thickness(size * 0.12, 1.5, size * 0.12, 0), VerticalAlignment = VerticalAlignment.Top, Fill = shineBrush, IsHitTestVisible = false });
        return new Border
        {
            Width = size, Height = size, CornerRadius = new CornerRadius(size / 2),
            Background = GlassFill(Color.FromRgb(0x9A, 0x9A, 0xAA), 0x3C), BorderBrush = Specular, BorderThickness = new Thickness(1), Child = g,
        };
    }

    public static Brush B(string hex)
    {
        var b = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
        b.Freeze();
        return b;
    }

    public static TextBlock Text(string s, double size, Brush fg, FontWeight weight)
    {
        return new TextBlock { Text = s, FontSize = size, Foreground = fg, FontWeight = weight, FontFamily = TextFont, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    }

    public static TextBlock Icon(string glyph, double size, Brush fg)
    {
        return new IconBlock { Text = glyph, FontSize = size, Foreground = fg, FontFamily = IconFont, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
    }

    // An icon whose drawn shape, not its line box, is centred. The icon font sits its glyphs high in
    // the line, so a plainly centred icon looked higher than the words next to it.
    public class IconBlock : TextBlock
    {
    static readonly Dictionary<string, double> offsets = new Dictionary<string, double>();
    static readonly Typeface face = new Typeface(UI.IconFont, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    readonly TranslateTransform shift = new TranslateTransform();

    static IconBlock()
    {
        PropertyChangedCallback recentre = (d, e) => { var b = (IconBlock)d; b.shift.Y = Offset(b.Text, b.FontSize); };
        TextProperty.OverrideMetadata(typeof(IconBlock), new FrameworkPropertyMetadata(string.Empty, recentre));
        FontSizeProperty.OverrideMetadata(typeof(IconBlock), new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender, recentre));
    }

    public IconBlock() { RenderTransform = shift; }

    static double Offset(string glyph, double size)
    {
        if (string.IsNullOrEmpty(glyph)) return 0;
        string key = glyph + "|" + size;
        double y;
        if (offsets.TryGetValue(key, out y)) return y;
        try
        {
#pragma warning disable 618
            var text = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, Brushes.White);
#pragma warning restore 618
            var box = text.BuildGeometry(new Point(0, 0)).Bounds;
            y = box.IsEmpty ? 0 : text.Height / 2 - (box.Top + box.Height / 2);
        }
        catch (Exception) { y = 0; }
        offsets[key] = y;
        return y;
    }
    }

    // A clickable rounded box. It lightens on hover and stops the click reaching whatever is behind it.
    public static Border Button(UIElement child, double width, double height, double radius, Brush background, Action click)
    {
        var b = new Border { Child = child, CornerRadius = new CornerRadius(radius), Background = background ?? Brushes.Transparent, Cursor = Cursors.Hand };
        if (width > 0) b.Width = width;
        if (height > 0) b.Height = height;
        bool pressed = false;
        var scale = new ScaleTransform(1, 1);
        b.RenderTransform = scale;
        b.RenderTransformOrigin = new Point(0.5, 0.5);
        b.MouseEnter += delegate { b.Opacity = 0.8; };
        b.MouseLeave += delegate { b.Opacity = 1; if (pressed) Spring(scale, 1, 420); pressed = false; };
        b.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { pressed = true; e.Handled = true; Spring(scale, 0.94, 260); };
        b.MouseLeftButtonUp += delegate(object s, MouseButtonEventArgs e)
        {
            e.Handled = true;
            if (!pressed) return;
            pressed = false;
            Spring(scale, 1, 480);
            if (click != null) click();
        };
        return b;
    }

    public static Border Panel(UIElement child, Thickness padding)
    {
        return new Border { Child = child, Background = Card, BorderBrush = Rim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(20), Padding = padding };
    }

    public static Grid Columns(params GridLength[] widths)
    {
        var g = new Grid();
        foreach (var w in widths) g.ColumnDefinitions.Add(new ColumnDefinition { Width = w });
        return g;
    }

    public static T At<T>(T e, int column) where T : UIElement { Grid.SetColumn(e, column); return e; }
    public static T Row<T>(T e, int row) where T : UIElement { Grid.SetRow(e, row); return e; }
    public static readonly GridLength Auto = GridLength.Auto, Star = new GridLength(1, GridUnitType.Star);
    public static GridLength Px(double v) { return new GridLength(v); }
}

// An iOS-style fat slider: a rounded track whose white fill follows the mouse.
class BarSlider : Grid
{
    readonly Border fill = new Border { Background = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xD8, 0xDA, 0xE6), 90), HorizontalAlignment = HorizontalAlignment.Left, CornerRadius = new CornerRadius(16) };
    public readonly TextBlock Glyph;
    double value;
    public event Action<double> Changed;

    public BarSlider(string glyph, Action iconClick)
    {
        Height = 42;
        Cursor = Cursors.Hand;
        Children.Add(new Border { Background = UI.Card, BorderBrush = UI.Rim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16) });
        Children.Add(fill);
        Glyph = UI.Icon(glyph, 16, UI.B("#8E8E93"));
        Glyph.HorizontalAlignment = HorizontalAlignment.Left;
        Glyph.Margin = new Thickness(14, 0, 0, 0);
        Glyph.Background = Brushes.Transparent;
        if (iconClick != null) Glyph.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; iconClick(); };
        Children.Add(Glyph);
        SizeChanged += delegate { Redraw(); };
        MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { CaptureMouse(); FromMouse(e); e.Handled = true; };
        MouseMove += delegate(object s, MouseEventArgs e) { if (IsMouseCaptured) FromMouse(e); };
        MouseLeftButtonUp += delegate { ReleaseMouseCapture(); };
        MouseWheel += delegate(object s, MouseWheelEventArgs e) { Set(value + (e.Delta > 0 ? 0.02 : -0.02)); e.Handled = true; };
    }

    public bool Dragging { get { return IsMouseCaptured; } }
    public double Value { get { return value; } set { this.value = Math.Max(0, Math.Min(1, value)); Redraw(); } }

    void FromMouse(MouseEventArgs e) { Set(e.GetPosition(this).X / Math.Max(1, ActualWidth)); }

    void Set(double v)
    {
        Value = v;
        var h = Changed;
        if (h != null) h(value);
    }

    void Redraw() { fill.Width = ActualWidth * value; }
}

// The iOS Control Center slider: a tall frosted pill whose white fill rises from the bottom.
// Dragging follows the finger exactly; changes made elsewhere glide in on a spring.
class VerticalBarSlider : Grid
{
    readonly Border fill = new Border { VerticalAlignment = VerticalAlignment.Bottom, Height = 0 };
    readonly Border shape = new Border();
    public readonly TextBlock Glyph;
    readonly Brush glyphLight = UI.B("#E6FFFFFF"), glyphDark = UI.B("#5A5A66");
    readonly RectangleGeometry clipShape = new RectangleGeometry();
    double value;
    public event Action<double> Changed;

    public VerticalBarSlider(string glyph, Action iconClick)
    {
        Cursor = Cursors.Hand;
        var fillBrush = new LinearGradientBrush(Color.FromRgb(0xFF, 0xFF, 0xFF), Color.FromRgb(0xE2, 0xE4, 0xEE), 90);
        fillBrush.Freeze();
        fill.Background = fillBrush;
        shape.Background = UI.Card;
        Children.Add(shape);
        Children.Add(fill);
        // Inset so the slider's rounded clip doesn't shave the rim off along the curves.
        Children.Add(new Border { BorderBrush = UI.Specular, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(23.25), Margin = new Thickness(0.75), IsHitTestVisible = false, Opacity = 0.7 });
        Glyph = UI.Icon(glyph, 18, glyphLight);
        Glyph.VerticalAlignment = VerticalAlignment.Bottom;
        Glyph.Margin = new Thickness(0, 0, 0, 16);
        Glyph.Background = Brushes.Transparent;
        if (iconClick != null) Glyph.MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { e.Handled = true; iconClick(); };
        Children.Add(Glyph);
        Clip = clipShape;
        SizeChanged += delegate
        {
            clipShape.Rect = new Rect(0, 0, ActualWidth, ActualHeight);
            clipShape.RadiusX = clipShape.RadiusY = 24;
            fill.BeginAnimation(HeightProperty, null);
            Redraw();
        };
        MouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { CaptureMouse(); FromMouse(e); e.Handled = true; };
        MouseMove += delegate(object s, MouseEventArgs e) { if (IsMouseCaptured) FromMouse(e); };
        MouseLeftButtonUp += delegate { ReleaseMouseCapture(); };
        MouseWheel += delegate(object s, MouseWheelEventArgs e) { Set(value + (e.Delta > 0 ? 0.03 : -0.03), true); e.Handled = true; };
    }

    public bool Dragging { get { return IsMouseCaptured; } }

    // Setting Value from outside (a key press, the volume pop-up) animates the fill.
    public double Value { get { return value; } set { this.value = Math.Max(0, Math.Min(1, value)); Glide(); } }

    void FromMouse(MouseEventArgs e) { Set(1 - e.GetPosition(this).Y / Math.Max(1, ActualHeight), false); }

    void Set(double v, bool glide)
    {
        value = Math.Max(0, Math.Min(1, v));
        if (glide) Glide(); else { fill.BeginAnimation(HeightProperty, null); Redraw(); }
        var h = Changed;
        if (h != null) h(value);
    }

    void Glide()
    {
        var a = new DoubleAnimation(ActualHeight * value, TimeSpan.FromMilliseconds(420)) { EasingFunction = Spring.Soft };
        Timeline.SetDesiredFrameRate(a, Display.Cached);
        fill.BeginAnimation(HeightProperty, a);
        Glyph.Foreground = value > 0.2 ? glyphDark : glyphLight;
    }

    void Redraw()
    {
        fill.Height = ActualHeight * value;
        Glyph.Foreground = value > 0.2 ? glyphDark : glyphLight;
    }
}

// A small line graph that remembers the last 40 readings (60 seconds at 1.5 s per reading).
class Graph : FrameworkElement
{
    readonly double[] data = new double[40];
    int count;
    readonly Pen pen;
    readonly Brush area;
    public bool AutoScale;    // for network speed: the top of the graph follows the busiest recent reading

    public Graph(Color color)
    {
        pen = new Pen(new SolidColorBrush(color), 1.6) { LineJoin = PenLineJoin.Round };
        pen.Freeze();
        var gradient = new LinearGradientBrush(Color.FromArgb(90, color.R, color.G, color.B), Color.FromArgb(0, color.R, color.G, color.B), 90);
        gradient.Freeze();
        area = gradient;
        Height = 40;
    }

    public void Add(double v)
    {
        if (count < data.Length) data[count++] = v;
        else { Array.Copy(data, 1, data, 0, data.Length - 1); data[data.Length - 1] = v; }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (count < 2 || w <= 0) return;
        double step = w / (data.Length - 1);
        double x0 = w - (count - 1) * step;
        double top = 100;
        if (AutoScale)
        {
            top = 64 * 1024;
            for (int i = 0; i < count; i++) top = Math.Max(top, data[i] * 1.2);
        }
        var line = new StreamGeometry();
        var fillShape = new StreamGeometry();
        using (var c = line.Open())
        using (var f = fillShape.Open())
        {
            f.BeginFigure(new Point(x0, h), true, true);
            for (int i = 0; i < count; i++)
            {
                var p = new Point(x0 + i * step, h - 1 - Math.Max(0, Math.Min(top, data[i])) / top * (h - 2));
                if (i == 0) c.BeginFigure(p, false, false); else c.LineTo(p, true, true);
                f.LineTo(p, false, false);
            }
            f.LineTo(new Point(w, h), false, false);
        }
        line.Freeze();
        fillShape.Freeze();
        dc.DrawGeometry(area, null, fillShape);
        dc.DrawGeometry(null, pen, line);
    }
}

// ---------------------------------------------------------------- The island

// A damped spring, like iOS uses: a quick start, a slight overshoot and a soft settle.
class Spring : EasingFunctionBase
{
    double damping = 0.78;

    public static readonly Spring Soft = Make(0.86), Bouncy = Make(0.7);

    static Spring Make(double damping)
    {
        var s = new Spring { damping = damping, EasingMode = EasingMode.EaseIn };
        s.Freeze();
        return s;
    }

    protected override double EaseInCore(double t)
    {
        double w = 6.6 / damping;
        double wd = w * Math.Sqrt(1 - damping * damping);
        return 1 - Math.Exp(-damping * w * t) * (Math.Cos(wd * t) + damping * w / wd * Math.Sin(wd * t));
    }

    protected override Freezable CreateInstanceCore() { return new Spring { damping = damping }; }
}

static class TextBlockExtensions
{
    // Tabular digits so the countdown in the pill doesn't wobble.
    public static void FontFeatures(this TextBlock t) { System.Windows.Documents.Typography.SetNumeralAlignment(t, FontNumeralAlignment.Tabular); }
}
