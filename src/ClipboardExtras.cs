// Ostrov's additions to the clipboard and shelf tabs:
//   - a search box over the clipboard history (the island takes the keyboard only while you type in it)
//   - copies that look like a password or an API key are hidden and forgotten after a minute
//   - shelf actions: copy the file itself (paste it in Explorer or a chat), open with..., Windows share

using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

partial class Island
{
    // ---------------------------------------------------------------- secrets in the clipboard

    const int SecretSeconds = 60;
    DispatcherTimer secretTimer;

    static readonly Regex KnownKey = new Regex(
        @"^(sk-[\w\-]{20,}|gh[pousr]_[A-Za-z0-9]{30,}|github_pat_\w{30,}|glpat-[\w\-]{20,}|xox[abprs]-[\w\-]{10,}|AKIA[0-9A-Z]{16}|AIza[\w\-]{30,}"
        + @"|eyJ[\w\-]{8,}\.[\w\-]{8,}\.[\w\-]{8,}|[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}:[\w\-]{8,})$");

    // A guess, on purpose cautious: known key formats, private keys, and short strings that look like a strong password
    // or a long random token. URLs, paths, e-mail addresses, words and code identifiers don't count.
    public static bool LooksSecret(string text)
    {
        string t = text.Trim();
        if (t.Contains("-----BEGIN") && t.Contains("PRIVATE KEY")) return true;
        if (t.Length < 8 || t.Length > 200 || t.Any(char.IsWhiteSpace)) return false;
        if (KnownKey.IsMatch(t)) return true;
        if (t.Contains("://") || t.Contains("\\") || t.Contains("/") || t.Contains("@") || t.StartsWith("#")) return false;
        int lower = t.Count(char.IsLower), upper = t.Count(char.IsUpper), digits = t.Count(char.IsDigit);
        int strong = t.Count(c => !char.IsLetterOrDigit(c) && c != '_' && c != '-' && c != '.');
        if (t.Length <= 64 && lower > 0 && upper > 0 && digits > 0 && strong > 0) return true;          // Tr0ub4dor&3
        if (t.Length >= 20 && strong == 0 && lower >= 3 && upper >= 3 && digits >= 3)                  // a8F3kL9mQ2xZ7pR4tY6w
        {
            // ...but not CamelCase names with a number in them: random tokens switch case often and scatter their digits.
            int switches = 0, digitRuns = 0;
            for (int i = 0; i < t.Length; i++)
            {
                if (char.IsDigit(t[i]) && (i == 0 || !char.IsDigit(t[i - 1]))) digitRuns++;
                if (i > 0 && char.IsLetter(t[i]) && char.IsLetter(t[i - 1]) && char.IsUpper(t[i]) != char.IsUpper(t[i - 1])) switches++;
            }
            return switches >= t.Length / 5 && digitRuns >= 3;
        }
        return false;
    }

    // Called for every new text copy: secrets get a deadline instead of a place in the history for good.
    void MarkIfSecret(Clip clip)
    {
        if (!Opt.ClipForgetSecrets || clip.Pinned || clip.IsImage || !LooksSecret(clip.Text)) return;
        clip.Secret = true;
        clip.Expires = DateTime.Now.AddSeconds(SecretSeconds);
        if (secretTimer == null) secretTimer = MakeTimer(1000, delegate { ForgetSecrets(); });
        secretTimer.Start();
    }

    void ForgetSecrets()
    {
        var now = DateTime.Now;
        int removed = clips.RemoveAll(c => !c.Pinned && c.Expires != DateTime.MinValue && c.Expires <= now);
        bool any = clips.Any(c => !c.Pinned && c.Expires != DateTime.MinValue);
        if (!any) secretTimer.Stop();
        if (mode == Mode.Expanded && tab == TabClipboard && (removed > 0 || any)) RenderClips();
    }

    // "sk-a•••••••• · zmizne o 42 s"
    static string SecretPreview(Clip c)
    {
        string t = c.Text.Trim();
        string head = t.Length > 12 ? t.Substring(0, 4) : t.Substring(0, Math.Min(2, t.Length));
        string tail = c.Pinned || c.Expires == DateTime.MinValue ? "skryté" : "zmizne o " + Math.Max(0, (int)Math.Ceiling((c.Expires - DateTime.Now).TotalSeconds)) + " s";
        return head + new string('•', 10) + "   · " + tail;
    }

    // ---------------------------------------------------------------- clipboard search

    TextBox clipSearch;
    TextBlock clipSearchHint;
    bool typing;
    IntPtr typingReturnTo;

    string ClipQuery { get { return clipSearch == null ? "" : clipSearch.Text.Trim(); } }

    UIElement BuildClipSearch()
    {
        clipSearch = new TextBox
        {
            Width = 130, FontSize = 12.5, FontFamily = UI.TextFont, Foreground = UI.Fg, CaretBrush = UI.Fg, Background = Brushes.Transparent,
            BorderThickness = new Thickness(0), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(0),
        };
        clipSearchHint = UI.Text("Hľadať…", 12.5, UI.Dim, FontWeights.Normal);
        clipSearchHint.IsHitTestVisible = false;
        var g = UI.Columns(UI.Auto, UI.Star);
        g.Children.Add(UI.At(UI.Icon("", 11.5, UI.Dim), 0));
        var field = new Grid { Margin = new Thickness(7, 0, 0, 0) };
        field.Children.Add(clipSearchHint);
        field.Children.Add(clipSearch);
        g.Children.Add(UI.At(field, 1));
        var box = new Border { Child = g, Height = 26, CornerRadius = new CornerRadius(13), Background = UI.Card, BorderBrush = UI.Rim, BorderThickness = new Thickness(1), Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(8, 0, 6, 0), Cursor = Cursors.IBeam };
        box.PreviewMouseLeftButtonDown += delegate { StartTyping(); };
        clipSearch.TextChanged += delegate
        {
            clipSearchHint.Visibility = clipSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            pinnedAt = DateTime.Now;    // keep the island open while you type
            RenderClips();
        };
        clipSearch.PreviewKeyDown += (s, e) =>
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (clipSearch.Text.Length > 0) clipSearch.Text = ""; else Collapse();
            }
            else if (e.Key == Key.Enter)
            {
                e.Handled = true;
                var first = FilteredClips().FirstOrDefault();
                if (first != null) CopyBack(first);
            }
        };
        return box;
    }

    IEnumerable<Clip> FilteredClips()
    {
        var ordered = clips.Where(x => x.Pinned).Concat(clips.Where(x => !x.Pinned));
        string q = ClipQuery;
        if (q.Length == 0) return ordered;
        return ordered.Where(c => !c.IsImage && !c.Secret && c.Text.IndexOf(q, StringComparison.CurrentCultureIgnoreCase) >= 0);
    }

    // The island never takes the keyboard (WS_EX_NOACTIVATE), except while you type in the search box.
    void StartTyping()
    {
        if (!typing)
        {
            typing = true;
            IntPtr fg = Native.GetForegroundWindow();
            typingReturnTo = fg == hwnd ? typingReturnTo : fg;
            Native.SetWindowLong(hwnd, -20, Native.GetWindowLong(hwnd, -20) & ~0x08000000);
        }
        pinnedOpen = true;
        pinnedAt = DateTime.Now;
        Activate();
        Native.SetForegroundWindow(hwnd);
        clipSearch.Focus();
        Keyboard.Focus(clipSearch);
    }

    // On collapse: the keyboard goes back to the window you were in, and the island stops taking it.
    void StopTyping(bool clear)
    {
        if (clear && clipSearch != null && clipSearch.Text.Length > 0) clipSearch.Text = "";
        if (!typing) return;
        typing = false;
        Native.SetWindowLong(hwnd, -20, Native.GetWindowLong(hwnd, -20) | 0x08000000);
        Keyboard.ClearFocus();
        if (Native.GetForegroundWindow() == hwnd && typingReturnTo != IntPtr.Zero) Native.SetForegroundWindow(typingReturnTo);
        typingReturnTo = IntPtr.Zero;
    }

    // ---------------------------------------------------------------- shelf: more actions

    // Puts the file itself on the clipboard: Ctrl+V in Explorer, Outlook or a chat pastes it.
    void CopyFileItself(string path, Border button)
    {
        try
        {
            ignoreClipUntil = DateTime.Now.AddMilliseconds(600);
            var list = new StringCollection { path };
            Clipboard.SetFileDropList(list);
            Done(button);
        }
        catch (Exception ex) { Store.Log("copy file: " + ex.Message); }
    }

    // Windows' own "Open with" window.
    static void OpenWith(string path)
    {
        try { Process.Start(new ProcessStartInfo("rundll32.exe", "shell32.dll,OpenAs_RunDLL " + path) { UseShellExecute = false }); }
        catch (Exception ex) { Store.Log("open with: " + ex.Message); }
    }

    [ComImport, Guid("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDataTransferManagerInterop
    {
        IntPtr GetForWindow(IntPtr appWindow, [In] ref Guid riid);
        void ShowShareUIForWindow(IntPtr appWindow);
    }

    Windows.ApplicationModel.DataTransfer.DataTransferManager shareManager;
    string sharePath;

    // The Windows share window (Nearby Share, Outlook, Teams, WhatsApp...) for a file or folder on the shelf.
    void ShareItem(string path)
    {
        try
        {
            var interop = (IDataTransferManagerInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(Windows.ApplicationModel.DataTransfer.DataTransferManager));
            if (shareManager == null)
            {
                var iid = new Guid("a5caee9b-8708-49d1-8d36-67d25a8da00c");    // IDataTransferManager
                IntPtr p = interop.GetForWindow(hwnd, ref iid);
                shareManager = (Windows.ApplicationModel.DataTransfer.DataTransferManager)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);
                shareManager.DataRequested += OnShareRequested;
            }
            sharePath = path;
            Collapse();
            interop.ShowShareUIForWindow(hwnd);
        }
        catch (Exception ex) { Store.Log("share: " + ex.Message); }
    }

    async void OnShareRequested(Windows.ApplicationModel.DataTransfer.DataTransferManager sender, Windows.ApplicationModel.DataTransfer.DataRequestedEventArgs args)
    {
        var request = args.Request;
        var deferral = request.GetDeferral();
        try
        {
            string path = sharePath;
            request.Data.Properties.Title = Path.GetFileName(path.TrimEnd('\\'));
            Windows.Storage.IStorageItem item;
            if (Directory.Exists(path)) item = await Windows.Storage.StorageFolder.GetFolderFromPathAsync(path);
            else item = await Windows.Storage.StorageFile.GetFileFromPathAsync(path);
            request.Data.SetStorageItems(new[] { item });
        }
        catch (Exception ex) { Store.Log("share data: " + ex.Message); request.FailWithDisplayText("Súbor sa nedá zdieľať."); }
        finally { deferral.Complete(); }
    }
}
