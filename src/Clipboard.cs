// The clipboard tab: the history of copied text and images, pins, and the picker hotkey.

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
    // ---------------------------------------------------------------- clipboard

    Grid BuildClipboard()
    {
        var page = new Grid();
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition { Height = UI.Star });
        var head = UI.Columns(UI.Auto, UI.Star, UI.Auto, UI.Auto);
        head.Margin = new Thickness(4, 0, 0, 8);
        head.Children.Add(UI.At(UI.Text("Schránka", 13, UI.Fg, FontWeights.SemiBold), 0));
        clipCount = UI.Text("", 12, UI.Dim, FontWeights.Normal);
        clipCount.Margin = new Thickness(8, 0, 0, 0);
        head.Children.Add(UI.At(clipCount, 1));
        head.Children.Add(UI.At(BuildClipSearch(), 2));
        var clear = UI.Text("Vymazať", 12, UI.Fg, FontWeights.SemiBold);
        clear.Margin = new Thickness(10, 0, 10, 0);
        head.Children.Add(UI.At(UI.Button(clear, 0, 26, 13, UI.Card, delegate { clips.RemoveAll(c => !c.Pinned); RenderClips(); }), 3));
        page.Children.Add(UI.Row(head, 0));
        clipList = new StackPanel();
        page.Children.Add(UI.Row(new ScrollViewer { Content = clipList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, PanningMode = PanningMode.VerticalOnly }, 1));
        return page;
    }

    uint ReadDword(uint format)
    {
        if (!Native.OpenClipboard(hwnd)) throw new IOException("clipboard busy");
        try
        {
            IntPtr h = Native.GetClipboardData(format);
            if (h == IntPtr.Zero) return 1;
            IntPtr p = Native.GlobalLock(h);
            if (p == IntPtr.Zero) return 1;
            uint v = (uint)Marshal.ReadInt32(p);
            Native.GlobalUnlock(h);
            return v;
        }
        finally { Native.CloseClipboard(); }
    }

    void ReadClipboard()
    {
        if (DateTime.Now < ignoreClipUntil) return;
        try
        {
            // Password managers mark their copies with these formats; Windows' own history skips them too.
            if (Native.IsClipboardFormatAvailable(fmtExclude) || Native.IsClipboardFormatAvailable(fmtViewerIgnore)) return;
            if (Native.IsClipboardFormatAvailable(fmtCanInclude) && ReadDword(fmtCanInclude) == 0) return;

            if (Clipboard.ContainsText())
            {
                string text = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(text)) AddTextClip(text.Length > 200000 ? text.Substring(0, 200000) : text);
            }
            else if (Clipboard.ContainsImage())
            {
                byte[] png = null;
                var raw = Clipboard.ContainsData("PNG") ? Clipboard.GetData("PNG") as MemoryStream : null;
                if (raw != null) png = raw.ToArray();
                else
                {
                    var img = Clipboard.GetImage();
                    if (img == null || (long)img.PixelWidth * img.PixelHeight > 40000000) return;
                    var opaque = new FormatConvertedBitmap(img, PixelFormats.Bgr32, null, 0);    // clipboard DIBs often carry a blank alpha channel
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(opaque));
                    using (var ms = new MemoryStream()) { enc.Save(ms); png = ms.ToArray(); }
                }
                AddImage(png);
            }
        }
        catch (Exception)
        {
            if (++clipAttempts <= 3) Later(150, ReadClipboard);
        }
    }

    void AddTextClip(string text)
    {
        var existing = clips.FirstOrDefault(c => !c.IsImage && c.Text == text);
        if (existing != null) clips.Remove(existing);
        var clip = existing ?? new Clip { Text = text };
        clips.Insert(0, clip);
        MarkIfSecret(clip);
        TrimClips();
    }

    void AddImage(byte[] png)
    {
        string hash;
        using (var md5 = MD5.Create()) hash = Convert.ToBase64String(md5.ComputeHash(png));
        var existing = clips.FirstOrDefault(c => c.IsImage && c.Hash == hash);
        if (existing != null) clips.Remove(existing);
        clips.Insert(0, existing ?? new Clip { IsImage = true, Png = png, Hash = hash, Thumb = Thumbnail(png) });
        TrimClips();
    }

    static ImageSource Thumbnail(byte[] png)
    {
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.DecodePixelHeight = 72;
            bi.StreamSource = new MemoryStream(png);
            bi.EndInit();
            bi.Freeze();
            return bi;
        }
        catch (Exception) { return null; }
    }

    void TrimClips()
    {
        while (clips.Count > 30)
        {
            int i = clips.FindLastIndex(c => !c.Pinned);
            if (i < 0) break;
            clips.RemoveAt(i);
        }
        if (mode == Mode.Expanded && tab == TabClipboard) RenderClips();
    }

    void RenderClips()
    {
        if (!built) return;
        clipList.Children.Clear();
        clipCount.Text = (clips.Count == 0 ? "" : clips.Count + (clips.Count == 1 ? " položka" : clips.Count < 5 ? " položky" : " položiek") + "   ") + (pickerKeys.Length > 0 ? pickerKeys + PickerHint : "");
        if (clips.Count == 0)
        {
            var empty = UI.Text("Skopíruj text alebo obrázok a objaví sa tu.", 13, UI.Dim, FontWeights.Normal);
            empty.Margin = new Thickness(4, 30, 0, 0);
            empty.HorizontalAlignment = HorizontalAlignment.Center;
            clipList.Children.Add(empty);
            return;
        }
        var shown = FilteredClips().ToList();
        if (shown.Count == 0)
        {
            var none = UI.Text("Nič sa nenašlo pre „" + ClipQuery + "“.", 13, UI.Dim, FontWeights.Normal);
            none.Margin = new Thickness(4, 30, 0, 0);
            none.HorizontalAlignment = HorizontalAlignment.Center;
            clipList.Children.Add(none);
        }
        foreach (var c in shown)
        {
            var clip = c;
            var row = UI.Columns(UI.Star, UI.Auto, UI.Auto);
            UIElement body;
            if (clip.IsImage) body = new Image { Source = clip.Thumb, Height = 56, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
            else
            {
                string preview = clip.Secret ? SecretPreview(clip) : clip.Text.Trim();
                if (preview.Length > 400) preview = preview.Substring(0, 400);
                body = new TextBlock { Text = preview, FontSize = 13, Foreground = UI.Fg, FontFamily = UI.TextFont, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 38, VerticalAlignment = VerticalAlignment.Center };
            }
            row.Children.Add(UI.At(body, 0));
            row.Children.Add(UI.At(UI.Button(UI.Icon(clip.Pinned ? "" : "", 13, clip.Pinned ? UI.Orange : UI.Dim), 30, 30, 15, null, delegate { TogglePin(clip); }), 1));
            row.Children.Add(UI.At(UI.Button(UI.Icon("", 12, UI.Dim), 30, 30, 15, null, delegate { RemoveClip(clip); }), 2));
            var card = UI.Button(row, 0, 0, 14, UI.Card, delegate { CopyBack(clip); });
            card.Padding = new Thickness(12, 7, 6, 7);
            card.Margin = new Thickness(0, 0, 0, 6);
            card.BorderThickness = new Thickness(1);
            card.BorderBrush = UI.Rim;
            clipList.Children.Add(card);
        }
    }

    void CopyBack(Clip clip)
    {
        try
        {
            ignoreClipUntil = DateTime.Now.AddMilliseconds(600);
            if (clip.IsImage)
            {
                var bi = new BitmapImage();
                bi.BeginInit();
                bi.CacheOption = BitmapCacheOption.OnLoad;
                bi.StreamSource = new MemoryStream(clip.Png);
                bi.EndInit();
                bi.Freeze();
                Clipboard.SetImage(bi);
            }
            else Clipboard.SetText(clip.Text);
            clips.Remove(clip);
            clips.Insert(0, clip);
            RenderClips();
#if FRIENDS
            if (pickerMode)
            {
                var copied = MakePopup("\uE8FB", UI.Green, "Skopírované", false);
                copied.Value.Text = "Stlač Ctrl+V";
                copied.Value.Foreground = UI.Dim;
                Collapse();
                ShowPopup(copied.Root, 300, PopH, 1800, false);
                return;
            }
#else
            if (pickerMode)
            {
                // Opened with the picker hotkey: put it straight into the window you were typing in.
                IntPtr target = pasteTarget;
                Collapse();
                Later(90, delegate
                {
                    if (target != IntPtr.Zero) Native.SetForegroundWindow(target);
                    Later(60, Native.SendPaste);
                });
                return;
            }
#endif
            var p = MakePopup("", UI.Green, "Skopírované", false);
            Collapse();
            ShowPopup(p.Root, 200, PopH, 1200, false);
        }
        catch (Exception ex) { Store.Log("copy back: " + ex.Message); }
    }

    void TogglePin(Clip clip)
    {
        clip.Pinned = !clip.Pinned;
        if (clip.Pinned) clip.Expires = DateTime.MinValue; else MarkIfSecret(clip);
        if (clip.IsImage && clip.Pinned && clip.File == null)
        {
            try
            {
                Directory.CreateDirectory(Store.ImageDir);
                clip.File = Guid.NewGuid().ToString("N") + ".png";
                File.WriteAllBytes(System.IO.Path.Combine(Store.ImageDir, clip.File), clip.Png);
            }
            catch (Exception) { clip.File = null; }
        }
        if (!clip.Pinned) DeleteClipFile(clip);
        SaveClips();
        RenderClips();
    }

    void RemoveClip(Clip clip)
    {
        clips.Remove(clip);
        if (clip.Pinned) { DeleteClipFile(clip); SaveClips(); }
        RenderClips();
    }

    void DeleteClipFile(Clip clip)
    {
        if (clip.File == null) return;
        try { File.Delete(System.IO.Path.Combine(Store.ImageDir, clip.File)); } catch (Exception ex) { Store.Log("clip file delete: " + ex.Message); }
        clip.File = null;
    }

    void SaveClips()
    {
        var list = clips.Where(c => c.Pinned).Select(c => new SavedClip { Kind = c.IsImage ? "image" : "text", Text = c.IsImage ? null : c.Text, File = c.File }).ToList();
        Store.Save(Store.ClipsFile, list);
    }

    void LoadClips()
    {
        var list = Store.Load<List<SavedClip>>(Store.ClipsFile);
        if (list == null) return;
        foreach (var s in list)
        {
            if (s.Kind == "image")
            {
                try
                {
                    var png = File.ReadAllBytes(System.IO.Path.Combine(Store.ImageDir, s.File));
                    string hash;
                    using (var md5 = MD5.Create()) hash = Convert.ToBase64String(md5.ComputeHash(png));
                    clips.Add(new Clip { IsImage = true, Png = png, Hash = hash, Thumb = Thumbnail(png), Pinned = true, File = s.File });
                }
                catch (Exception ex) { Store.Log("pinned image: " + ex.Message); }
            }
            else if (!string.IsNullOrEmpty(s.Text)) clips.Add(new Clip { Text = s.Text, Pinned = true });
        }
    }
}
