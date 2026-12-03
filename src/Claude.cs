// The Claude tab and pop-ups:
//   - what each Claude Code session is doing, from its hooks (sent to 127.0.0.1 only)
//   - a click on a session brings its window (terminal, VS Code, the Claude app) to the front
//   - the project's name (the git folder it is in) and how long it has been working or waiting
//   - optionally: allow or deny a permission request from the island, if the hook carries Ostrov's secret
//   - the plan's usage limits (read by the person's own claude-limits.py script), with a warning at 80 and 95 %

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

// Which program is on the other end of a local connection, and which window belongs to it.
static class ProcessWindows
{
    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);
    [DllImport("kernel32.dll")] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    // The process whose TCP connection comes from 127.0.0.1:clientPort to our serverPort, or 0.
    public static int PidOfClient(int clientPort, int serverPort)
    {
        int size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, 2, 5, 0);    // AF_INET, TCP_TABLE_OWNER_PID_ALL
        for (int attempt = 0; attempt < 3 && size > 0; attempt++)
        {
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedTcpTable(buf, ref size, false, 2, 5, 0) != 0) continue;
                int rows = Marshal.ReadInt32(buf);
                for (int i = 0; i < rows; i++)
                {
                    IntPtr row = buf + 4 + i * 24;    // state, local addr, local port, remote addr, remote port, pid
                    int local = Port(Marshal.ReadInt32(row, 8)), remote = Port(Marshal.ReadInt32(row, 16));
                    if (local == clientPort && remote == serverPort) return Marshal.ReadInt32(row, 20);
                }
                return 0;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return 0;
    }

    static int Port(int raw) { return ((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF); }

    // The process and its parents, nearest first (at most 16, stops on a loop).
    public static List<int> Ancestors(int pid)
    {
        var parent = new Dictionary<int, int>();
        IntPtr snap = CreateToolhelp32Snapshot(2, 0);    // TH32CS_SNAPPROCESS
        if (snap == new IntPtr(-1)) return new List<int> { pid };
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32W)) };
            if (Process32FirstW(snap, ref e))
                do parent[(int)e.th32ProcessID] = (int)e.th32ParentProcessID; while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        var chain = new List<int>();
        int p = pid;
        while (p > 4 && chain.Count < 16 && !chain.Contains(p))
        {
            chain.Add(p);
            int up;
            if (!parent.TryGetValue(p, out up)) break;
            p = up;
        }
        return chain;
    }

    // The window a person would call "where Claude runs": the first process up the chain with a visible main window.
    public static IntPtr WindowFor(int pid, IntPtr except)
    {
        if (pid <= 0) return IntPtr.Zero;
        var chain = Ancestors(pid);
        var owner = new Dictionary<int, IntPtr>();
        EnumWindows((h, l) =>
        {
            if (h == except || !IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero || GetWindowTextLength(h) == 0) return true;    // GW_OWNER
            uint wp;
            GetWindowThreadProcessId(h, out wp);
            if (!owner.ContainsKey((int)wp)) owner[(int)wp] = h;
            return true;
        }, IntPtr.Zero);
        foreach (int p in chain)
        {
            IntPtr h;
            if (owner.TryGetValue(p, out h)) return h;
        }
        return IntPtr.Zero;
    }

    public static bool IsInFront(IntPtr w)
    {
        if (w == IntPtr.Zero) return false;
        IntPtr fg = GetForegroundWindow();
        return fg == w || GetAncestor(fg, 3) == w;    // GA_ROOTOWNER
    }

    public static bool Alive(IntPtr w) { return w != IntPtr.Zero && IsWindow(w); }

    // A click on the island counts as the person's input, so Windows lets Ostrov hand the focus on.
    public static void BringToFront(IntPtr w)
    {
        if (!Alive(w)) return;
        if (IsIconic(w)) ShowWindow(w, 9);    // SW_RESTORE
        if (SetForegroundWindow(w)) return;
        uint ignore, fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out ignore), me = GetCurrentThreadId();
        AttachThreadInput(me, fgThread, true);
        SetForegroundWindow(w);
        AttachThreadInput(me, fgThread, false);
    }
}

partial class Island
{
    public const int ClaudePort = 47821;
    enum ClaudeState { None, Working, Waiting, Done }

    class ClaudeSession
    {
        public string Id, Cwd = "", Name = "Claude Code";
        public ClaudeState State;
        public DateTime At, Since;    // the last event, and when the current state began
        public int Pid;
        public IntPtr Window;
    }

    // A permission request the island is holding while the person decides.
    class Approval
    {
        public string SessionId, Tool, Detail;
        public int Answer;    // 0 none yet, 1 allow, 2 deny, 3 ask in the terminal
        public readonly ManualResetEvent Decided = new ManualResetEvent(false);
        public void Decide(int a) { if (Answer == 0) Answer = a; Decided.Set(); }
    }

    readonly Dictionary<string, ClaudeSession> claudeSessions = new Dictionary<string, ClaudeSession>();
    readonly List<Approval> approvals = new List<Approval>();    // oldest first; only touched on the island's thread
    Approval approvalShown;
    UIElement approvalCard;
    TcpListener claudeServer;
    string claudeServerError;
    DispatcherTimer claudeTimer, claudeTabTimer;

    void StartClaude()
    {
        if (Opt.ClaudeCode && claudeServer == null)
        {
            try
            {
                var server = new TcpListener(IPAddress.Loopback, ClaudePort);    // this PC only
                server.Start();
                claudeServer = server;
                claudeServerError = null;
                new Thread(ClaudeLoop) { IsBackground = true, Name = "Ostrov Claude" }.Start(server);
            }
            catch (Exception ex) { claudeServerError = "Port " + ClaudePort + " je obsadený"; Store.Log("claude server: " + ex.Message); }
        }
        else if (!Opt.ClaudeCode && claudeServer != null)
        {
            try { claudeServer.Stop(); } catch (Exception ex) { Store.Log("claude server stop: " + ex.Message); }
            claudeServer = null;
            claudeSessions.Clear();
            foreach (var a in approvals.ToList()) a.Decide(3);
        }
        if (claudeTimer == null)
        {
            claudeTimer = MakeTimer(60000, delegate { ClaudeHousekeeping(); });
            claudeTimer.Start();
            // While the Claude tab is open, the "4 min" times move on by themselves.
            claudeTabTimer = MakeTimer(15000, delegate { if (mode == Mode.Expanded && tab == TabClaude) RenderClaude(); else claudeTabTimer.Stop(); });
        }
        FetchLimits();
    }

    void ClaudeLoop(object state)
    {
        var server = (TcpListener)state;
        while (true)
        {
            TcpClient client;
            try { client = server.AcceptTcpClient(); }
            catch (Exception) { return; }    // stopped
            ThreadPool.QueueUserWorkItem(delegate { HandleClaude(client); });
        }
    }

    static int IndexOf(byte[] data, int length, byte[] what)
    {
        for (int i = 0; i + what.Length <= length; i++)
        {
            int j = 0;
            while (j < what.Length && data[i + j] == what[j]) j++;
            if (j == what.Length) return i;
        }
        return -1;
    }

    // One hook call: POST /claude with the hook's JSON. Requires the X-Ostrov header, so a web page can't post here.
    // Most events get an empty 200 at once, which Claude Code reads as "fine, carry on".
    // A PermissionRequest that also carries the secret X-Ostrov-Token (and approvals switched on) waits
    // for the person's click on the island, at most ClaudeApproveSeconds, and then answers allow or deny.
    // No click, a click on "Terminál", or the session's window already in front: an empty 200, so the terminal asks as usual.
    void HandleClaude(TcpClient client)
    {
        using (client)
        {
            try
            {
                client.ReceiveTimeout = 3000;
                client.SendTimeout = 3000;
                var stream = client.GetStream();
                var buf = new byte[1 << 16];
                int have = 0, headEnd = -1;
                var sep = Encoding.ASCII.GetBytes("\r\n\r\n");
                while (headEnd < 0)
                {
                    if (have == buf.Length) return;    // headers too long
                    int n = stream.Read(buf, have, buf.Length - have);
                    if (n <= 0) return;
                    have += n;
                    headEnd = IndexOf(buf, have, sep);
                }
                string head = Encoding.ASCII.GetString(buf, 0, headEnd);
                bool ok = head.StartsWith("POST /claude ", StringComparison.Ordinal) && Regex.IsMatch(head, @"(?im)^x-ostrov:\s*1\s*$");
                var m = Regex.Match(head, @"(?im)^content-length:\s*(\d+)\s*$");
                int length = m.Success ? int.Parse(m.Groups[1].Value) : 0;
                if (!ok || length > 32 << 20) { Reply(stream, "403 Forbidden", null); return; }
                var tm = Regex.Match(head, @"(?im)^x-ostrov-token:\s*(\S+)\s*$");
                bool trusted = tm.Success && TokenMatches(tm.Groups[1].Value, Opt.ClaudeToken);
                var body = new MemoryStream();
                body.Write(buf, headEnd + 4, have - headEnd - 4);
                while (body.Length < length)
                {
                    int n = stream.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    body.Write(buf, 0, n);
                }
                var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 256 };
                Dictionary<string, object> d = null;
                try { d = ser.DeserializeObject(Encoding.UTF8.GetString(body.ToArray())) as Dictionary<string, object>; }
                catch (Exception) { Store.Log("claude hook: the body is not JSON"); }
                if (d == null) { Reply(stream, "200 OK", null); return; }    // never hold Claude Code up
                string ev = Field(d, "hook_event_name"), id = Field(d, "session_id"), cwd = Field(d, "cwd"), kind = Field(d, "notification_type");
                if (string.IsNullOrEmpty(id)) id = "?";

                // Who sent it: the Claude Code process, and the window it runs in.
                int pid = 0;
                IntPtr window = IntPtr.Zero;
                try
                {
                    pid = ProcessWindows.PidOfClient(((IPEndPoint)client.Client.RemoteEndPoint).Port, ClaudePort);
                    window = ProcessWindows.WindowFor(pid, hwnd);
                }
                catch (Exception ex) { Store.Log("claude window: " + ex.Message); }

                Approval approval = null;
                if (ev == "PermissionRequest" && trusted && Opt.ClaudeApprove && !ProcessWindows.IsInFront(window))
                {
                    string tool = Field(d, "tool_name");
                    approval = new Approval { SessionId = id, Tool = tool, Detail = ToolDetail(tool, d) };
                }
                else Reply(stream, "200 OK", null);

                var a = approval;
                Ui(delegate { OnClaudeEvent(ev, id, cwd, kind, pid, window, a); });
                if (approval == null) return;

                // Wait for the click, the time limit, or Claude Code giving up on the hook (it closes the connection).
                var until = DateTime.Now.AddSeconds(Opt.ClaudeApproveSeconds);
                while (!approval.Decided.WaitOne(250))
                {
                    if (DateTime.Now >= until) break;
                    if (client.Client.Poll(0, SelectMode.SelectRead) && client.Available == 0) { approval.Decide(3); break; }
                }
                approval.Decide(3);
                Ui(delegate { ApprovalFinished(approval); });
                string answer = approval.Answer == 1 ? "allow" : approval.Answer == 2 ? "deny" : null;
                if (answer == null) { Reply(stream, "200 OK", null); return; }
                var decision = new Dictionary<string, object> { { "behavior", answer } };
                if (answer == "deny") decision["message"] = "Zamietnuté z Ostrova.";
                var output = new Dictionary<string, object>
                {
                    { "hookSpecificOutput", new Dictionary<string, object> { { "hookEventName", "PermissionRequest" }, { "decision", decision } } },
                };
                Reply(stream, "200 OK", ser.Serialize(output));
            }
            catch (IOException) { }          // Claude Code hung up
            catch (SocketException) { }
            catch (Exception ex) { Store.Log("claude hook: " + ex.Message); }
        }
    }

    static bool TokenMatches(string a, string b)
    {
        if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || a.Length != b.Length) return false;
        int diff = 0;
        for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
        return diff == 0;
    }

    // "npm run build" for Bash, the file name for edits, the address for web tools.
    static string ToolDetail(string tool, Dictionary<string, object> d)
    {
        object raw;
        var input = d.TryGetValue("tool_input", out raw) ? raw as Dictionary<string, object> : null;
        string text = "";
        if (input != null)
        {
            foreach (var key in new[] { "command", "file_path", "notebook_path", "url", "pattern", "query", "description" })
            {
                text = Field(input, key);
                if (text.Length == 0) continue;
                if (key == "file_path" || key == "notebook_path") text = Path.GetFileName(text);
                break;
            }
        }
        text = Regex.Replace(text, @"\s+", " ").Trim();
        if (text.Length > 90) text = text.Substring(0, 89) + "…";
        return text;
    }

    static void Reply(Stream s, string status, string json)
    {
        byte[] body = json == null ? new byte[0] : Encoding.UTF8.GetBytes(json);
        var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\n" + (json != null ? "Content-Type: application/json\r\n" : "")
            + "Content-Length: " + body.Length + "\r\nConnection: close\r\n\r\n");
        s.Write(head, 0, head.Length);
        if (body.Length > 0) s.Write(body, 0, body.Length);
    }

    static string Field(Dictionary<string, object> d, string key)
    {
        object v;
        // Invariant: a decimal like 58.4 would otherwise become "58,4" in Slovak and fail to parse back.
        return d != null && d.TryGetValue(key, out v) && v != null ? Convert.ToString(v, CultureInfo.InvariantCulture) : "";
    }

    void OnClaudeEvent(string ev, string id, string cwd, string kind, int pid, IntPtr window, Approval approval)
    {
        if (!Opt.ClaudeCode) { if (approval != null) approval.Decide(3); return; }
        if (IsRenewSession(cwd)) { if (approval != null) approval.Decide(3); return; }    // Ostrov's own quiet login renewal
        if (ev == "SessionEnd")
        {
            claudeSessions.Remove(id);
            foreach (var a in approvals.Where(x => x.SessionId == id).ToList()) a.Decide(3);
            AfterClaudeChange();
            return;
        }
        ClaudeSession s;
        if (!claudeSessions.TryGetValue(id, out s)) { s = new ClaudeSession { Id = id, Since = DateTime.Now }; claudeSessions[id] = s; }
        if (!string.IsNullOrEmpty(cwd) && cwd != s.Cwd) { s.Cwd = cwd; s.Name = ProjectName(cwd); }
        if (pid > 0) s.Pid = pid;
        if (window != IntPtr.Zero) s.Window = window;
        var before = s.State;
        var beforeSince = s.Since;
        switch (ev)
        {
            case "UserPromptSubmit":
            case "PreToolUse":
            case "PostToolUse":
            case "SubagentStart":
                s.State = ClaudeState.Working; break;
            case "PermissionRequest":
            case "Elicitation":
                s.State = ClaudeState.Waiting; break;
            case "Notification":
                if (kind == "permission_prompt" || kind == "elicitation_dialog" || kind == "elicitation_url_dialog" || kind == "agent_needs_input") s.State = ClaudeState.Waiting;
                else if (kind == "idle_prompt" && s.State != ClaudeState.Waiting) s.State = ClaudeState.Done;
                break;
            case "Stop":
            case "StopFailure":
                s.State = ClaudeState.Done; break;
        }
        s.At = DateTime.Now;
        if (s.State != before) s.Since = s.At;

        // The session moved on (answered in the terminal, or stopped): a held request is no longer needed.
        if (ev != "PermissionRequest" && ev != "Notification")
            foreach (var a in approvals.Where(x => x.SessionId == id).ToList()) a.Decide(3);

        if (approval != null)
        {
            approvals.Add(approval);
            ShowNextApproval();
        }
        else if (s.State == ClaudeState.Waiting && before != ClaudeState.Waiting)
            ClaudePopup(UI.Orange, "Claude čaká na teba", Label(s), 5000);
        else if (s.State == ClaudeState.Done && before == ClaudeState.Working)
            ClaudePopup(UI.Green, "Claude dokončil", Label(s) + " · " + Duration(s.At - beforeSince), 3000);
        AfterClaudeChange();
    }

    // ---------------------------------------------------------------- project names

    readonly Dictionary<string, string> projectNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    // The git folder's name, and the subfolder under it if Claude runs deeper: "Ostrov", "Ostrov › src".
    string ProjectName(string cwd)
    {
        string name;
        if (projectNames.TryGetValue(cwd, out name)) return name;
        string clean = cwd.TrimEnd('\\', '/');
        name = Path.GetFileName(clean);
        if (string.IsNullOrEmpty(name)) name = clean;
        try
        {
            var dir = new DirectoryInfo(clean);
            for (var d = dir; d != null; d = d.Parent)
            {
                if (Directory.Exists(Path.Combine(d.FullName, ".git")) || File.Exists(Path.Combine(d.FullName, ".git")))
                {
                    if (!string.Equals(d.FullName.TrimEnd('\\'), dir.FullName.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) name = d.Name + " › " + dir.Name;
                    break;
                }
            }
        }
        catch (Exception ex) { Store.Log("project name: " + ex.Message); }
        projectNames[cwd] = name;
        return name;
    }

    // Two sessions in the same project get "Ostrov", "Ostrov (2)".
    string Label(ClaudeSession s)
    {
        var same = claudeSessions.Values.Where(x => x.Name == s.Name).OrderBy(x => x.Id, StringComparer.Ordinal).ToList();
        if (same.Count < 2) return s.Name;
        return s.Name + " (" + (same.IndexOf(s) + 1) + ")";
    }

    static string Duration(TimeSpan d)
    {
        if (d.TotalMinutes < 1) return "<1 min";
        if (d.TotalHours < 1) return (int)d.TotalMinutes + " min";
        return (int)d.TotalHours + " h " + d.Minutes + " min";
    }

    // ---------------------------------------------------------------- pop-ups and approvals

    void ClaudePopup(Brush color, string title, string folder, int ms)
    {
        if (mode == Mode.Expanded || approvalShown != null) return;
        var p = MakePopup(ClaudeGlyph, color, title, false);
        p.Value.Text = folder;
        p.Value.Foreground = UI.Dim;
        ShowPopup(p.Root, 400, PopH, ms, false);
    }

    void ShowNextApproval()
    {
        approvals.RemoveAll(a => a.Decided.WaitOne(0));
        if (approvalShown != null && !approvalShown.Decided.WaitOne(0)) return;
        approvalShown = null;
        var next = approvals.FirstOrDefault();
        if (next == null) return;
        if (hidden || Opt.UserHidden) { next.Decide(3); return; }    // a game or hidden by hand: the terminal asks
        if (mode == Mode.Expanded) { if (tab == TabClaude) RenderClaude(); return; }    // pops up once the island closes
        approvalShown = next;
        ClaudeSession s;
        claudeSessions.TryGetValue(next.SessionId, out s);
        approvalCard = ApprovalCard(next, s);
        ShowPopup(approvalCard, 460, 96, Opt.ClaudeApproveSeconds * 1000, true);
    }

    UIElement ApprovalCard(Approval a, ClaudeSession s)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 14, 10) };
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var top = UI.Columns(UI.Auto, UI.Star);
        top.Children.Add(UI.At(UI.Icon(ClaudeGlyph, 16, UI.Orange), 0));
        var title = UI.Text((s != null ? Label(s) : "Claude") + " chce: " + a.Tool, 13.5, UI.Fg, FontWeights.SemiBold);
        title.Margin = new Thickness(9, 0, 0, 0);
        top.Children.Add(UI.At(title, 1));
        g.Children.Add(UI.Row(top, 0));
        var bottom = UI.Columns(UI.Star, UI.Auto);
        bottom.Margin = new Thickness(0, 8, 0, 0);
        var detail = UI.Text(a.Detail.Length > 0 ? a.Detail : "bez podrobností", 12, UI.Dim, FontWeights.Normal);
        detail.FontFamily = new FontFamily("Cascadia Mono, Consolas");
        detail.Margin = new Thickness(0, 0, 10, 0);
        bottom.Children.Add(UI.At(detail, 0));
        bottom.Children.Add(UI.At(ApprovalButtons(a), 1));
        g.Children.Add(UI.Row(bottom, 1));
        return g;
    }

    StackPanel ApprovalButtons(Approval a)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Pad(UI.Button(Centered(UI.Text("Povoliť", 12, UI.Fg, FontWeights.SemiBold)), 70, 28, 14, UI.Green, delegate { a.Decide(1); })));
        buttons.Children.Add(Pad(UI.Button(Centered(UI.Text("Zamietnuť", 12, UI.Fg, FontWeights.SemiBold)), 80, 28, 14, UI.Red, delegate { a.Decide(2); })));
        var term = Pad(UI.Button(Centered(UI.Text("Terminál", 12, UI.Fg, FontWeights.SemiBold)), 74, 28, 14, UI.Card, delegate
        {
            a.Decide(3);
            ClaudeSession s;
            if (claudeSessions.TryGetValue(a.SessionId, out s)) FocusSession(s);
        }));
        term.ToolTip = "Odpovedať v okne Claude Code";
        buttons.Children.Add(term);
        return buttons;
    }

    // On the island's thread, once the hook has answered.
    void ApprovalFinished(Approval a)
    {
        approvals.Remove(a);
        if (approvalShown == a)
        {
            approvalShown = null;
            if (mode == Mode.Popup && popupLayer.Children.Count == 1 && popupLayer.Children[0] == approvalCard) { popupTimer.Stop(); EndPopup(); }
        }
        ShowNextApproval();
        AfterClaudeChange();
    }

    // Keeps the approval card from turning into the full island when the mouse goes over it.
    bool HoldingApproval { get { return approvalShown != null && mode == Mode.Popup; } }

    void FocusSession(ClaudeSession s)
    {
        if (!ProcessWindows.Alive(s.Window) && s.Pid > 0) s.Window = ProcessWindows.WindowFor(s.Pid, hwnd);
        if (!ProcessWindows.Alive(s.Window)) return;
        Collapse();
        ProcessWindows.BringToFront(s.Window);
    }

    void AfterClaudeChange()
    {
        UpdateCollapsed();
        if (built && mode == Mode.Expanded && tab == TabClaude) RenderClaude();
    }

    ClaudeState ClaudeStatus()
    {
        if (!Opt.ClaudeCode) return ClaudeState.None;
        if (claudeSessions.Values.Any(s => s.State == ClaudeState.Waiting)) return ClaudeState.Waiting;
        if (claudeSessions.Values.Any(s => s.State == ClaudeState.Working)) return ClaudeState.Working;
        return ClaudeState.None;
    }

    // Once a minute: forget stale sessions (a closed terminal sends no SessionEnd), refresh the limits.
    void ClaudeHousekeeping()
    {
        var now = DateTime.Now;
        foreach (var s in claudeSessions.Values.ToList())
        {
            if (s.State == ClaudeState.Working && (now - s.At).TotalMinutes > 20) { s.State = ClaudeState.None; s.Since = now; }
            if (s.State != ClaudeState.Working && s.State != ClaudeState.Waiting && (now - s.At).TotalHours > 3) claudeSessions.Remove(s.Id);
        }
        FetchLimits();
        AfterClaudeChange();
    }

    static string ClaudeSettingsFile { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\settings.json"); } }

    // Are Ostrov's hooks in ~/.claude/settings.json? And does the approval hook carry the secret?
    static bool HooksInstalled()
    {
        try { return File.Exists(ClaudeSettingsFile) && File.ReadAllText(ClaudeSettingsFile).Contains("127.0.0.1:" + ClaudePort); }
        catch (Exception) { return false; }
    }

    public static bool ApprovalHookInstalled(string token)
    {
        try { return File.Exists(ClaudeSettingsFile) && File.ReadAllText(ClaudeSettingsFile).Contains(token); }
        catch (Exception) { return false; }
    }

    // The "hooks" block for ~/.claude/settings.json. With the token, PermissionRequest waits up to 2 minutes for the island.
    public static string HooksJson(string token)
    {
        string url = "http://127.0.0.1:" + ClaudePort + "/claude";
        var events = new[] { "SessionStart", "UserPromptSubmit", "PreToolUse", "PermissionRequest", "Notification", "Stop", "StopFailure", "SessionEnd" };
        var sb = new StringBuilder("\"hooks\": {\r\n");
        for (int i = 0; i < events.Length; i++)
        {
            bool approve = events[i] == "PermissionRequest" && !string.IsNullOrEmpty(token);
            string headers = approve ? "{ \"X-Ostrov\": \"1\", \"X-Ostrov-Token\": \"" + token + "\" }" : "{ \"X-Ostrov\": \"1\" }";
            sb.Append("  \"" + events[i] + "\": [{ \"hooks\": [{ \"type\": \"http\", \"url\": \"" + url + "\", \"headers\": " + headers
                + ", \"timeout\": " + (approve ? 120 : 2) + " }] }]" + (i < events.Length - 1 ? "," : "") + "\r\n");
        }
        return sb.Append("}").ToString();
    }

    // ---------------------------------------------------------------- Claude usage limits

    internal class ClaudeLimit { public string Label; public int Percent; public DateTime Resets; }

    List<ClaudeLimit> limits;
    string limitsError;
    bool limitsBusy, limitsStale;
    DateTime nextLimits = DateTime.MinValue;    // asks at most every 5 minutes, 15 after a "too many requests"
    DateTime limitsAt = DateTime.MinValue;
    DateTime limitsCachedAt;
    readonly Dictionary<string, int> limitWarned = new Dictionary<string, int>();

    public static string LimitsScript
    {
        get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".claude\bin\claude-limits.py"); }
    }

    // Runs the person's own claude-limits.py (it reads the Claude Code login and asks Anthropic).
    // Ostrov itself never connects to Anthropic or touches the login. Skipped while a game is in front.
    void FetchLimits(bool force = false)
    {
        if (!Opt.ClaudeLimits || limitsBusy || gameNow || (hidden && !Opt.UserHidden)) return;
        if (DateTime.Now < nextLimits && !(force && DateTime.Now >= limitsRetryAfter)) return;
        nextLimits = DateTime.Now.AddMinutes(5);
        string script = LimitsScript;
        if (!File.Exists(script)) { limitsError = "Skript claude-limits.py sa nenašiel"; AfterClaudeChange(); return; }
        limitsBusy = true;
        limitsAt = DateTime.Now;
        string args = "\"" + script + "\" --json" + (force ? " -f" : "");
        ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null, output = null;
            // "python" first; if it is missing (or only the Microsoft Store alias, exit 9009), the "py" launcher.
            foreach (var exe in new[] { "python", "py" })
            {
                error = null;
                try
                {
                    var psi = new ProcessStartInfo(exe, "-X utf8 " + args)
                    {
                        UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                        StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                    };
                    using (var p = Process.Start(psi))
                    {
                        var outTask = p.StandardOutput.ReadToEndAsync();
                        var errTask = p.StandardError.ReadToEndAsync();
                        if (!p.WaitForExit(30000)) { try { p.Kill(); } catch (Exception ex) { Store.Log("limits kill: " + ex.Message); } error = "Skript neodpovedal"; }
                        else if (p.ExitCode == 9009) { error = "Python sa nedá spustiť"; continue; }
                        else if (p.ExitCode != 0) error = errTask.Result + outTask.Result;
                        else output = outTask.Result;
                    }
                    break;
                }
                catch (Exception ex) { error = "Python sa nedá spustiť"; Store.Log("limits " + exe + ": " + ex.Message); }
            }
            int retry = error != null ? RetryAfter(error) : 0;
            if (error != null && error != "Skript neodpovedal" && error != "Python sa nedá spustiť") error = LimitsErrorText(error);
            Ui(delegate
            {
                limitsBusy = false;
                if (output != null)
                {
                    bool stale;
                    var list = ParseLimits(output, out stale);
                    if (list != null) { limits = list; limitsStale = stale; limitsCachedAt = DateTime.MinValue; limitsError = null; limitsExpired = false; WarnLimits(); }
                    else limitsError = "Neznámy formát limitov";
                }
                else
                {
                    limitsError = error;
                    limitsExpired = error != null && error.StartsWith("Prihlásenie vypršalo");
                    if (limitsExpired) QuietRenew();
                    if (error != null && error.Contains("obmedzil"))
                    {
                        // The server says how long to wait; asking sooner only keeps the block going.
                        limitsRetryAfter = DateTime.Now.AddSeconds(Math.Max(retry, 15 * 60));
                        nextLimits = limitsRetryAfter;
                        limitsError = "Anthropic dočasne obmedzil dopyty, skúsim " + Until(limitsRetryAfter);
                    }
                    if (limits == null) LimitsFromCache();
                }
                AfterClaudeChange();
            });
        });
    }

    DateTime limitsRetryAfter = DateTime.MinValue;
    bool limitsExpired;

    // "error: usage endpoint returned HTTP 429 (retry-after 3253)" -> 3253
    internal static int RetryAfter(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @"retry-after (\d+)");
        int s;
        return m.Success && int.TryParse(m.Groups[1].Value, out s) ? s : 0;
    }

    // The token in ~/.claude/.credentials.json lasts about 8 hours and only Claude Code renews it; the
    // desktop app keeps its own copy. So when it has run out, Ostrov runs one tiny "claude -p" out of
    // sight (Haiku, one turn, a few seconds), Claude Code renews the token itself, and the limits load
    // again. At most once an hour, never during a game. Ostrov never reads or writes the login itself.
    static string RenewDir { get { return Path.Combine(Store.Dir, "claude-renew"); } }
    bool renewing;
    DateTime lastRenew = DateTime.MinValue;

    void QuietRenew()
    {
        if (renewing || gameNow || (DateTime.Now - lastRenew).TotalMinutes < 60) return;
        renewing = true;
        lastRenew = DateTime.Now;
        limitsError = "Obnovujem prihlásenie…";
        ThreadPool.QueueUserWorkItem(delegate
        {
            bool ok = false;
            try
            {
                Directory.CreateDirectory(RenewDir);
                var psi = new ProcessStartInfo("cmd.exe", "/c claude -p \"Odpovedz len: ok\" --model haiku --max-turns 1")
                {
                    UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = RenewDir,
                    RedirectStandardOutput = true, RedirectStandardError = true,
                    StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
                };
                using (var p = Process.Start(psi))
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    var errTask = p.StandardError.ReadToEndAsync();
                    if (!p.WaitForExit(120000)) { try { p.Kill(); } catch (Exception) { } Store.Log("claude renew: no answer in 2 minutes"); }
                    else if (p.ExitCode != 0) Store.Log("claude renew: exit " + p.ExitCode + " " + (errTask.Result + outTask.Result).Trim());
                    else ok = true;
                }
            }
            catch (Exception ex) { Store.Log("claude renew: " + ex.Message); }
            Ui(delegate
            {
                renewing = false;
                if (ok) { nextLimits = DateTime.MinValue; FetchLimits(); }
                else { limitsError = "Prihlásenie vypršalo – obnov ho tlačidlom nižšie"; AfterClaudeChange(); }
            });
        });
    }

    static bool IsRenewSession(string cwd)
    {
        return !string.IsNullOrEmpty(cwd) && string.Equals(cwd.TrimEnd('\\', '/'), RenewDir, StringComparison.OrdinalIgnoreCase);
    }

    // Claude Code in a terminal renews the login in ~/.claude/.credentials.json (the desktop app keeps its own copy).
    void RenewClaudeLogin()
    {
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe", "/k title Obnova prihlásenia Clauda & echo Po načítaní Claude Code ho zavri (Ctrl+C dvakrát). & claude")
            {
                UseShellExecute = true,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            });
            nextLimits = DateTime.MinValue;
        }
        catch (Exception ex) { Store.Log("claude login: " + ex.Message); limitsError = "Claude Code sa nedá spustiť"; AfterClaudeChange(); }
    }

    internal static string LimitsErrorText(string text)
    {
        if (text.Contains("expired")) return "Prihlásenie vypršalo – obnov ho tlačidlom nižšie";
        if (text.Contains("credentials")) return "Claude Code nie je prihlásený";
        if (text.Contains("HTTP 429")) return "Anthropic dočasne obmedzil dopyty, skúsim neskôr";
        if (text.Contains("HTTP")) return "Anthropic odmietol požiadavku";
        return "Limity sa nepodarilo načítať";
    }

    // After an error: the last values the script saved, marked as old.
    void LimitsFromCache()
    {
        try
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @".cache\claude-limits.json");
            if (!File.Exists(f)) return;
            bool stale;
            var list = ParseLimits(File.ReadAllText(f), out stale);
            if (list == null) return;
            limits = list;
            limitsStale = true;
            limitsCachedAt = File.GetLastWriteTime(f);
        }
        catch (Exception ex) { Store.Log("limits cache: " + ex.Message); }
    }

    internal static List<ClaudeLimit> ParseLimits(string json, out bool stale)
    {
        stale = false;
        try
        {
            var d = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(json) as Dictionary<string, object>;
            if (d == null) return null;
            object st;
            stale = d.TryGetValue("_stale", out st) && st is bool && (bool)st;
            object raw;
            if (!d.TryGetValue("limits", out raw) || !(raw is IEnumerable)) return null;
            var list = new List<ClaudeLimit>();
            foreach (var item in (IEnumerable)raw)
            {
                var l = item as Dictionary<string, object>;
                if (l == null) continue;
                string kind = Field(l, "kind");
                string label = kind == "session" ? "5 hodín" : kind == "weekly_all" ? "Týždeň" : kind == "weekly_scoped" ? "Týždeň · " + ScopedModel(l) : kind;
                double pct;
                double.TryParse(Field(l, "percent"), NumberStyles.Float, CultureInfo.InvariantCulture, out pct);
                DateTime resets = DateTime.MinValue;
                DateTimeOffset when;
                if (DateTimeOffset.TryParse(Field(l, "resets_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out when)) resets = when.LocalDateTime;
                list.Add(new ClaudeLimit { Label = label, Percent = (int)Math.Round(pct), Resets = resets });
            }
            return list;
        }
        catch (Exception) { return null; }
    }

    static string ScopedModel(Dictionary<string, object> l)
    {
        try
        {
            var scope = l["scope"] as Dictionary<string, object>;
            var model = scope["model"] as Dictionary<string, object>;
            return Field(model, "display_name");
        }
        catch (Exception) { return "model"; }
    }

    // A pop-up the first time a limit passes 80 % and 95 %, with when it resets. Below 80 % again (after a reset) it can warn anew.
    void WarnLimits()
    {
        foreach (var l in limits)
        {
            int warned;
            limitWarned.TryGetValue(l.Label, out warned);
            int level = l.Percent >= 95 ? 95 : l.Percent >= 80 ? 80 : 0;
            if (level > warned && approvalShown == null && mode != Mode.Expanded)
            {
                var p = MakePopup(ClaudeGlyph, level >= 95 ? UI.Red : UI.Orange, "Claude limit " + l.Label, false);
                p.Value.Text = l.Percent + " %" + (l.Resets > DateTime.Now ? " · reset " + Until(l.Resets) : "");
                p.Value.Foreground = level >= 95 ? UI.Red : UI.Orange;
                ShowPopup(p.Root, 420, PopH, 6000, false);
            }
            limitWarned[l.Label] = level;
        }
    }

    // ---------------------------------------------------------------- Claude tab

    StackPanel claudeList, limitList;

    Grid BuildClaude()
    {
        var page = UI.Columns(UI.Star, UI.Px(8), UI.Px(190));
        var left = new StackPanel();
        left.Children.Add(UI.Text("Claude Code · klik prepne do okna", 12, UI.Dim, FontWeights.SemiBold));
        claudeList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        left.Children.Add(new ScrollViewer { Content = claudeList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 190 });
        page.Children.Add(UI.At(UI.Panel(left, new Thickness(12, 12, 12, 10)), 0));
        var right = new StackPanel();
        right.Children.Add(UI.Text("Limity plánu", 12, UI.Dim, FontWeights.SemiBold));
        limitList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        right.Children.Add(limitList);
        page.Children.Add(UI.At(UI.Panel(right, new Thickness(14, 12, 14, 12)), 2));
        return page;
    }

    static TextBlock Small(string text, Brush color)
    {
        var t = UI.Text(text, 11.5, color, FontWeights.Normal);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        t.TextWrapping = TextWrapping.Wrap;
        return t;
    }

    static string Ago(DateTime t)
    {
        var d = DateTime.Now - t;
        if (d.TotalMinutes < 1) return "práve teraz";
        if (d.TotalMinutes < 60) return "pred " + (int)d.TotalMinutes + " min";
        return "pred " + (int)d.TotalHours + " h";
    }

    static string Until(DateTime t)
    {
        var d = t - DateTime.Now;
        if (d.TotalMinutes < 1) return "teraz";
        if (d.TotalHours < 1) return "o " + (int)d.TotalMinutes + " min";
        if (d.TotalDays < 1) return "o " + (int)d.TotalHours + " h " + d.Minutes + " min";
        return "o " + (int)d.TotalDays + " d " + d.Hours + " h";
    }

    // "pracuje 4 min", "čaká 2 min", "hotovo · pred 5 min".
    static string StateText(ClaudeSession s)
    {
        var since = DateTime.Now - s.Since;
        switch (s.State)
        {
            case ClaudeState.Working: return "pracuje " + Duration(since);
            case ClaudeState.Waiting: return "čaká " + Duration(since);
            case ClaudeState.Done: return "hotovo · " + Ago(s.At);
            default: return "nečinný · " + Ago(s.At);
        }
    }

    void RenderClaude()
    {
        if (claudeList == null) return;
        if (claudeTabTimer != null && !claudeTabTimer.IsEnabled && mode == Mode.Expanded) claudeTabTimer.Start();
        claudeList.Children.Clear();
        if (!Opt.ClaudeCode) claudeList.Children.Add(Small("Sledovanie je vypnuté v Nastaveniach.", UI.Dim));
        else if (claudeServerError != null) claudeList.Children.Add(Small(claudeServerError + ".", UI.Red));
        else if (!HooksInstalled()) claudeList.Children.Add(Small("Hooky v Claude Code ešte nie sú pridané. Pozri Nastavenia → Claude.", UI.Orange));
        else if (claudeSessions.Count == 0) claudeList.Children.Add(Small("Žiadna session. Keď spustíš Claude Code, objaví sa tu.", UI.Dim));
        var order = claudeSessions.Values.OrderBy(x => x.State == ClaudeState.Waiting ? 0 : x.State == ClaudeState.Working ? 1 : 2).ThenByDescending(x => x.At);
        foreach (var s in order.Take(6))
        {
            var session = s;
            var box = new StackPanel();
            var row = UI.Columns(UI.Px(14), UI.Star, UI.Auto);
            Brush color = s.State == ClaudeState.Working ? ClaudeColor : s.State == ClaudeState.Waiting ? UI.Orange : s.State == ClaudeState.Done ? UI.Green : UI.Dim;
            row.Children.Add(UI.At(new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = color, VerticalAlignment = VerticalAlignment.Center }, 0));
            var name = UI.Text(Label(s), 13, UI.Fg, FontWeights.SemiBold);
            row.Children.Add(UI.At(name, 1));
            var info = UI.Text(StateText(s), 11.5, color, FontWeights.Normal);
            info.Margin = new Thickness(8, 1, 0, 0);
            row.Children.Add(UI.At(info, 2));
            box.Children.Add(row);

            var pending = approvals.FirstOrDefault(a => a.SessionId == s.Id && !a.Decided.WaitOne(0));
            if (pending != null)
            {
                var ask = UI.Columns(UI.Star, UI.Auto);
                ask.Margin = new Thickness(14, 4, 0, 0);
                var what = UI.Text(pending.Tool + (pending.Detail.Length > 0 ? ": " + pending.Detail : ""), 11.5, UI.Dim, FontWeights.Normal);
                what.Margin = new Thickness(0, 0, 6, 0);
                ask.Children.Add(UI.At(what, 0));
                ask.Children.Add(UI.At(ApprovalButtons(pending), 1));
                box.Children.Add(ask);
            }

            var card = UI.Button(box, 0, 0, 10, null, delegate { FocusSession(session); });
            card.Padding = new Thickness(4, 4, 4, 4);
            card.ToolTip = string.IsNullOrEmpty(s.Cwd) ? null : s.Cwd;
            claudeList.Children.Add(card);
        }

        limitList.Children.Clear();
        if (!Opt.ClaudeLimits) { limitList.Children.Add(Small("Limity sú vypnuté v Nastaveniach.", UI.Dim)); return; }
        if (limits == null)
        {
            limitList.Children.Add(Small(limitsError ?? (limitsBusy ? "Načítavam…" : "Zatiaľ nenačítané."), limitsError != null ? UI.Orange : UI.Dim));
            if (!limitsBusy) FetchLimits();
            LimitButtons();
            return;
        }
        foreach (var l in limits.Take(3))
        {
            // Old data whose window already reset says nothing about the new window.
            bool passed = l.Resets > DateTime.MinValue && l.Resets < DateTime.Now;
            var head = UI.Columns(UI.Star, UI.Auto);
            head.Children.Add(UI.At(UI.Text(l.Label, 12.5, UI.Fg, FontWeights.SemiBold), 0));
            Brush tone = passed ? UI.Dim : l.Percent >= 90 ? UI.Red : l.Percent >= 75 ? UI.Orange : UI.Green;
            head.Children.Add(UI.At(UI.Text(passed ? "—" : l.Percent + " %", 12.5, tone, FontWeights.SemiBold), 1));
            limitList.Children.Add(head);
            var track = new Grid { Height = 6, Margin = new Thickness(0, 4, 0, 3) };
            track.Children.Add(new Border { Background = UI.B("#2EFFFFFF"), CornerRadius = new CornerRadius(3) });
            var fill = new Border { Background = tone, CornerRadius = new CornerRadius(3), HorizontalAlignment = HorizontalAlignment.Left };
            int pct = passed ? 0 : l.Percent;
            track.SizeChanged += delegate { fill.Width = track.ActualWidth * Math.Max(0, Math.Min(100, pct)) / 100.0; };
            track.Children.Add(fill);
            limitList.Children.Add(track);
            var reset = Small(l.Resets > DateTime.MinValue ? (passed ? "po resete, čakám na nové údaje" : "reset " + Until(l.Resets) + " (" + l.Resets.ToString("ddd HH:mm", new CultureInfo("sk-SK")) + ")") : "", UI.Dim);
            reset.Margin = new Thickness(0, 0, 0, 7);
            limitList.Children.Add(reset);
        }
        string foot = limitsStale && limitsCachedAt > DateTime.MinValue ? "staré údaje (" + Ago(limitsCachedAt) + ")" + (limitsError != null ? " · " + limitsError : "")
            : limitsError ?? (limitsStale ? "offline, staršie údaje" : "aktualizované " + Ago(limitsAt));
        limitList.Children.Add(Small(foot, limitsError != null ? UI.Orange : UI.Dim));
        LimitButtons();
    }

    // "Obnoviť" (skips the 5-minute wait, not a "too many requests" pause) and, after an expired login, "Obnoviť prihlásenie".
    void LimitButtons()
    {
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        bool blocked = DateTime.Now < limitsRetryAfter;
        var refresh = UI.Button(Centered(UI.Text(limitsBusy ? "Načítavam…" : "Obnoviť", 11.5, blocked ? UI.Dim : UI.Fg, FontWeights.SemiBold)), 74, 24, 12, UI.B("#22FFFFFF"),
            delegate { if (!limitsBusy && !blocked) { FetchLimits(true); AfterClaudeChange(); } });
        if (blocked) refresh.ToolTip = "Anthropic obmedzil dopyty, skúsim " + Until(limitsRetryAfter);
        row.Children.Add(refresh);
        if (limitsExpired)
        {
            var login = UI.Button(Centered(UI.Text("Obnoviť prihlásenie", 11.5, UI.Fg, FontWeights.SemiBold)), 124, 24, 12, ClaudeColor, RenewClaudeLogin);
            login.Margin = new Thickness(0, 6, 0, 0);
            login.ToolTip = "Otvorí Claude Code v termináli, ten obnoví prihlásenie. Potom ho zavri.";
            row.Children.Add(login);
        }
        limitList.Children.Add(row);
    }
}
