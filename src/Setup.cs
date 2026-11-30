// Ostrov's setup window and shortcuts (compiled with /define:FRIENDS, which Build.cmd sets).
// Everything Ostrov does is the person's choice: a setup window on first run explains each part
// and lets them switch it on or off, and the same window opens again from the tray icon.
// The exe runs from wherever it is kept; it never copies itself anywhere.

#if FRIENDS
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Windows.Forms;

namespace Ostrov
{
    // Windows' standard shortcut (.lnk) maker.
    static class Shortcut
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")] class ShellLink { }

        [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, IntPtr data, int flags);
            void GetIDList(out IntPtr list);
            void SetIDList(IntPtr list);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int size);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int size);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int size);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
            void GetHotkey(out short key);
            void SetHotkey(short key);
            void GetShowCmd(out int show);
            void SetShowCmd(int show);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int size, out int icon);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int icon);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
            void Resolve(IntPtr hwnd, int flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
        }

        public static string StartupLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "Ostrov.lnk"); } }
        public static string DesktopLink { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Ostrov.lnk"); } }

        public static void Make(string link, string target)
        {
            try
            {
                var shell = (IShellLinkW)new ShellLink();
                shell.SetPath(target);
                shell.SetWorkingDirectory(Path.GetDirectoryName(target));
                shell.SetIconLocation(target, 0);
                shell.SetDescription("Ostrov");
                ((IPersistFile)shell).Save(link, true);
                Marshal.FinalReleaseComObject(shell);
            }
            catch (Exception ex) { Store.Log("shortcut: " + ex.Message); }
        }

        public static void Remove(string link)
        {
            try { if (File.Exists(link)) File.Delete(link); } catch (Exception ex) { Store.Log("shortcut remove: " + ex.Message); }
        }
    }

    // The setup window: what Ostrov does, and a switch for each part, on five tabs.
    class SetupForm : Form
    {
        readonly CheckBox startup, desktop, clipboard, notes, glass, caps;
        readonly TextBox openKey, hideKey, games, presets;
        readonly RadioButton monPrimary, monMouse, monPick;
        readonly ComboBox monList;
        readonly CheckBox gameMode, autoCycle, claudeCode, claudeLimits, secrets, approve, updates;
        readonly NumericUpDown focus, pause, longPause, longEvery, approveSeconds;
        readonly TextBox updateRepo, googleId, googleSecret;
        readonly CheckBox remind;
        readonly NumericUpDown remindMinutes;
        volatile bool closed;
        readonly string[] screenIds;

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetKeyState(int vk);

        public SetupForm(Options o, bool firstRun)
        {
            Text = firstRun ? "Vitaj v Ostrove" : "Nastavenia Ostrova";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Font;
            Font = new Font("Segoe UI", 9.75f);
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            ShowInTaskbar = true;
            try
            {
                using (var s = typeof(SetupForm).Assembly.GetManifestResourceStream("Ostrov.ico")) Icon = new Icon(s);
            }
            catch (Exception qe) { Store.Quiet("Setup:103", qe); }

            var outer = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Padding = new Padding(14, 12, 14, 10) };
            Controls.Add(outer);
            outer.Controls.Add(new Label { Text = firstRun ? "Vitaj v Ostrove" : "Nastavenia Ostrova", Font = new Font("Segoe UI Semibold", 14f), AutoSize = true, Margin = new Padding(0, 0, 0, 6) });
            var tabs = new TabControl { Width = 540, Height = 530 };
            outer.Controls.Add(tabs);

            // ---- General
            var flow = Page(tabs, "Všeobecné");
            flow.Controls.Add(Note("Dynamic Island hore na obrazovke s užitočnými upozorneniami. "
                + "Všetko ostáva v tomto počítači: Ostrov sa sám nepripája na internet (jedine voliteľná kontrola nových verzií nižšie)."));
            flow.Controls.Add(Heading("Spúšťanie"));
            startup = Box("Spustiť Ostrov po prihlásení", "Pridá odkaz do priečinka Po spustení.", App.StartsWithWindows || firstRun, flow);
            desktop = Box("Dať odkaz na plochu", null, File.Exists(Shortcut.DesktopLink) || firstRun, flow);
            string folder = Path.GetDirectoryName(App.ExePath).ToLowerInvariant();
            if (folder.Contains(@"\downloads") || folder.Contains(@"\temp"))
                flow.Controls.Add(Note("Tip: odkazy ukazujú tam, kde je Ostrov.exe teraz (" + Path.GetDirectoryName(App.ExePath)
                    + "). Presuň ho do priečinka, ktorý si necháš, napríklad Dokumenty, a spusti ho najprv odtiaľ."));
            flow.Controls.Add(Heading("Funkcie (kedykoľvek ich zmeníš cez ikonu na paneli úloh)"));
            clipboard = Box("História schránky", "Pamätá si text a obrázky, ktoré skopíruješ, len v tomto počítači. Kópie zo správcov hesiel vynecháva.", o.ClipboardHistory, flow);
            notes = Box("Upozornenia v ostrovčeku", "Ukazuje upozornenia z Windows v ostrovčeku.", o.Notifications, flow);
            glass = Box("Matné sklo", "Rozmaže kúsok obrazovky za ostrovčekom, aby vyzeral ako sklo. Nič sa neukladá.", o.FrostedGlass, flow);
            caps = Box("Upozornenie na Caps Lock", "Ukáže, keď sa Caps Lock zapne alebo vypne.", o.CapsLock, flow);
            secrets = Box("Heslá a kľúče v schránke zabudnúť po minúte", "Kópia, ktorá vyzerá ako heslo alebo API kľúč (sk-…, ghp_…, súkromný kľúč), sa v histórii ukáže skrytá "
                + "a po " + 60 + " s zmizne. Ak ju pripneš, ostane.", o.ClipForgetSecrets, flow);
            flow.Controls.Add(Heading("Nové verzie"));
            updates = Box("Raz denne pozrieť na GitHube, či vyšla nová verzia", "Vypnuté: Ostrov sa nepripája nikam. Zapnuté: raz denne sa opýta GitHubu na najnovšiu verziu "
                + "tohto projektu a nič iné neposiela. Keď nájde novšiu, ukáže to v ostrovčeku a v ponuke ikony na paneli úloh.", o.UpdateCheck, flow);
            var repoRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(18, 0, 0, 0) };
            repoRow.Controls.Add(new Label { Text = "Projekt (vlastník/názov):", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            updateRepo = new TextBox { Width = 220, Text = o.UpdateRepo };
            repoRow.Controls.Add(updateRepo);
            flow.Controls.Add(repoRow);

            // ---- Shortcuts and screen
            flow = Page(tabs, "Skratky a monitor");
            flow.Controls.Add(Heading("Klávesové skratky"));
            flow.Controls.Add(Note("Klikni do políčka a stlač novú skratku (aspoň jeden z Ctrl, Alt, Shift alebo Win)."));
            openKey = KeyBox("Otvoriť ostrovček", o.OpenKey, flow);
            hideKey = KeyBox("Skryť alebo vrátiť ostrovček", o.HideKey, flow);
            flow.Controls.Add(Heading("Na ktorom monitore"));
            monPrimary = Radio("Na hlavnom monitore", o.Monitor == "primary", flow);
            monMouse = Radio("Ide za myšou (presunie sa na monitor, kde je kurzor)", o.Monitor == "mouse", flow);
            monPick = Radio("Na tomto monitore:", o.Monitor != "primary" && o.Monitor != "mouse", flow);
            monList = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 320, Margin = new Padding(20, 2, 0, 0) };
            var screens = Screen.AllScreens;
            screenIds = screens.Select(s => s.DeviceName).ToArray();
            foreach (var s in screens) monList.Items.Add(Tray.ScreenName(s));
            int at = Array.IndexOf(screenIds, o.Monitor);
            monList.SelectedIndex = at >= 0 ? at : Math.Max(0, Array.FindIndex(screens, s => s.Primary));
            monList.SelectedIndexChanged += delegate { monPick.Checked = true; };
            flow.Controls.Add(monList);
            flow.Controls.Add(Note("Monitor vieš rýchlo prepnúť aj cez ikonu na paneli úloh → Monitor."));

            // ---- Games
            flow = Page(tabs, "Hry");
            gameMode = Box("Skrývať ostrovček pri hrách", "Kým máš vpredu hru, ostrovček zmizne a nevyskočí nič (ani hlasitosť, ani časovač, ten len zazvoní). "
                + "Funguje aj pre hry v okne. Na celú obrazovku sa skrýva vždy.", o.GameMode, flow);
            flow.Controls.Add(Note("Hru pozná sám, ak je nainštalovaná cez Steam, Epic, Xbox, Riot, EA, Ubisoft, GOG alebo Rockstar."));
            flow.Controls.Add(Heading("Ďalšie hry (jeden .exe na riadok)"));
            games = new TextBox { Multiline = true, ScrollBars = ScrollBars.Vertical, Width = 480, Height = 120, Text = string.Join(Environment.NewLine, o.Games()) };
            flow.Controls.Add(games);
            var pick = new Button { Text = "Pridať .exe…", AutoSize = true, Margin = new Padding(0, 6, 0, 0) };
            pick.Click += delegate
            {
                using (var d = new OpenFileDialog { Filter = "Programy (*.exe)|*.exe", Title = "Vyber hru" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        games.AppendText((games.Text.Length > 0 && !games.Text.EndsWith(Environment.NewLine) ? Environment.NewLine : "") + Path.GetFileName(d.FileName) + Environment.NewLine);
            };
            flow.Controls.Add(pick);

            // ---- Timer
            flow = Page(tabs, "Časovač");
            flow.Controls.Add(Heading("Pomodoro"));
            focus = Number("Focus (minúty)", o.FocusMinutes, 1, 180, flow);
            pause = Number("Krátka pauza (minúty)", o.BreakMinutes, 1, 60, flow);
            longPause = Number("Dlhá pauza (minúty)", o.LongBreakMinutes, 1, 90, flow);
            longEvery = Number("Dlhá pauza po koľkých blokoch", o.LongBreakEvery, 2, 12, flow);
            autoCycle = Box("Striedať focus a pauzu automaticky", "Po focuse sa sama spustí pauza a po pauze ďalší focus, kým nestlačíš Zrušiť. "
                + "Vypnuté: po focuse sa len zazvoní.", o.AutoCycle, flow);
            flow.Controls.Add(Heading("Rýchle tlačidlá časovača (minúty, najviac 4)"));
            presets = new TextBox { Width = 200, Text = o.TimerPresets };
            flow.Controls.Add(presets);

            // ---- Claude
            flow = Page(tabs, "Claude");
            claudeCode = Box("Sledovať Claude Code", "Ostrovček ukáže, či Claude pracuje, čaká na tvoje povolenie alebo je hotový. "
                + "Claude Code posiela udalosti cez hooky na adresu 127.0.0.1:" + Island.ClaudePort + ", ktorá je dostupná len v tomto počítači.", o.ClaudeCode, flow);
            flow.Controls.Add(Note(HooksText()));
            claudeLimits = Box("Ukazovať limity plánu Claude", "Ostrov spustí tvoj skript claude-limits.py (najviac raz za 5 minút, nie počas hry). "
                + "Prihlásenie a pripojenie k Anthropicu rieši ten skript, Ostrov sám nie.", o.ClaudeLimits, flow);
            flow.Controls.Add(Note(File.Exists(Island.LimitsScript) ? "Skript: " + Island.LimitsScript : "Skript sa nenašiel: " + Island.LimitsScript));
            flow.Controls.Add(Heading("Povolenia z ostrovčeka"));
            approve = Box("Povoliť alebo zamietnuť žiadosť Clauda priamo v ostrovčeku", "Keď Claude chce spustiť príkaz a ty nie si v jeho okne, ostrovček ukáže príkaz "
                + "a tlačidlá Povoliť, Zamietnuť a Terminál. Funguje len s hookom, ktorý nesie tajný kľúč nižšie, takže iný program tu nič neschváli. "
                + "Bez kliknutia sa po čase spýta terminál ako obvykle.", o.ClaudeApprove, flow);
            approveSeconds = Number("Koľko sekúnd čakať na klik", o.ClaudeApproveSeconds, 10, 110, flow);
            string token = o.ClaudeToken;
            flow.Controls.Add(Note(Island.ApprovalHookInstalled(token) ? "Hook s tajným kľúčom je v ~/.claude/settings.json."
                : "Hook s tajným kľúčom v ~/.claude/settings.json zatiaľ nie je. Skopíruj blok nižšie a nahraď ním \"hooks\" v tom súbore."));
            var copyHooks = new Button { Text = "Kopírovať hooky do schránky", AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            copyHooks.Click += delegate
            {
                try { Clipboard.SetText(Island.HooksJson(token)); copyHooks.Text = "Skopírované"; }
                catch (Exception ex) { Store.Log("copy hooks: " + ex.Message); }
            };
            flow.Controls.Add(copyHooks);

            // ---- Google
            flow = Page(tabs, "Google");
            flow.Controls.Add(Heading("Google Kalendár a Úlohy"));
            flow.Controls.Add(Note("Karta Dnes v ostrovčeku ukáže dnešné a zajtrajšie udalosti a nedokončené úlohy, a pred stretnutím vyskočí pripomienka. "
                + "Úlohu odškrtneš priamo v ostrovčeku. Ostrov sa vtedy pripája len na Google, tvojím vlastným prihlásením."));
            flow.Controls.Add(Heading("Raz na začiatok: vlastný prístup v Google Cloud (zadarmo)"));
            flow.Controls.Add(Note("1. V Google Cloud Console vytvor projekt (napr. „Ostrov“).\n"
                + "2. APIs & Services → Library: zapni Google Calendar API a Google Tasks API.\n"
                + "3. Google Auth Platform → Branding: vyplň App name, User support email a dole Developer contact information (logo a odkazy nechaj prázdne). "
                + "Audience: External a v Test users pridaj svoj Gmail. Aplikáciu nechaj v stave Testing (Publish app netreba). "
                + "Google ťa potom asi raz za 7 dní odhlási, vtedy sa tu len znova prihlásiš. Upozornenie „neoverená aplikácia“ pri prihlásení je v poriadku (Rozšírené → Pokračovať).\n"
                + "4. Clients → Create client → typ Desktop app. Skopíruj Client ID a Client secret sem."));
            var console = new LinkLabel { Text = "Otvoriť Google Cloud Console", AutoSize = true, Margin = new Padding(0, 0, 0, 6) };
            console.LinkClicked += delegate { try { System.Diagnostics.Process.Start("https://console.cloud.google.com/apis/credentials"); } catch (Exception ex) { Store.Log("open console: " + ex.Message); } };
            flow.Controls.Add(console);
            var creds = Google.Load();
            googleId = Field("Client ID", creds.ClientId, false, flow);
            googleSecret = Field("Client secret", creds.ClientSecret, true, flow);
            var status = new Label { AutoSize = true, MaximumSize = new Size(480, 0), Margin = new Padding(0, 8, 0, 4), Font = new Font("Segoe UI Semibold", 9.75f) };
            Action showStatus = delegate
            {
                var c = Google.Load();
                bool inNow = !string.IsNullOrEmpty(c.RefreshToken);
                status.Text = inNow ? "Prihlásený" + (string.IsNullOrEmpty(c.Email) ? "" : " ako " + c.Email) : "Neprihlásený";
                status.ForeColor = inNow ? Color.FromArgb(20, 130, 60) : Color.FromArgb(90, 90, 100);
            };
            showStatus();
            flow.Controls.Add(status);
            var gButtons = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            var signIn = new Button { Text = "Prihlásiť sa cez Google", AutoSize = true };
            var signOut = new Button { Text = "Odhlásiť", AutoSize = true, Margin = new Padding(8, 3, 3, 3) };
            gButtons.Controls.Add(signIn);
            gButtons.Controls.Add(signOut);
            flow.Controls.Add(gButtons);
            signIn.Click += delegate
            {
                signIn.Enabled = false;
                status.Text = "V prehliadači sa otvorila stránka Google. Prihlás sa a povoľ prístup…";
                status.ForeColor = Color.FromArgb(90, 90, 100);
                string id = googleId.Text, secret = googleSecret.Text;
                new System.Threading.Thread(delegate()
                {
                    string error = Google.SignIn(id, secret, () => closed);
                    if (closed) { if (error == null) App.GoogleChanged(); return; }
                    BeginInvoke(new Action(delegate
                    {
                        signIn.Enabled = true;
                        showStatus();
                        if (error != null) { status.Text = error; status.ForeColor = Color.FromArgb(190, 60, 30); }
                        else App.GoogleChanged();
                    }));
                }) { IsBackground = true, Name = "Ostrov Google sign-in" }.Start();
            };
            signOut.Click += delegate { Google.SignOut(); showStatus(); App.GoogleChanged(); };
            FormClosed += delegate { closed = true; };
            flow.Controls.Add(Heading("Pripomienky"));
            remind = Box("Pripomenúť udalosť v ostrovčeku", "Pop-up pred začiatkom a pri začiatku udalosti (nie pri celodenných).", o.CalendarReminders, flow);
            remindMinutes = Number("Koľko minút vopred", o.CalendarReminderMinutes, 1, 60, flow);

            var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0), Width = 540 };
            var ok = new Button { Text = firstRun ? "Spustiť Ostrov" : "Uložiť", DialogResult = DialogResult.OK, AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
            var cancel = new Button { Text = "Zrušiť", DialogResult = DialogResult.Cancel, AutoSize = true, Padding = new Padding(10, 2, 10, 2) };
            buttons.Controls.Add(ok);
            buttons.Controls.Add(cancel);
            outer.Controls.Add(buttons);
            AcceptButton = ok;
            CancelButton = cancel;
            FormClosing += (s, e) =>
            {
                if (DialogResult != DialogResult.OK) return;
                uint m, k;
                string problem = null;
                if (!Island.ParseKeys(openKey.Text, out m, out k)) problem = "Skratka na otvorenie nie je platná.";
                else if (!Island.ParseKeys(hideKey.Text, out m, out k)) problem = "Skratka na skrytie nie je platná.";
                else if (string.Equals(openKey.Text, hideKey.Text, StringComparison.OrdinalIgnoreCase)) problem = "Obe skratky sú rovnaké.";
                if (problem == null) return;
                MessageBox.Show(problem, "Ostrov", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                tabs.SelectedIndex = 1;
                e.Cancel = true;
            };
        }

        static string HooksText()
        {
            try
            {
                string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\settings.json");
                if (File.Exists(f) && File.ReadAllText(f).Contains("127.0.0.1:" + Island.ClaudePort)) return "Hooky v ~/.claude/settings.json sú pridané.";
            }
            catch (Exception qe) { Store.Quiet("Setup:301", qe); }
            return "Hooky v ~/.claude/settings.json zatiaľ chýbajú. Postup je v README (časť Claude).";
        }

        static FlowLayoutPanel Page(TabControl tabs, string title)
        {
            var page = new TabPage(title) { Padding = new Padding(10), UseVisualStyleBackColor = true };
            var flow = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false, AutoScroll = true };
            page.Controls.Add(flow);
            tabs.TabPages.Add(page);
            return flow;
        }

        static TextBox Field(string text, string value, bool secret, FlowLayoutPanel flow)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
            row.Controls.Add(new Label { Text = text, Width = 110, Margin = new Padding(0, 6, 0, 0) });
            var box = new TextBox { Text = value ?? "", Width = 360, UseSystemPasswordChar = secret };
            row.Controls.Add(box);
            flow.Controls.Add(row);
            return box;
        }

        static Label Heading(string text)
        {
            return new Label { Text = text, Font = new Font("Segoe UI Semibold", 10.5f), AutoSize = true, Margin = new Padding(0, 10, 0, 2) };
        }

        static Label Note(string text)
        {
            return new Label { Text = text, AutoSize = true, MaximumSize = new Size(480, 0), ForeColor = Color.FromArgb(90, 90, 100), Margin = new Padding(0, 0, 0, 4) };
        }

        static CheckBox Box(string text, string detail, bool on, FlowLayoutPanel flow)
        {
            var box = new CheckBox { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 4, 0, 0) };
            flow.Controls.Add(box);
            if (detail != null)
            {
                var note = Note(detail);
                note.MaximumSize = new Size(462, 0);
                note.Margin = new Padding(18, 0, 0, 2);
                flow.Controls.Add(note);
            }
            return box;
        }

        static RadioButton Radio(string text, bool on, FlowLayoutPanel flow)
        {
            var r = new RadioButton { Text = text, Checked = on, AutoSize = true, Margin = new Padding(0, 3, 0, 0) };
            flow.Controls.Add(r);
            return r;
        }

        static NumericUpDown Number(string text, int value, int min, int max, FlowLayoutPanel flow)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
            row.Controls.Add(new Label { Text = text, Width = 230, Margin = new Padding(0, 6, 0, 0) });
            var n = new NumericUpDown { Minimum = min, Maximum = max, Value = Math.Max(min, Math.Min(max, value)), Width = 70 };
            row.Controls.Add(n);
            flow.Controls.Add(row);
            return n;
        }

        // A box that records the next key combination pressed in it, e.g. "Ctrl+Alt+H".
        static TextBox KeyBox(string text, string value, FlowLayoutPanel flow)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 3, 0, 0) };
            row.Controls.Add(new Label { Text = text, Width = 230, Margin = new Padding(0, 6, 0, 0) });
            var box = new TextBox { Text = value, Width = 200, ReadOnly = true, BackColor = SystemColors.Window, ShortcutsEnabled = false };
            box.KeyDown += (s, e) =>
            {
                e.SuppressKeyPress = true;
                e.Handled = true;
                var k = e.KeyCode;
                if (k == Keys.ControlKey || k == Keys.Menu || k == Keys.ShiftKey || k == Keys.LWin || k == Keys.RWin || k == Keys.Tab) return;
                var parts = new System.Collections.Generic.List<string>();
                if (e.Control) parts.Add("Ctrl");
                if (e.Alt) parts.Add("Alt");
                if (e.Shift) parts.Add("Shift");
                if ((GetKeyState(0x5B) & 0x8000) != 0 || (GetKeyState(0x5C) & 0x8000) != 0) parts.Add("Win");
                if (parts.Count == 0) return;
                string name = k >= Keys.D0 && k <= Keys.D9 ? ((char)('0' + (k - Keys.D0))).ToString() : k.ToString();
                parts.Add(name);
                box.Text = string.Join("+", parts);
            };
            box.PreviewKeyDown += (s, e) => { e.IsInputKey = true; };    // so Alt and arrow keys reach KeyDown
            row.Controls.Add(box);
            flow.Controls.Add(row);
            return box;
        }

        // Applies the choices. Returns false if the window was cancelled.
        public static bool Run(Options o, bool firstRun)
        {
            if (!firstRun) App.SuspendHotkeys();    // so pressing a shortcut in the boxes doesn't trigger it
            using (var f = new SetupForm(o, firstRun))
            {
                if (f.ShowDialog() != DialogResult.OK) { if (!firstRun) App.ApplyHotkeys(); return false; }
                o.ClipboardHistory = f.clipboard.Checked;
                o.Notifications = f.notes.Checked;
                o.FrostedGlass = f.glass.Checked;
                o.CapsLock = f.caps.Checked;
                o.OpenKey = f.openKey.Text;
                o.HideKey = f.hideKey.Text;
                o.Monitor = f.monMouse.Checked ? "mouse" : f.monPick.Checked && f.monList.SelectedIndex >= 0 ? f.screenIds[f.monList.SelectedIndex] : "primary";
                o.GameMode = f.gameMode.Checked;
                o.GameExes = string.Join(";", f.games.Lines.Select(l => l.Trim()).Where(l => l.Length > 0));
                o.FocusMinutes = (int)f.focus.Value;
                o.BreakMinutes = (int)f.pause.Value;
                o.LongBreakMinutes = (int)f.longPause.Value;
                o.LongBreakEvery = (int)f.longEvery.Value;
                o.AutoCycle = f.autoCycle.Checked;
                o.TimerPresets = string.Join(", ", new Options { TimerPresets = f.presets.Text }.Presets());
                o.ClaudeCode = f.claudeCode.Checked;
                o.ClaudeLimits = f.claudeLimits.Checked;
                o.ClipForgetSecrets = f.secrets.Checked;
                o.ClaudeApprove = f.approve.Checked;
                o.ClaudeApproveSeconds = (int)f.approveSeconds.Value;
                if (o.UpdateCheck != f.updates.Checked || o.UpdateRepo != f.updateRepo.Text.Trim()) { o.UpdateCheckedDay = ""; o.UpdateSeen = ""; }
                o.UpdateCheck = f.updates.Checked;
                o.UpdateRepo = f.updateRepo.Text.Trim();
                o.CalendarReminders = f.remind.Checked;
                o.CalendarReminderMinutes = (int)f.remindMinutes.Value;
                // A different client ID or secret: keep it, and sign out if the client changed (its token won't work any more).
                var gc = Google.Load();
                string newId = f.googleId.Text.Trim(), newSecret = f.googleSecret.Text.Trim();
                if (newId != (gc.ClientId ?? "") || newSecret != (gc.ClientSecret ?? ""))
                {
                    bool changedClient = newId != (gc.ClientId ?? "");
                    if (changedClient && !string.IsNullOrEmpty(gc.RefreshToken)) { Google.SignOut(); gc = Google.Load(); }
                    gc.ClientId = newId;
                    gc.ClientSecret = newSecret;
                    Google.Save(gc);
                    App.GoogleChanged();
                }
                o.SetupDone = true;
                o.Save();
                App.SetStartup(f.startup.Checked);
                if (f.desktop.Checked) Shortcut.Make(Shortcut.DesktopLink, App.ExePath); else Shortcut.Remove(Shortcut.DesktopLink);
                return true;
            }
        }
    }
}
#endif
