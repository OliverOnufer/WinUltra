// Google Calendar and Google Tasks, with the person's own Google sign-in.
//
// Ostrov has no Google account of its own: the person makes a free "OAuth client" (Desktop app) in their
// own Google Cloud project and pastes its ID and secret into Settings → Google. Signing in opens the
// browser at Google's page; Google sends the browser back to 127.0.0.1 on a one-off port, where Ostrov
// picks up the code (PKCE, so the code is useless to anyone else). The client secret and the refresh token
// are kept in google.dat, encrypted with Windows' DPAPI for this Windows user only.
// Scopes: read the calendars, read and tick off tasks, and the e-mail address (to show who is signed in).

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

static class Google
{
    const string AuthUrl = "https://accounts.google.com/o/oauth2/v2/auth";
    const string TokenUrl = "https://oauth2.googleapis.com/token";
    const string Scopes = "openid email https://www.googleapis.com/auth/calendar.readonly https://www.googleapis.com/auth/tasks";

    public class Creds
    {
        public string ClientId { get; set; }
        public string ClientSecret { get; set; }
        public string RefreshToken { get; set; }
        public string Email { get; set; }
    }

    static string FilePath { get { return Path.Combine(Store.Dir, "google.dat"); } }
    static readonly object gate = new object();
    static string accessToken;
    static DateTime accessUntil;

    public static Creds Load()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(FilePath)) return new Creds();
                byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), Entropy, DataProtectionScope.CurrentUser);
                return new JavaScriptSerializer().Deserialize<Creds>(Encoding.UTF8.GetString(plain)) ?? new Creds();
            }
            catch (Exception ex) { Store.Log("google.dat: " + ex.Message); return new Creds(); }
        }
    }

    public static void Save(Creds c)
    {
        lock (gate)
        {
            try
            {
                Directory.CreateDirectory(Store.Dir);
                byte[] plain = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(c));
                File.WriteAllBytes(FilePath, ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser));
            }
            catch (Exception ex) { Store.Log("google.dat save: " + ex.Message); }
            accessToken = null;
        }
    }

    static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Ostrov Google");

    public static bool SignedIn { get { var c = Load(); return !string.IsNullOrEmpty(c.RefreshToken) && !string.IsNullOrEmpty(c.ClientId); } }

    // Forgets the sign-in (keeps the client ID and secret) and tells Google to drop the token.
    public static void SignOut()
    {
        var c = Load();
        string token = c.RefreshToken;
        c.RefreshToken = null;
        c.Email = null;
        Save(c);
        if (string.IsNullOrEmpty(token)) return;
        ThreadPool.QueueUserWorkItem(delegate
        {
            try { PostForm("https://oauth2.googleapis.com/revoke", new Dictionary<string, string> { { "token", token } }); }
            catch (Exception ex) { Store.Log("google revoke: " + ex.Message); }
        });
    }

    // ---------------------------------------------------------------- sign-in (blocks; run it off the UI thread)

    // Returns null on success, or what went wrong in words.
    public static string SignIn(string clientId, string clientSecret, Func<bool> cancelled)
    {
        clientId = (clientId ?? "").Trim();
        clientSecret = (clientSecret ?? "").Trim();
        // Checked here, before the browser opens: a half-replaced ID (old text left in the box) only gets
        // Google's bare "The OAuth client was not found".
        if (!System.Text.RegularExpressions.Regex.IsMatch(clientId, @"^\d+-[a-z0-9]+\.apps\.googleusercontent\.com$"))
            return "Client ID nemá správny tvar (číslo-reťazec.apps.googleusercontent.com). V poli asi ostal starý text: "
                + "klikni doň, Ctrl+A, Delete a vlož ID znova cez ikonu kopírovania v Google Cloud.";
        if (clientSecret.Length < 10) return "Chýba Client secret.";
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

        string verifier = Base64Url(RandomBytes(32));
        string challenge;
        using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
        string state = Base64Url(RandomBytes(16));

        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            string redirect = "http://127.0.0.1:" + port;
            string url = AuthUrl + "?response_type=code&access_type=offline&prompt=consent"
                + "&client_id=" + Uri.EscapeDataString(clientId)
                + "&redirect_uri=" + Uri.EscapeDataString(redirect)
                + "&scope=" + Uri.EscapeDataString(Scopes)
                + "&code_challenge=" + challenge + "&code_challenge_method=S256&state=" + state;
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

            var until = DateTime.Now.AddMinutes(5);
            Dictionary<string, string> answer = null;
            while (answer == null)
            {
                if (cancelled()) return "Zrušené.";
                if (DateTime.Now > until) return "Prihlásenie nebolo dokončené do 5 minút.";
                if (!listener.Pending()) { Thread.Sleep(200); continue; }
                using (var client = listener.AcceptTcpClient())
                {
                    client.ReceiveTimeout = 5000;
                    var stream = client.GetStream();
                    var reader = new StreamReader(stream, Encoding.ASCII);
                    string line = reader.ReadLine() ?? "";    // GET /?state=..&code=.. HTTP/1.1
                    var parts = line.Split(' ');
                    var query = parts.Length > 1 && parts[1].Contains('?') ? ParseQuery(parts[1].Substring(parts[1].IndexOf('?') + 1)) : null;
                    bool ours = query != null && query.ContainsKey("state") && query["state"] == state;
                    string page = !ours ? "Ostrov: táto stránka nepatrí k prihláseniu."
                        : query.ContainsKey("code") ? "Ostrov je prihlásený do Google. Toto okno môžeš zavrieť."
                        : "Prihlásenie sa nepodarilo. Toto okno môžeš zavrieť.";
                    byte[] html = Encoding.UTF8.GetBytes("<!doctype html><meta charset=utf-8><title>Ostrov</title>"
                        + "<body style=\"font:16px Segoe UI,sans-serif;background:#111;color:#eee;display:grid;place-items:center;height:90vh\"><p>" + page + "</p>");
                    byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " + html.Length + "\r\nConnection: close\r\n\r\n");
                    stream.Write(head, 0, head.Length);
                    stream.Write(html, 0, html.Length);
                    if (ours) answer = query;
                }
            }
            if (!answer.ContainsKey("code")) return answer.ContainsKey("error") && answer["error"] == "access_denied" ? "Prístup si nepovolil." : "Google vrátil chybu: " + (answer.ContainsKey("error") ? answer["error"] : "?");

            var token = PostForm(TokenUrl, new Dictionary<string, string>
            {
                { "code", answer["code"] }, { "client_id", clientId }, { "client_secret", clientSecret },
                { "redirect_uri", redirect }, { "grant_type", "authorization_code" }, { "code_verifier", verifier },
            });
            string refresh = Str(token, "refresh_token");
            if (refresh.Length == 0) return "Google neposlal obnovovací token. Skús to znova.";
            var c = new Creds { ClientId = clientId, ClientSecret = clientSecret, RefreshToken = refresh, Email = EmailFrom(Str(token, "id_token")) };
            Save(c);
            lock (gate)
            {
                accessToken = Str(token, "access_token");
                accessUntil = DateTime.UtcNow.AddSeconds(Num(token, "expires_in", 3600) - 60);
            }
            return null;
        }
        catch (WebException ex) { return "Google odmietol prihlásenie: " + ErrorText(ex); }
        catch (Exception ex) { Store.Log("google sign-in: " + ex); return "Prihlásenie sa nepodarilo: " + ex.Message; }
        finally { listener.Stop(); }
    }

    // The e-mail in the ID token (it came straight from Google over HTTPS, so no signature check is needed here).
    static string EmailFrom(string idToken)
    {
        try
        {
            var part = idToken.Split('.')[1].Replace('-', '+').Replace('_', '/');
            part = part.PadRight(part.Length + (4 - part.Length % 4) % 4, '=');
            var d = new JavaScriptSerializer().DeserializeObject(Encoding.UTF8.GetString(Convert.FromBase64String(part))) as Dictionary<string, object>;
            return Str(d, "email");
        }
        catch (Exception) { return ""; }
    }

    // ---------------------------------------------------------------- API calls (any thread)

    public class SignInExpired : Exception { public SignInExpired() : base("Prihlásenie do Google vypršalo.") { } }
    public class BadClient : Exception { public BadClient() : base("Google odmietol Client ID alebo Client secret (klient bol zmazaný alebo mu bol zmenený secret).") { } }

    static string AccessToken()
    {
        lock (gate)
        {
            if (accessToken != null && DateTime.UtcNow < accessUntil) return accessToken;
        }
        var c = Load();
        if (string.IsNullOrEmpty(c.RefreshToken)) throw new SignInExpired();
        Dictionary<string, object> t;
        try
        {
            t = PostForm(TokenUrl, new Dictionary<string, string>
            {
                { "client_id", c.ClientId }, { "client_secret", c.ClientSecret }, { "refresh_token", c.RefreshToken }, { "grant_type", "refresh_token" },
            });
        }
        catch (WebException ex)
        {
            string why = ErrorText(ex);
            if (why.Contains("invalid_grant")) throw new SignInExpired();
            // The OAuth client itself is refused: deleted, its secret reset, or the ID/secret mistyped.
            if (why.Contains("invalid_client") || why.Contains("unauthorized_client")) throw new BadClient();
            throw;
        }
        lock (gate)
        {
            accessToken = Str(t, "access_token");
            accessUntil = DateTime.UtcNow.AddSeconds(Num(t, "expires_in", 3600) - 60);
            return accessToken;
        }
    }

    public static object Call(string method, string url, string json)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        for (int attempt = 0; ; attempt++)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Method = method;
            req.UserAgent = "Ostrov";
            req.Timeout = 15000;
            req.ReadWriteTimeout = 15000;
            req.Headers["Authorization"] = "Bearer " + AccessToken();
            if (json != null)
            {
                byte[] body = Encoding.UTF8.GetBytes(json);
                req.ContentType = "application/json";
                req.ContentLength = body.Length;
                using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
            }
            try
            {
                using (var res = (HttpWebResponse)req.GetResponse())
                using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
                {
                    string text = r.ReadToEnd();
                    return text.Length == 0 ? null : new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text);
                }
            }
            catch (WebException ex)
            {
                var res = ex.Response as HttpWebResponse;
                if (res != null && res.StatusCode == HttpStatusCode.Unauthorized && attempt == 0) { lock (gate) accessToken = null; continue; }
                throw;
            }
        }
    }

    public static object Get(string url) { return Call("GET", url, null); }

    static Dictionary<string, object> PostForm(string url, Dictionary<string, string> form)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
        var req = (HttpWebRequest)WebRequest.Create(url);
        req.Method = "POST";
        req.UserAgent = "Ostrov";
        req.Timeout = 15000;
        req.ContentType = "application/x-www-form-urlencoded";
        byte[] body = Encoding.ASCII.GetBytes(string.Join("&", form.Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value ?? ""))));
        req.ContentLength = body.Length;
        using (var s = req.GetRequestStream()) s.Write(body, 0, body.Length);
        using (var res = (HttpWebResponse)req.GetResponse())
        using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
        {
            string text = r.ReadToEnd();
            return text.Length == 0 ? new Dictionary<string, object>() : new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
        }
    }

    // Google's error body ("invalid_grant", "access_denied"...), or the HTTP status.
    // The body can be read only once, so it is kept on the exception for the next caller.
    public static string ErrorText(WebException ex)
    {
        if (ex.Data.Contains("ostrov.body")) return (string)ex.Data["ostrov.body"];
        string result;
        try
        {
            var res = ex.Response as HttpWebResponse;
            if (res == null) return ex.Message;
            using (var r = new StreamReader(res.GetResponseStream(), Encoding.UTF8))
            {
                string text = r.ReadToEnd();
                result = "HTTP " + (int)res.StatusCode + " " + (text.Length > 300 ? text.Substring(0, 300) : text);
            }
        }
        catch (Exception) { result = ex.Message; }
        ex.Data["ostrov.body"] = result;
        return result;
    }

    // ---------------------------------------------------------------- small helpers

    static byte[] RandomBytes(int n) { var b = new byte[n]; using (var r = RandomNumberGenerator.Create()) r.GetBytes(b); return b; }
    static string Base64Url(byte[] b) { return Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

    static Dictionary<string, string> ParseQuery(string q)
    {
        var d = new Dictionary<string, string>();
        foreach (var pair in q.Split('&'))
        {
            int eq = pair.IndexOf('=');
            if (eq <= 0) continue;
            d[Uri.UnescapeDataString(pair.Substring(0, eq))] = Uri.UnescapeDataString(pair.Substring(eq + 1).Replace('+', ' '));
        }
        return d;
    }

    public static string Str(Dictionary<string, object> d, string key)
    {
        object v;
        return d != null && d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
    }

    static int Num(Dictionary<string, object> d, string key, int fallback)
    {
        int n;
        return int.TryParse(Str(d, key), out n) ? n : fallback;
    }
}
