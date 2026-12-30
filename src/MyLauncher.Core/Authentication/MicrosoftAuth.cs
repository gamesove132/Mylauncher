using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;

namespace MyLauncher.Authentication
{
    /// <summary>OAuth 2.0 + PKCE у браузері, далі Xbox Live, XSTS та Minecraft Services. Пароль лаунчер не бачить.</summary>
    public class MicrosoftAuth
    {
        public const int Port = 28562;
        public static readonly string Redirect = "http://localhost:" + Port + "/callback";
        const string Scope = "XboxLive.signin offline_access";
        const string Authorize = "https://login.microsoftonline.com/consumers/oauth2/v2.0/authorize";
        const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";

        readonly IHttp http;
        readonly AccountStore store;
        public MicrosoftAuth(IHttp http, AccountStore store) { this.http = http; this.store = store; }

        static string Random(int bytes)
        {
            var data = new byte[bytes];
            using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(data);
            return Base64Url(data);
        }

        static string Base64Url(byte[] data) { return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_'); }

        static string Form(IDictionary<string, string> values)
        {
            return string.Join("&", values.Select(kv => Uri.EscapeDataString(kv.Key) + "=" + Uri.EscapeDataString(kv.Value)));
        }

        public static string LoginUrl(string clientId, string state, string verifier)
        {
            string challenge;
            using (var sha = SHA256.Create()) challenge = Base64Url(sha.ComputeHash(Encoding.ASCII.GetBytes(verifier)));
            return Authorize + "?" + Form(new Dictionary<string, string>
            {
                { "client_id", clientId }, { "response_type", "code" }, { "redirect_uri", Redirect }, { "response_mode", "query" },
                { "scope", Scope }, { "state", state }, { "code_challenge", challenge }, { "code_challenge_method", "S256" },
            });
        }

        static string WaitForCode(string url, string state, CancellationToken cancel)
        {
            var listener = new HttpListener();
            listener.Prefixes.Add("http://localhost:" + Port + "/");
            try { listener.Start(); }
            catch (HttpListenerException e) { throw new AuthException("other", "port " + Port + ": " + e.Message); }
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                var end = DateTime.UtcNow.AddMinutes(5);
                var pending = listener.BeginGetContext(null, null);
                while (DateTime.UtcNow < end && !cancel.IsCancellationRequested)
                {
                    if (!pending.AsyncWaitHandle.WaitOne(300)) continue;
                    var context = listener.EndGetContext(pending);
                    var query = context.Request.QueryString;
                    var page = Encoding.UTF8.GetBytes("<h2>MyLauncher</h2><p>OK. You can close this tab.</p>");
                    context.Response.ContentType = "text/html; charset=utf-8";
                    context.Response.OutputStream.Write(page, 0, page.Length);
                    context.Response.Close();
                    // чужий або підроблений state не приймаємо
                    if (context.Request.Url.AbsolutePath == "/callback" && query["state"] == state)
                    {
                        if (query["code"] != null) return query["code"];
                        throw new AuthException("cancelled", query["error"] ?? "");
                    }
                    pending = listener.BeginGetContext(null, null);
                }
                throw new AuthException("cancelled");
            }
            finally { listener.Close(); }
        }

        JObj Token(Dictionary<string, string> form)
        {
            var r = http.Send("POST", TokenUrl, Encoding.UTF8.GetBytes(Form(form)), "application/x-www-form-urlencoded", null, 30);
            var json = r.TryJson() ?? new JObj();
            if (json.Str("access_token").Length == 0)
                throw new AuthException(json.Str("error") == "invalid_grant" ? "expired" : "other", json.Str("error_description", "HTTP " + r.Status));
            return json;
        }

        JObj Post(string url, JObj payload, string step)
        {
            var r = http.PostJson(url, payload, new Dictionary<string, string> { { "Accept", "application/json" } });
            var json = r.TryJson() ?? new JObj();
            if (!r.Ok)
            {
                if (step == "xsts" && json.Long("XErr") != 0) throw new AuthException("no_game", "XErr " + json.Long("XErr"));
                if (step == "minecraft") throw new AuthException("not_permitted");
                throw new AuthException("other", step + ": HTTP " + r.Status);
            }
            return json;
        }

        Account Complete(JObj token, bool activate)
        {
            var xbl = Post("https://user.auth.xboxlive.com/user/authenticate", JObj.Of(
                "Properties", JObj.Of("AuthMethod", "RPS", "SiteName", "user.auth.xboxlive.com", "RpsTicket", "d=" + token.Str("access_token")),
                "RelyingParty", "http://auth.xboxlive.com", "TokenType", "JWT"), "xbl");
            var hash = xbl.Obj("DisplayClaims").Objs("xui").First().Str("uhs");
            var xsts = Post("https://xsts.auth.xboxlive.com/xsts/authorize", JObj.Of(
                "Properties", JObj.Of("SandboxId", "RETAIL", "UserTokens", new List<object> { xbl.Str("Token") }),
                "RelyingParty", "rp://api.minecraftservices.com/", "TokenType", "JWT"), "xsts");
            var mc = Post("https://api.minecraftservices.com/authentication/login_with_xbox",
                JObj.Of("identityToken", "XBL3.0 x=" + hash + ";" + xsts.Str("Token")), "minecraft");
            var access = mc.Str("access_token");
            if (access.Length == 0) throw new AuthException("not_permitted");
            var profile = http.Get("https://api.minecraftservices.com/minecraft/profile", 30, Bearer(access)).TryJson() ?? new JObj();
            if (profile.Str("id").Length == 0) throw new AuthException("no_game");
            return store.Put("microsoft", profile.Str("name"), profile.Str("id"),
                JObj.Of("access", access, "refresh", token.Str("refresh_token")), activate);
        }

        static Dictionary<string, string> Bearer(string token) { return new Dictionary<string, string> { { "Authorization", "Bearer " + token } }; }

        public Account Login(string clientId, CancellationToken cancel)
        {
            if (string.IsNullOrWhiteSpace(clientId)) throw new AuthException("no_client_id");
            var state = Random(16);
            var verifier = Random(64);
            var code = WaitForCode(LoginUrl(clientId.Trim(), state, verifier), state, cancel);
            return Complete(Token(new Dictionary<string, string>
            {
                { "client_id", clientId.Trim() }, { "scope", Scope }, { "code", code }, { "redirect_uri", Redirect },
                { "grant_type", "authorization_code" }, { "code_verifier", verifier },
            }), true);
        }

        /// <summary>Оновлює сесію й повертає токен Minecraft.</summary>
        public string Session(Account account, string clientId)
        {
            var secret = store.Secret(account);
            if (secret.Str("refresh").Length == 0 || string.IsNullOrWhiteSpace(clientId)) throw new AuthException("expired");
            var token = Token(new Dictionary<string, string>
            {
                { "client_id", clientId.Trim() }, { "scope", Scope }, { "refresh_token", secret.Str("refresh") }, { "grant_type", "refresh_token" },
            });
            var updated = Complete(token, store.Active == account.Key);
            return store.Secret(updated).Str("access");
        }

        public void UploadSkin(string token, string png, string model)
        {
            var boundary = "----MyLauncher" + Guid.NewGuid().ToString("N");
            var body = new MemoryStream();
            Action<string> text = s => { var b = Encoding.UTF8.GetBytes(s); body.Write(b, 0, b.Length); };
            text("--" + boundary + "\r\nContent-Disposition: form-data; name=\"variant\"\r\n\r\n" + (model == "slim" ? "slim" : "classic") + "\r\n");
            text("--" + boundary + "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"skin.png\"\r\nContent-Type: image/png\r\n\r\n");
            var data = File.ReadAllBytes(png);
            body.Write(data, 0, data.Length);
            text("\r\n--" + boundary + "--\r\n");
            var r = http.Send("POST", "https://api.minecraftservices.com/minecraft/profile/skins", body.ToArray(),
                "multipart/form-data; boundary=" + boundary, Bearer(token), 30);
            if (!r.Ok) throw new AuthException("other", "HTTP " + r.Status);
        }
    }
}
