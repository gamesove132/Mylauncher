using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Launch;

namespace MyLauncher.Friends
{
    public class FriendsException : Exception
    {
        /// <summary>no_server, network, unauthorized, not_found, already, self, rate, limit, bad_name, other</summary>
        public readonly string Code, Detail;
        public FriendsException(string code, string detail = "") : base(detail.Length > 0 ? detail : code) { Code = code; Detail = detail; }
    }

    /// <summary>Клієнт серверів server/presence_server.py та Supabase (server/supabase/schema.sql).</summary>
    public class FriendsClient
    {
        /// <summary>Адреса сервера й публічний ключ за замовчуванням (задаються перед збіркою).</summary>
        public const string DefaultServer = "", DefaultKey = "";

        readonly string path;
        readonly IHttp http;
        readonly ISecretProtector protector;
        string token;
        JObj syncCache;
        readonly Stopwatch syncAge = new Stopwatch();

        public string Server = DefaultServer, Key = DefaultKey, Id = "", Code = "", Name = "";
        public bool ShareServer = true, EnabledFlag;

        public FriendsClient(string gameDir, IHttp http, ISecretProtector protector)
        {
            path = Path.Combine(gameDir, "friends.json");
            this.http = http;
            this.protector = protector;
            var saved = new JObj();
            try { saved = Json.ReadFile(path); }
            catch (IOException) { }
            catch (FormatException) { }
            catch (UnauthorizedAccessException) { }
            Server = saved.Str("server", Server);
            Key = saved.Str("key", Key);
            Id = saved.Str("id");
            Code = saved.Str("code");
            Name = saved.Str("name");
            ShareServer = saved.Bool("share_server", true);
            EnabledFlag = saved.Bool("enabled");
            token = saved.Str("token");
            if (token.Length == 0) token = protector.Unseal(saved.Str("sealed")).Str("t");
        }

        public bool Registered { get { return token.Length > 0 && Server.Length > 0; } }
        public bool Enabled { get { return Registered && EnabledFlag; } }

        public void Save()
        {
            var sealedToken = token.Length > 0 ? protector.Seal(JObj.Of("t", token)) : "";
            Files.WriteText(path, Json.Write(JObj.Of("server", Server, "key", Key, "id", Id, "code", Code, "name", Name,
                "share_server", ShareServer, "enabled", EnabledFlag, "sealed", sealedToken, "token", sealedToken.Length > 0 ? "" : token)));
        }

        public static string NormalizeUrl(string url)
        {
            url = (url ?? "").Trim().TrimEnd('/');
            return url.Length > 0 && !url.Contains("://") ? "https://" + url : url;
        }

        /// <summary>Для Supabase ключ можна дописати через #.</summary>
        public void SetServer(string value)
        {
            var parts = (value ?? "").Split(new[] { '#' }, 2);
            var url = NormalizeUrl(parts[0]);
            var key = parts.Length > 1 ? parts[1].Trim() : "";
            if (key.Length == 0 && url.Length > 0 && url == NormalizeUrl(DefaultServer)) key = DefaultKey;
            if (url != Server || key != Key)
            {
                Server = url;
                Key = key;
                Reset();
            }
            Save();
        }

        void Reset()
        {
            Id = Code = token = "";
            EnabledFlag = false;
            syncCache = null;
        }

        public void Forget() { Reset(); Save(); }

        static readonly Dictionary<string, string> Rpc = new Dictionary<string, string>
        {
            { "/v1/register", "ml_register" }, { "/v1/presence", "ml_sync" }, { "/v1/friends/request", "ml_request" },
            { "/v1/friends/accept", "ml_accept" }, { "/v1/friends/decline", "ml_decline" }, { "/v1/friends/remove", "ml_remove" },
            { "/v1/delete", "ml_delete" }, { "/v1/friends", "ml_overview" },
        };

        HttpReply Request(string method, string url, JObj body, Dictionary<string, string> headers, int timeout)
        {
            try
            {
                return method == "POST" ? http.PostJson(url, body ?? new JObj(), headers, timeout) : http.Get(url, timeout, headers);
            }
            catch (IOException e) { throw new FriendsException("network", e.Message); }
            catch (UriFormatException e) { throw new FriendsException("network", e.Message); }
        }

        JObj CallRpc(string route, JObj body, int timeout)
        {
            if (route == "/v1/friends" && syncCache != null && syncAge.ElapsedMilliseconds < 10000)
            {
                var cached = syncCache;
                syncCache = null;
                return cached;
            }
            body = body ?? new JObj();
            JObj args;
            if (route == "/v1/register") args = JObj.Of("p_name", body.Str("name"));
            else if (route == "/v1/presence") args = JObj.Of("p_token", token, "p_status", body);
            else if (route == "/v1/friends/request") args = JObj.Of("p_token", token, "p_code", body.Str("code"));
            else if (route == "/v1/delete" || route == "/v1/friends") args = JObj.Of("p_token", token);
            else args = JObj.Of("p_token", token, "p_id", body.Str("id"));
            var r = Request("POST", Server + "/rest/v1/rpc/" + Rpc[route], args, new Dictionary<string, string> { { "apikey", Key } }, timeout);
            var payload = r.TryJson();
            if (r.Status != 200 || payload == null) throw new FriendsException(r.Status == 429 ? "rate" : "other", "HTTP " + r.Status);
            if (payload.Str("error").Length > 0) throw new FriendsException(payload.Str("error"));
            if (route == "/v1/presence")
            {
                syncCache = payload;
                syncAge.Restart();
            }
            return payload;
        }

        JObj Call(string method, string route, JObj body = null, bool auth = true, int timeout = 8)
        {
            if (Server.Length == 0) throw new FriendsException("no_server");
            if (!Server.StartsWith("https://") && !Server.StartsWith("http://localhost") && !Server.StartsWith("http://127.0.0.1"))
                throw new FriendsException("network", "HTTPS");
            if (Key.Length > 0) return CallRpc(route, body, timeout);
            var headers = new Dictionary<string, string>();
            if (auth) headers["Authorization"] = "Bearer " + token;
            var r = Request(method, Server + route, body, headers, timeout);
            var payload = r.TryJson() ?? new JObj();
            if (r.Status == 200) return payload;
            var code = r.Status == 401 ? "unauthorized" : r.Status == 429 ? "rate" : payload.Str("error", "other");
            throw new FriendsException(code, "HTTP " + r.Status);
        }

        public void Register(string name)
        {
            var data = Call("POST", "/v1/register", JObj.Of("name", name), false);
            token = data.Str("token");
            Id = data.Str("id");
            Code = data.Str("code");
            Name = data.Str("name");
            EnabledFlag = true;
            Save();
        }

        public void Heartbeat(JObj status) { Call("POST", "/v1/presence", status); }

        public void Offline()
        {
            try { Call("POST", "/v1/presence", JObj.Of("state", "offline"), true, 2); }
            catch (FriendsException) { }
        }

        public JObj Overview() { return Call("GET", "/v1/friends"); }
        public JObj SendRequest(string code) { return Call("POST", "/v1/friends/request", JObj.Of("code", code)); }
        public void Accept(string id) { Call("POST", "/v1/friends/accept", JObj.Of("id", id)); }
        public void Decline(string id) { Call("POST", "/v1/friends/decline", JObj.Of("id", id)); }
        public void Remove(string id) { Call("POST", "/v1/friends/remove", JObj.Of("id", id)); }
        public void DeleteAccount() { Call("POST", "/v1/delete", new JObj()); Forget(); }
    }

    /// <summary>Що робить гравець, за журналом гри.</summary>
    public class GameState
    {
        static readonly Regex Connect = new Regex(@"Connecting to ([^\s,]+), (\d{1,5})");
        readonly object gate = new object();
        public bool Running;
        public string Where = "menu", Server = "", Version = "";

        public void Start(string version, ServerTarget server)
        {
            lock (gate)
            {
                Running = true;
                Version = version;
                Where = server == null ? "menu" : "server";
                Server = server == null ? "" : server.Host + ":" + server.Port;
            }
        }

        public void Stop() { lock (gate) { Running = false; Where = "menu"; Server = ""; } }

        /// <returns>true, якщо стан змінився</returns>
        public bool Feed(string line)
        {
            lock (gate)
            {
                var before = Where + Server;
                var m = Connect.Match(line);
                if (m.Success) { Where = "server"; Server = m.Groups[1].Value + ":" + m.Groups[2].Value; }
                else if (line.Contains("Starting integrated minecraft server version")) { Where = "world"; Server = ""; }
                else if (Where == "world" && line.Contains("Stopping server")) { Where = "menu"; Server = ""; }
                return before != Where + Server;
            }
        }

        public JObj Payload(bool shareServer)
        {
            lock (gate)
                return Running
                    ? JObj.Of("state", "playing", "where", Where, "version", Version, "server", shareServer && Where == "server" ? Server : "")
                    : JObj.Of("state", "online", "where", "menu", "version", "", "server", "");
        }
    }

    public class JoinChoice
    {
        public string Version;
        public bool Exact;
    }

    public static class FriendLogic
    {
        public static JoinChoice ResolveVersion(string friend, ICollection<string> available, ICollection<string> installed)
        {
            if (string.IsNullOrEmpty(friend)) return null;
            if (installed.Contains(friend) || available.Contains(friend)) return new JoinChoice { Version = friend, Exact = true };
            foreach (Match m in Regex.Matches(friend, @"\d+\.\d+(?:\.\d+)?"))
                if (installed.Contains(m.Value) || available.Contains(m.Value)) return new JoinChoice { Version = m.Value };
            return null;
        }

        /// <returns>текст статусу; level: playing / online / offline</returns>
        public static string Describe(JObj f, long now, out string level)
        {
            if (f.Bool("online"))
            {
                if (f.Str("state") == "playing")
                {
                    level = "playing";
                    var v = f.Str("version");
                    var where = f.Str("where");
                    if (where == "server")
                        return f.Str("server").Length > 0
                            ? I18n.T("Грає {version} · сервер {server}", "version", v, "server", f.Str("server"))
                            : I18n.T("Грає {version} · на сервері", "version", v);
                    return where == "world" ? I18n.T("Грає {version} · у світі", "version", v) : I18n.T("Грає {version} · у меню", "version", v);
                }
                level = "online";
                return I18n.T("У мережі");
            }
            level = "offline";
            long seen = f.Long("last_seen");
            if (seen == 0) return I18n.T("Ще не був у мережі");
            long mins = Math.Max(0, (now - seen) / 60);
            if (mins < 60) return I18n.T("Був у мережі {n} хв тому", "n", Math.Max(1, mins));
            return mins < 1440 ? I18n.T("Був у мережі {n} год тому", "n", mins / 60) : I18n.T("Був у мережі {n} дн тому", "n", mins / 1440);
        }
    }

    /// <summary>Фоновий потік: статус і список друзів кожні 30 секунд.</summary>
    public class PresenceService
    {
        readonly FriendsClient client;
        readonly Func<JObj> status;
        readonly Action<JObj, FriendsException> update;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        volatile bool stop;

        public PresenceService(FriendsClient client, Func<JObj> status, Action<JObj, FriendsException> update)
        {
            this.client = client;
            this.status = status;
            this.update = update;
            new Thread(Loop) { IsBackground = true }.Start();
        }

        public void Stop() { stop = true; wake.Set(); }
        public void Wake() { wake.Set(); }

        void Loop()
        {
            while (!stop)
            {
                try
                {
                    client.Heartbeat(status());
                    var data = client.Overview();
                    if (!stop) update(data, null);
                }
                catch (FriendsException e) { if (!stop) update(null, e); }
                catch (Exception e) { if (!stop) update(null, new FriendsException("other", e.Message)); }
                wake.WaitOne(30000);
            }
        }
    }
}
