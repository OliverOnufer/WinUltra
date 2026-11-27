// Optional (off by default): once a day, asks GitHub for the newest release of the project Ostrov is built on.
// This is the only time Ostrov itself goes on the internet, and it sends nothing but the request.
// The first answer is only remembered; a newer one later shows a pop-up and an item in the tray menu.

using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Threading;

partial class Island
{
    DispatcherTimer updateTimer;
    bool updateBusy;

    void StartUpdateCheck()
    {
        if (updateTimer == null)
        {
            updateTimer = MakeTimer(60 * 60 * 1000, delegate { CheckForUpdate(); });    // looks hourly whether a new day began
            updateTimer.Start();
        }
        Later(20000, CheckForUpdate);    // not while everything else is starting up
    }

    void CheckForUpdate()
    {
        var o = Opt;
        if (!o.UpdateCheck || updateBusy || gameNow || o.UpdateCheckedDay == Today) return;
        string repo = o.UpdateRepo.Trim().Trim('/');
        if (!System.Text.RegularExpressions.Regex.IsMatch(repo, @"^[\w.\-]+/[\w.\-]+$")) return;
        updateBusy = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string tag = null, url = null;
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                var release = GetJson("https://api.github.com/repos/" + repo + "/releases/latest") as Dictionary<string, object>;
                if (release != null) { tag = Field(release, "tag_name"); url = Field(release, "html_url"); }
                else
                {
                    var tags = GetJson("https://api.github.com/repos/" + repo + "/tags") as object[];
                    var first = tags != null && tags.Length > 0 ? tags[0] as Dictionary<string, object> : null;
                    if (first != null) { tag = Field(first, "name"); url = "https://github.com/" + repo + "/tree/" + Uri.EscapeDataString(tag); }
                }
                if (string.IsNullOrEmpty(tag))
                {
                    // No releases or tags at all: the newest commit on the main branch.
                    var commits = GetJson("https://api.github.com/repos/" + repo + "/commits?per_page=1") as object[];
                    var last = commits != null && commits.Length > 0 ? commits[0] as Dictionary<string, object> : null;
                    string sha = last != null ? Field(last, "sha") : "";
                    if (sha.Length >= 7) { tag = "commit " + sha.Substring(0, 7); url = Field(last, "html_url"); }
                }
            }
            catch (Exception ex) { Store.Log("update check: " + ex.Message); }
            Ui(delegate
            {
                updateBusy = false;
                o.UpdateCheckedDay = Today;
                if (!string.IsNullOrEmpty(tag) && tag != o.UpdateSeen)
                {
                    bool first = o.UpdateSeen.Length == 0;
                    o.UpdateSeen = tag;
                    if (!first)
                    {
                        o.UpdateUrl = url ?? "";
                        var p = MakePopup("", UI.Blue, (tag.StartsWith("commit ") ? "Nové zmeny v " : "Nová verzia ") + repo.Split('/')[1], false);
                        p.Value.Text = tag;
                        p.Value.Foreground = UI.Dim;
                        ShowPopup(p.Root, 440, PopH, 6000, false);
                    }
                }
                o.Save();
            });
        });
    }

    // null when GitHub answers 404 (no release yet).
    static object GetJson(string url)
    {
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.UserAgent = "Ostrov";
        req.Accept = "application/vnd.github+json";
        req.Timeout = 10000;
        req.ReadWriteTimeout = 10000;
        try
        {
            using (var res = (HttpWebResponse)req.GetResponse())
            using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                return new JavaScriptSerializer().DeserializeObject(r.ReadToEnd());
        }
        catch (WebException ex)
        {
            var res = ex.Response as HttpWebResponse;
            if (res != null && res.StatusCode == HttpStatusCode.NotFound) return null;
            throw;
        }
    }
}
