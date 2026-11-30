// The "Dnes" tab: today's and tomorrow's events from Google Calendar, and open Google Tasks.
// A click on an event opens it in the browser; the circle in front of a task ticks it off.
// Refreshed every 5 minutes while signed in (not during a game), plus a pop-up before each event.

using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

partial class Island
{
    const string CalendarGlyph = "";
    const string TaskGlyph = "";

    class CalEvent
    {
        public string Id, Title, Calendar, Link;
        public Brush Color;
        public DateTime Start, End;
        public bool AllDay;
    }

    class GTask
    {
        public string Id, ListId, List, Title;
        public DateTime Due;    // MinValue: no date
        public bool Ticking;
    }

    List<CalEvent> events;
    List<GTask> tasks;
    string googleError;
    bool googleBusy;
    DateTime googleAt = DateTime.MinValue;
    DispatcherTimer googleTimer, reminderTimer;
    readonly HashSet<string> reminded = new HashSet<string>();
    StackPanel eventList, taskList;
    static readonly CultureInfo Sk = new CultureInfo("sk-SK");

    void StartGoogle()
    {
        if (googleTimer == null)
        {
            googleTimer = MakeTimer(5 * 60 * 1000, delegate { FetchGoogle(false); });
            googleTimer.Start();
            reminderTimer = MakeTimer(30 * 1000, delegate { RemindEvents(); });
            reminderTimer.Start();
        }
        FetchGoogle(true);
    }

    // Called after signing in or out from Settings.
    public void GoogleChanged()
    {
        events = null;
        tasks = null;
        googleError = null;
        googleAt = DateTime.MinValue;
        FetchGoogle(true);
        if (built && tab == TabToday) RenderToday();
    }

    void FetchGoogle(bool force)
    {
        if (googleBusy || gameNow) return;
        if (!force && (DateTime.Now - googleAt).TotalMinutes < 1) return;
        if (!Google.SignedIn) { events = null; tasks = null; AfterGoogleChange(); return; }
        googleBusy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            List<CalEvent> ev = null;
            List<GTask> ts = null;
            string error = null;
            try { ev = LoadEvents(); }
            catch (Google.SignInExpired ex) { error = ex.Message + " Prihlás sa znova v Nastaveniach → Google."; }
            catch (Google.BadClient ex) { error = ex.Message + " Skontroluj ich v Google Cloud Console a v Nastaveniach → Google."; Store.Log("google: " + ex.Message); }
            catch (WebException ex) { error = GoogleProblem(ex, "Kalendár"); }
            catch (Exception ex) { error = "Kalendár sa nepodarilo načítať."; Store.Log("calendar: " + ex); }
            if (error == null)
            {
                try { ts = LoadTasks(); }
                catch (WebException ex) { error = GoogleProblem(ex, "Úlohy"); }
                catch (Exception ex) { error = "Úlohy sa nepodarilo načítať."; Store.Log("tasks: " + ex); }
            }
            Ui(delegate
            {
                googleBusy = false;
                googleAt = DateTime.Now;
                if (ev != null) events = ev;
                if (ts != null) tasks = ts;
                googleError = error;
                AfterGoogleChange();
                RemindEvents();
            });
        });
    }

    static string GoogleProblem(WebException ex, string what)
    {
        string text = Google.ErrorText(ex);
        Store.Log("google " + what + ": " + text);
        if (text.Contains("accessNotConfigured") || text.Contains("SERVICE_DISABLED") || text.Contains("has not been used"))
            return what + ": v Google Cloud ešte nie je zapnuté API (" + (what == "Úlohy" ? "Google Tasks API" : "Google Calendar API") + ").";
        if (ex.Response == null) return what + ": bez pripojenia k internetu.";
        return what + " sa nepodarilo načítať (" + text.Split(' ').Take(2).Aggregate((a, b) => a + " " + b) + ").";
    }

    static string Rfc3339(DateTime local) { return local.ToString("yyyy-MM-dd'T'HH:mm:ssK", CultureInfo.InvariantCulture); }

    // Events from now until the end of tomorrow, from every calendar shown in Google Calendar.
    static List<CalEvent> LoadEvents()
    {
        var list = new List<CalEvent>();
        var cals = Google.Get("https://www.googleapis.com/calendar/v3/users/me/calendarList?minAccessRole=reader&maxResults=50") as Dictionary<string, object>;
        var items = (cals != null && cals.ContainsKey("items") ? cals["items"] as IEnumerable : null) ?? new object[0];
        DateTime from = DateTime.Today, to = DateTime.Today.AddDays(2);
        int count = 0;
        foreach (var raw in items)
        {
            var cal = raw as Dictionary<string, object>;
            if (cal == null) continue;
            object sel;
            bool selected = cal.TryGetValue("selected", out sel) && sel is bool && (bool)sel;
            bool primary = cal.TryGetValue("primary", out sel) && sel is bool && (bool)sel;
            if (!selected && !primary) continue;
            if (++count > 12) break;
            string id = Google.Str(cal, "id"), name = Google.Str(cal, "summaryOverride");
            if (name.Length == 0) name = Google.Str(cal, "summary");
            Brush color = UI.Blue;
            try { color = UI.B(Google.Str(cal, "backgroundColor")); } catch (Exception qe) { Store.Quiet("Today:138", qe); }
            var res = Google.Get("https://www.googleapis.com/calendar/v3/calendars/" + Uri.EscapeDataString(id) + "/events?singleEvents=true&orderBy=startTime&maxResults=50"
                + "&timeMin=" + Uri.EscapeDataString(Rfc3339(from)) + "&timeMax=" + Uri.EscapeDataString(Rfc3339(to))) as Dictionary<string, object>;
            var evs = (res != null && res.ContainsKey("items") ? res["items"] as IEnumerable : null) ?? new object[0];
            foreach (var r in evs)
            {
                var e = r as Dictionary<string, object>;
                if (e == null || Google.Str(e, "status") == "cancelled") continue;
                if (Declined(e)) continue;
                var start = e.ContainsKey("start") ? e["start"] as Dictionary<string, object> : null;
                var end = e.ContainsKey("end") ? e["end"] as Dictionary<string, object> : null;
                bool allDay = start != null && !start.ContainsKey("dateTime");
                DateTime s, f;
                if (!When(start, out s) || !When(end, out f)) continue;
                string title = Google.Str(e, "summary");
                list.Add(new CalEvent
                {
                    Id = Google.Str(e, "id"), Title = title.Length > 0 ? title : "(bez názvu)", Calendar = name, Link = Google.Str(e, "htmlLink"),
                    Color = color, Start = s, End = f, AllDay = allDay,
                });
            }
        }
        return list.Where(e => e.End > DateTime.Now).OrderBy(e => e.Start.Date).ThenBy(e => e.AllDay ? 0 : 1).ThenBy(e => e.Start).ToList();
    }

    // An invitation you said no to doesn't count.
    static bool Declined(Dictionary<string, object> e)
    {
        object raw;
        if (!e.TryGetValue("attendees", out raw) || !(raw is IEnumerable)) return false;
        foreach (var a in (IEnumerable)raw)
        {
            var d = a as Dictionary<string, object>;
            object self;
            if (d != null && d.TryGetValue("self", out self) && self is bool && (bool)self) return Google.Str(d, "responseStatus") == "declined";
        }
        return false;
    }

    static bool When(Dictionary<string, object> d, out DateTime t)
    {
        t = DateTime.MinValue;
        if (d == null) return false;
        DateTimeOffset o;
        if (d.ContainsKey("dateTime") && DateTimeOffset.TryParse(Google.Str(d, "dateTime"), CultureInfo.InvariantCulture, DateTimeStyles.None, out o)) { t = o.LocalDateTime; return true; }
        return DateTime.TryParseExact(Google.Str(d, "date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out t);
    }

    // Open tasks from every list: overdue and today's first, then the rest by date, then those with no date.
    static List<GTask> LoadTasks()
    {
        var list = new List<GTask>();
        var lists = Google.Get("https://tasks.googleapis.com/tasks/v1/users/@me/lists?maxResults=20") as Dictionary<string, object>;
        var items = (lists != null && lists.ContainsKey("items") ? lists["items"] as IEnumerable : null) ?? new object[0];
        int count = 0;
        foreach (var raw in items)
        {
            var l = raw as Dictionary<string, object>;
            if (l == null || ++count > 8) continue;
            string listId = Google.Str(l, "id"), listName = Google.Str(l, "title");
            var res = Google.Get("https://tasks.googleapis.com/tasks/v1/lists/" + Uri.EscapeDataString(listId) + "/tasks?showCompleted=false&showHidden=false&maxResults=100") as Dictionary<string, object>;
            var ts = (res != null && res.ContainsKey("items") ? res["items"] as IEnumerable : null) ?? new object[0];
            foreach (var r in ts)
            {
                var t = r as Dictionary<string, object>;
                if (t == null || Google.Str(t, "status") == "completed") continue;
                string title = Google.Str(t, "title").Trim();
                if (title.Length == 0) continue;
                DateTime due = DateTime.MinValue;
                string d = Google.Str(t, "due");
                if (d.Length >= 10) DateTime.TryParseExact(d.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out due);    // Tasks keeps only the date
                list.Add(new GTask { Id = Google.Str(t, "id"), ListId = listId, List = listName, Title = title, Due = due });
            }
        }
        return list.OrderBy(t => t.Due == DateTime.MinValue ? 1 : 0).ThenBy(t => t.Due).ToList();
    }

    void TickTask(GTask t)
    {
        if (t.Ticking) return;
        t.Ticking = true;
        RenderToday();
        ThreadPool.QueueUserWorkItem(delegate
        {
            string error = null;
            try { Google.Call("PATCH", "https://tasks.googleapis.com/tasks/v1/lists/" + Uri.EscapeDataString(t.ListId) + "/tasks/" + Uri.EscapeDataString(t.Id), "{\"status\":\"completed\"}"); }
            catch (Google.SignInExpired ex) { error = ex.Message; }
            catch (Google.BadClient ex) { error = ex.Message; }
            catch (WebException ex) { error = GoogleProblem(ex, "Úlohy"); }
            catch (Exception ex) { error = "Úlohu sa nepodarilo odškrtnúť."; Store.Log("task done: " + ex); }
            Ui(delegate
            {
                t.Ticking = false;
                if (error == null && tasks != null) tasks.Remove(t);
                googleError = error;
                AfterGoogleChange();
            });
        });
    }

    void AfterGoogleChange()
    {
        if (built && mode == Mode.Expanded && tab == TabToday) RenderToday();
    }

    // ---------------------------------------------------------------- reminders

    // A pop-up shortly before an event and when it starts (all-day events don't remind).
    void RemindEvents()
    {
        if (events == null || !Opt.CalendarReminders) return;
        var now = DateTime.Now;
        foreach (var e in events)
        {
            if (e.AllDay) continue;
            double minutes = (e.Start - now).TotalMinutes;
            string soonKey = e.Id + "|" + e.Start.Ticks + "|soon", nowKey = e.Id + "|" + e.Start.Ticks + "|now";
            if (minutes <= Opt.CalendarReminderMinutes && minutes > 1 && reminded.Add(soonKey))
                EventPopup(e, "O " + (int)Math.Ceiling(minutes) + " min");
            else if (minutes <= 1 && minutes > -2 && reminded.Add(nowKey))
            {
                reminded.Add(soonKey);
                EventPopup(e, "Teraz");
            }
        }
        if (reminded.Count > 500) reminded.Clear();
    }

    void EventPopup(CalEvent e, string when)
    {
        if (mode == Mode.Expanded || approvalShown != null) return;
        var p = MakePopup(CalendarGlyph, UI.Blue, when, false);
        p.Value.Text = e.Title;
        p.Value.Foreground = UI.Fg;
        ShowPopup(p.Root, 420, PopH, 6000, false);
    }

    // ---------------------------------------------------------------- the tab

    Grid BuildToday()
    {
        var page = UI.Columns(UI.Star, UI.Px(8), UI.Star);
        var left = new StackPanel();
        left.Children.Add(UI.Text("Kalendár", 12, UI.Dim, FontWeights.SemiBold));
        eventList = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        left.Children.Add(new ScrollViewer { Content = eventList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 178 });
        page.Children.Add(UI.At(UI.Panel(left, new Thickness(12, 12, 12, 10)), 0));
        var right = new StackPanel();
        right.Children.Add(UI.Text("Úlohy", 12, UI.Dim, FontWeights.SemiBold));
        taskList = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        right.Children.Add(new ScrollViewer { Content = taskList, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, MaxHeight = 178 });
        page.Children.Add(UI.At(UI.Panel(right, new Thickness(12, 12, 12, 10)), 2));
        return page;
    }

    void RenderToday()
    {
        if (eventList == null) return;
        eventList.Children.Clear();
        taskList.Children.Clear();
        if (!Google.SignedIn)
        {
            eventList.Children.Add(Small("Prihlás sa cez Google v Nastaveniach → Google. Ukážu sa tu dnešné a zajtrajšie udalosti.", UI.Dim));
            taskList.Children.Add(Small("Tu budú tvoje úlohy z Google Tasks.", UI.Dim));
            return;
        }
        if ((DateTime.Now - googleAt).TotalMinutes >= 1) FetchGoogle(false);
        if (googleError != null)
        {
            var err = Small(googleError, UI.Orange);
            err.Margin = new Thickness(0, 0, 0, 6);
            eventList.Children.Add(err);
        }
        if (events == null) eventList.Children.Add(Small(googleBusy ? "Načítavam…" : "Zatiaľ nenačítané.", UI.Dim));
        else
        {
            if (events.Count == 0) eventList.Children.Add(Small("Dnes ani zajtra nič.", UI.Dim));
            DateTime? day = null;
            foreach (var e in events.Take(14))
            {
                if (day != e.Start.Date.Max(DateTime.Today))
                {
                    day = e.Start.Date.Max(DateTime.Today);
                    var h = UI.Text(day == DateTime.Today ? "Dnes" : day == DateTime.Today.AddDays(1) ? "Zajtra" : day.Value.ToString("dddd", Sk), 11, UI.Dim, FontWeights.SemiBold);
                    h.Margin = new Thickness(0, eventList.Children.Count > 0 ? 6 : 2, 0, 2);
                    eventList.Children.Add(h);
                }
                eventList.Children.Add(EventRow(e));
            }
        }

        if (tasks == null) { taskList.Children.Add(Small(googleBusy ? "Načítavam…" : "", UI.Dim)); return; }
        if (tasks.Count == 0) taskList.Children.Add(Small("Všetko hotové.", UI.Green));
        foreach (var t in tasks.Take(14)) taskList.Children.Add(TaskRow(t));
    }

    UIElement EventRow(CalEvent e)
    {
        var row = UI.Columns(UI.Px(12), UI.Px(78), UI.Star);
        row.Children.Add(UI.At(new Border { Width = 4, Height = 16, CornerRadius = new CornerRadius(2), Background = e.Color, VerticalAlignment = VerticalAlignment.Center }, 0));
        bool now = !e.AllDay && e.Start <= DateTime.Now && e.End > DateTime.Now;
        string time = e.AllDay ? "celý deň" : e.Start.ToString("H:mm") + "–" + e.End.ToString("H:mm");
        row.Children.Add(UI.At(UI.Text(time, 11.5, now ? UI.Green : UI.Dim, FontWeights.SemiBold), 1));
        var title = UI.Text(e.Title, 12.5, UI.Fg, now ? FontWeights.SemiBold : FontWeights.Normal);
        row.Children.Add(UI.At(title, 2));
        string link = e.Link;
        var card = UI.Button(row, 0, 24, 8, null, delegate
        {
            if (!link.StartsWith("https://www.google.com/calendar/")) return;
            Collapse();
            try { Process.Start(new ProcessStartInfo(link) { UseShellExecute = true }); } catch (Exception ex) { Store.Log("open event: " + ex.Message); }
        });
        card.ToolTip = e.Title + "\n" + e.Calendar + (e.AllDay ? "" : "\n" + e.Start.ToString("dddd d. M. H:mm", Sk) + " – " + e.End.ToString("H:mm"));
        return card;
    }

    UIElement TaskRow(GTask t)
    {
        var row = UI.Columns(UI.Px(26), UI.Star, UI.Auto);
        var circle = new Border { Width = 15, Height = 15, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1.5), BorderBrush = t.Ticking ? UI.Green : UI.Dim, Background = t.Ticking ? UI.Green : Brushes.Transparent };
        var tick = UI.Button(circle, 24, 24, 12, null, delegate { TickTask(t); });
        tick.ToolTip = "Hotovo";
        row.Children.Add(UI.At(tick, 0));
        var title = UI.Text(t.Title, 12.5, UI.Fg, FontWeights.Normal);
        title.ToolTip = t.Title + (t.List.Length > 0 ? "\n" + t.List : "");
        row.Children.Add(UI.At(title, 1));
        if (t.Due != DateTime.MinValue)
        {
            bool late = t.Due < DateTime.Today, today = t.Due == DateTime.Today;
            var due = UI.Text(late ? "mešká" : today ? "dnes" : t.Due == DateTime.Today.AddDays(1) ? "zajtra" : t.Due.ToString("d. M."), 11, late ? UI.Red : today ? UI.Orange : UI.Dim, FontWeights.SemiBold);
            due.Margin = new Thickness(6, 0, 2, 0);
            row.Children.Add(UI.At(due, 2));
        }
        row.Margin = new Thickness(0, 1, 0, 1);
        return row;
    }
}

static class DateExtensions
{
    public static DateTime Max(this DateTime a, DateTime b) { return a > b ? a : b; }
}
