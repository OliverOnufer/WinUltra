// The shelf tab: files dropped on the island, pinned launch tiles, drag out, zip and smaller copies.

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
    // ---------------------------------------------------------------- shelf

    Grid BuildShelf()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        var head = UI.Columns(UI.Auto, UI.Star);
        head.Margin = new Thickness(4, 0, 0, 8);
        head.Children.Add(UI.At(UI.Text("Polica", 13, UI.Fg, FontWeights.SemiBold), 0));
        var hint = UI.Text("Súbor vytiahneš myšou. Pripnuté ostanú po ruke.", 12, UI.Dim, FontWeights.Normal);
        hint.Margin = new Thickness(10, 0, 0, 0);
        head.Children.Add(UI.At(hint, 1));
        page.Children.Add(UI.Row(head, 0));
        shelfList = new StackPanel();
        page.Children.Add(UI.Row(new ScrollViewer { Content = shelfList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden }, 1));
        return page;
    }

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (draggingOut || !e.Data.GetDataPresent(DataFormats.FileDrop)) { e.Effects = DragDropEffects.None; return; }
        e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
        dragInside = true;
        leaveTimer.Stop();
        if (mode != Mode.Expanded) Expand(false);
        if (tab != TabShelf) SelectTab(TabShelf);
    }

    void OnDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        dragInside = false;
        if (draggingOut) { e.Effects = DragDropEffects.None; return; }
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (paths == null) { e.Effects = DragDropEffects.None; return; }
        foreach (var p in paths)
            if (!shelf.Any(s => string.Equals(s.Path, p, StringComparison.OrdinalIgnoreCase)))
                shelf.Insert(0, new ShelfItem { Path = p });
        e.Effects = (e.AllowedEffects & DragDropEffects.Link) != 0 ? DragDropEffects.Link : DragDropEffects.Copy;
        SaveShelf();
        RenderShelf();
        leaveTimer.Start();
    }

    static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

    static ImageSource FileIcon(string path)
    {
        try
        {
            IntPtr icon = Native.LargeIcon(path);
            if (icon == IntPtr.Zero)
            {
                var info = new Native.SHFILEINFO();
                Native.SHGetFileInfo(path, 0, ref info, (uint)Marshal.SizeOf(info), 0x100);    // SHGFI_ICON, large
                icon = info.hIcon;
            }
            if (icon == IntPtr.Zero) return null;
            var src = Imaging.CreateBitmapSourceFromHIcon(icon, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            Native.DestroyIcon(icon);
            src.Freeze();
            return src;
        }
        catch (Exception) { return null; }
    }

    void RenderShelf()
    {
        if (!built) return;
        shelfList.Children.Clear();
        if (shelf.Count == 0)
        {
            var drop = new Border
            {
                Height = 150, CornerRadius = new CornerRadius(20), BorderThickness = new Thickness(1.5),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x44, 255, 255, 255)), Background = UI.Card,
            };
            var s = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            s.Children.Add(UI.Icon("", 28, UI.Dim));
            var t = UI.Text("Sem pusti súbory, priečinky alebo appky", 14, UI.Dim, FontWeights.SemiBold);
            t.HorizontalAlignment = HorizontalAlignment.Center;
            t.Margin = new Thickness(0, 8, 0, 0);
            s.Children.Add(t);
            drop.Child = s;
            shelfList.Children.Add(drop);
            return;
        }

        // Pinned files, folders and apps sit at the top as one-click launch tiles.
        var pinned = shelf.Where(x => x.Pinned).ToList();
        if (pinned.Count > 0)
        {
            var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 2) };
            foreach (var it in pinned) wrap.Children.Add(LaunchTile(it));
            shelfList.Children.Add(wrap);
        }
        foreach (var it in shelf.Where(x => !x.Pinned)) shelfList.Children.Add(ShelfRow(it));
    }

    Border LaunchTile(ShelfItem item)
    {
        bool there = Exists(item.Path);
        if (item.Icon == null && there) item.Icon = FileIcon(item.Path);
        var g = new Grid { Width = 70 };
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(item.Icon != null && there ? (UIElement)new Image { Source = item.Icon, Width = 32, Height = 32 } : UI.Icon("", 22, UI.Dim));
        string name = System.IO.Path.GetFileNameWithoutExtension(item.Path.TrimEnd('\\'));
        if (string.IsNullOrEmpty(name)) name = item.Path;
        var label = UI.Text(name, 11.2, there ? UI.Fg : UI.Dim, FontWeights.Normal);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.MaxWidth = 64;
        label.Margin = new Thickness(0, 5, 0, 0);
        s.Children.Add(label);
        g.Children.Add(s);
        var unpin = UI.Button(UI.Icon("", 10, UI.Fg), 20, 20, 10, UI.B("#66000000"), delegate { item.Pinned = false; SaveShelf(); RenderShelf(); });
        unpin.HorizontalAlignment = HorizontalAlignment.Right;
        unpin.VerticalAlignment = VerticalAlignment.Top;
        unpin.Margin = new Thickness(0, -6, -2, 0);
        unpin.Visibility = Visibility.Hidden;
        unpin.ToolTip = "Odopnúť";
        g.Children.Add(unpin);
        var tile = new Border { Child = g, Background = UI.Card, BorderBrush = UI.Rim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(16), Padding = new Thickness(4, 10, 4, 8), Margin = new Thickness(0, 0, 6, 6), Cursor = Cursors.Hand, ToolTip = item.Path };
        tile.MouseEnter += delegate { unpin.Visibility = Visibility.Visible; };
        tile.MouseLeave += delegate { unpin.Visibility = Visibility.Hidden; };
        HookDragAndOpen(tile, item, there);
        return tile;
    }

    Border ShelfRow(ShelfItem item)
    {
        bool there = Exists(item.Path);
        if (item.Icon == null && there) item.Icon = FileIcon(item.Path);
        var row = UI.Columns(UI.Px(40), UI.Star, UI.Auto, UI.Auto, UI.Auto);
        UIElement icon = item.Icon != null && there ? (UIElement)new Image { Source = item.Icon, Width = 32, Height = 32 } : UI.Icon("", 20, UI.Dim);
        row.Children.Add(UI.At(icon, 0));
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4, 0, 8, 0) };
        text.Children.Add(UI.Text(System.IO.Path.GetFileName(item.Path.TrimEnd('\\')), 13, there ? UI.Fg : UI.Dim, FontWeights.SemiBold));
        text.Children.Add(UI.Text(there ? System.IO.Path.GetDirectoryName(item.Path) : "Chýba: presunuté alebo zmazané", 11, there ? UI.Dim : UI.Red, FontWeights.Normal));
        row.Children.Add(UI.At(text, 1));

        // Quick actions appear while the mouse is on the row.
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed };
        if (there)
        {
            string path = item.Path;
            actions.Children.Add(ActionButton("", "Kopírovať cestu", b => { Clipboard.SetText(path); Done(b); }));
            actions.Children.Add(ActionButton("", "Kopírovať súbor (vložíš ho cez Ctrl+V)", b => CopyFileItself(path, b)));
            actions.Children.Add(ActionButton("", "Zdieľať", b => ShareItem(path)));
            if (File.Exists(path)) actions.Children.Add(ActionButton("", "Otvoriť v…", b => OpenWith(path)));
            actions.Children.Add(ActionButton("", "Ukázať v priečinku", b => { try { Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception ex) { Store.Log("show in folder: " + ex.Message); } }));
            actions.Children.Add(ActionButton("", "Zip", b => ZipItem(path, b)));
            if (IsImage(path)) actions.Children.Add(ActionButton("", "Zmenšená kópia", b => ShrinkImage(path, b)));
        }
        row.Children.Add(UI.At(actions, 2));
        var pin = UI.Button(UI.Icon("", 13, UI.Dim), 30, 30, 15, null, delegate { item.Pinned = true; SaveShelf(); RenderShelf(); });
        pin.ToolTip = "Pripnúť";
        row.Children.Add(UI.At(pin, 3));
        row.Children.Add(UI.At(UI.Button(UI.Icon("", 12, UI.Dim), 30, 30, 15, null, delegate { shelf.Remove(item); SaveShelf(); RenderShelf(); }), 4));
        var card = new Border { Child = row, Background = UI.Card, BorderBrush = UI.Rim, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(8, 5, 6, 5), Margin = new Thickness(0, 0, 0, 6), Cursor = there ? Cursors.SizeAll : Cursors.Arrow };
        card.MouseEnter += delegate { actions.Visibility = Visibility.Visible; };
        card.MouseLeave += delegate { actions.Visibility = Visibility.Collapsed; };
        HookDragAndOpen(card, item, there);
        return card;
    }

    // Drag out to use the file; a plain click opens it.
    void HookDragAndOpen(Border card, ShelfItem item, bool there)
    {
        card.PreviewMouseLeftButtonDown += delegate(object s, MouseButtonEventArgs e) { dragStart = e.GetPosition(this); dragCandidate = item; };
        card.MouseMove += delegate(object s, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed || dragCandidate != item) return;
            var p = e.GetPosition(this);
            if (Math.Abs(p.X - dragStart.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(p.Y - dragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            dragCandidate = null;
            DragOut(item, card);
        };
        card.MouseLeftButtonUp += delegate
        {
            if (dragCandidate != item) return;
            dragCandidate = null;
            if (there) try { Process.Start(new ProcessStartInfo(item.Path) { UseShellExecute = true }); } catch (Exception ex) { Store.Log("open from shelf: " + ex.Message); }
        };
    }

    Border ActionButton(string glyph, string tip, Action<Border> act)
    {
        Border b = null;
        b = UI.Button(UI.Icon(glyph, 12.8, UI.Fg), 30, 30, 15, null, delegate { act(b); });
        b.ToolTip = tip;
        return b;
    }

    // Shows a green tick on an action button for a moment.
    void Done(Border b)
    {
        var t = b.Child as TextBlock;
        if (t == null) return;
        string old = t.Text;
        t.Text = "";
        t.Foreground = UI.Green;
        Later(1200, delegate { t.Text = old; t.Foreground = UI.Fg; });
    }

    static bool IsImage(string path)
    {
        string e = System.IO.Path.GetExtension(path).ToLowerInvariant();
        return e == ".png" || e == ".jpg" || e == ".jpeg" || e == ".bmp" || e == ".gif" || e == ".tif" || e == ".tiff";
    }

    // "report.zip" -> "report (2).zip" when the name is taken.
    static string FreeName(string path)
    {
        if (!Exists(path)) return path;
        string dir = System.IO.Path.GetDirectoryName(path), name = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string next = System.IO.Path.Combine(dir, name + " (" + i + ")" + ext);
            if (!Exists(next)) return next;
        }
    }

    void AddToShelfTop(string path)
    {
        if (!shelf.Any(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase))) shelf.Insert(0, new ShelfItem { Path = path });
        SaveShelf();
        RenderShelf();
    }

    // Zips a file or folder next to itself, in the background, and puts the zip on the shelf.
    void ZipItem(string path, Border button)
    {
        var t = button.Child as TextBlock;
        if (t != null) t.Foreground = UI.Dim;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                string clean = path.TrimEnd('\\');
                string target = FreeName(clean + ".zip");
                if (Directory.Exists(clean)) ZipFile.CreateFromDirectory(clean, target, CompressionLevel.Optimal, true);
                else using (var zip = ZipFile.Open(target, ZipArchiveMode.Create)) zip.CreateEntryFromFile(clean, System.IO.Path.GetFileName(clean), CompressionLevel.Optimal);
                Ui(delegate { AddToShelfTop(target); });
            }
            catch (Exception ex) { Store.Log("zip: " + ex.Message); Ui(delegate { if (t != null) { t.Foreground = UI.Red; } }); }
        });
    }

    // Saves a copy no bigger than 1600 px on its longest side ("photo-small.jpg") and puts it on the shelf.
    void ShrinkImage(string path, Border button)
    {
        var t = button.Child as TextBlock;
        if (t != null) t.Foreground = UI.Dim;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try
            {
                var frame = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                double scale = Math.Min(1.0, 1600.0 / Math.Max(frame.PixelWidth, frame.PixelHeight));
                BitmapSource src = scale < 1 ? (BitmapSource)new TransformedBitmap(frame, new ScaleTransform(scale, scale)) : frame;
                bool png = System.IO.Path.GetExtension(path).ToLowerInvariant() == ".png";
                BitmapEncoder enc = png ? (BitmapEncoder)new PngBitmapEncoder() : new JpegBitmapEncoder { QualityLevel = 85 };
                enc.Frames.Add(BitmapFrame.Create(src));
                string target = FreeName(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), System.IO.Path.GetFileNameWithoutExtension(path) + "-small" + (png ? ".png" : ".jpg")));
                using (var fs = File.Create(target)) enc.Save(fs);
                Ui(delegate { AddToShelfTop(target); });
            }
            catch (Exception ex) { Store.Log("shrink: " + ex.Message); Ui(delegate { if (t != null) { t.Foreground = UI.Red; } }); }
        });
    }

    void DragOut(ShelfItem item, UIElement source)
    {
        if (!Exists(item.Path)) return;
        draggingOut = true;
        var result = DragDropEffects.None;
        try
        {
            var data = new DataObject(DataFormats.FileDrop, new[] { item.Path });
            // Copy or link only, so dragging out never moves the original file away.
            result = DragDrop.DoDragDrop(source, data, DragDropEffects.Copy | DragDropEffects.Link);
        }
        catch (Exception ex) { Store.Log("drag out: " + ex.Message); }
        draggingOut = false;
        if (result != DragDropEffects.None && !item.Pinned)
        {
            shelf.Remove(item);
            SaveShelf();
            RenderShelf();
        }
        leaveTimer.Stop();
        leaveTimer.Start();
    }

    void SaveShelf()
    {
        Store.Save(Store.ShelfFile, shelf.Select(s => new SavedShelfItem { Path = s.Path, Pinned = s.Pinned }).ToList());
    }

    void LoadShelf()
    {
        var list = Store.Load<List<SavedShelfItem>>(Store.ShelfFile);
        if (list == null) return;
        foreach (var s in list) if (!string.IsNullOrEmpty(s.Path)) shelf.Add(new ShelfItem { Path = s.Path, Pinned = s.Pinned });
    }
}
