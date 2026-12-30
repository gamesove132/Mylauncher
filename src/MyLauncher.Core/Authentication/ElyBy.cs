using System;
using System.IO;
using MyLauncher.Core;
using MyLauncher.Downloads;

namespace MyLauncher.Authentication
{
    public class SkinDownload
    {
        public byte[] Png;
        public string Model;
    }

    /// <summary>Ely.by за docs.ely.by; у грі - authlib-injector із перевіркою SHA-256.</summary>
    public class ElyBy
    {
        public const string SkinPage = "https://ely.by/skins";
        const string Auth = "https://authserver.ely.by/auth/";
        const string Skins = "https://skinsystem.ely.by/textures/";
        const string InjectorMeta = "https://authlib-injector.yushi.moe/artifact/latest.json";

        readonly IHttp http;
        readonly AccountStore store;
        public ElyBy(IHttp http, AccountStore store) { this.http = http; this.store = store; }

        JObj Call(string endpoint, JObj payload)
        {
            var r = http.PostJson(Auth + endpoint, payload, null, 20);
            if (r.Status != 200)
            {
                var json = r.TryJson();
                var message = json != null ? json.Str("errorMessage") : "HTTP " + r.Status;
                var low = message.ToLowerInvariant();
                if (low.Contains("two factor")) throw new AuthException("2fa", message);
                if (low.Contains("credentials")) throw new AuthException("credentials", message);
                throw new AuthException("other", message);
            }
            return r.TryJson() ?? new JObj();
        }

        public Account Login(string login, string password, string totp)
        {
            var client = Guid.NewGuid().ToString("N");
            var data = Call("authenticate", JObj.Of("username", login, "password", string.IsNullOrEmpty(totp) ? password : password + ":" + totp,
                "clientToken", client, "requestUser", true));
            var profile = data.Obj("selectedProfile");
            if (profile == null) throw new AuthException("no_game");
            return store.Put("ely", profile.Str("name"), profile.Str("id"), JObj.Of("access", data.Str("accessToken"), "client", data.Str("clientToken", client)));
        }

        public string Session(Account account)
        {
            var secret = store.Secret(account);
            if (secret.Str("access").Length == 0) throw new AuthException("expired");
            if (http.PostJson(Auth + "validate", JObj.Of("accessToken", secret.Str("access")), null, 20).Status == 200) return secret.Str("access");
            JObj data;
            try { data = Call("refresh", JObj.Of("accessToken", secret.Str("access"), "clientToken", secret.Str("client"))); }
            catch (AuthException e) { throw new AuthException("expired", e.Detail); }
            store.Put("ely", account.Name, account.Uuid, JObj.Of("access", data.Str("accessToken"), "client", secret.Str("client")));
            return data.Str("accessToken");
        }

        public void Logout(Account account)
        {
            var secret = store.Secret(account);
            store.Remove(account.Key); // локальний вихід відбувається навіть без мережі
            if (secret.Str("access").Length == 0) return;
            try { Call("invalidate", JObj.Of("accessToken", secret.Str("access"), "clientToken", secret.Str("client"))); }
            catch (AuthException) { }
            catch (IOException) { }
        }

        public SkinDownload Skin(string nick)
        {
            var r = http.Get(Skins + Uri.EscapeDataString(nick), 20);
            if (r.Status == 204) return null;
            if (!r.Ok) throw new NetworkException("HTTP " + r.Status);
            var json = r.TryJson();
            var skin = json == null ? null : json.Obj("SKIN");
            if (skin == null) return null;
            var meta = skin.Obj("metadata");
            return new SkinDownload
            {
                Png = http.GetBytes(skin.Str("url").Replace("http://", "https://"), 20),
                Model = meta != null && meta.Str("model") == "slim" ? "slim" : "classic"
            };
        }

        public string EnsureInjector(string gameDir)
        {
            var jar = Path.Combine(Path.Combine(gameDir, "tools"), "authlib-injector.jar");
            string digest, url;
            try
            {
                var meta = http.GetJson(InjectorMeta);
                digest = meta.Obj("checksums").Str("sha256");
                url = meta.Str("download_url");
            }
            catch (Exception e)
            {
                if (!(e is IOException || e is FormatException || e is NullReferenceException)) throw;
                if (File.Exists(jar)) return jar;
                throw new AuthException("other", "authlib-injector: " + e.Message);
            }
            if (File.Exists(jar) && Files.Sha256(jar) == digest) return jar;
            if (!url.StartsWith("https://")) throw new AuthException("other", "authlib-injector: insecure URL");
            var data = http.GetBytes(url, 60);
            if (Files.Sha256(data) != digest) throw new AuthException("other", "authlib-injector: SHA-256 mismatch");
            Files.WriteAtomic(jar, data);
            return jar;
        }
    }
}
