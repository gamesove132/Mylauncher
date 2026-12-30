using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MyLauncher.Core;

namespace MyLauncher.Authentication
{
    public class AuthException : Exception
    {
        /// <summary>2fa, credentials, cancelled, no_client_id, not_permitted, no_game, expired, other</summary>
        public readonly string Code, Detail;
        public AuthException(string code, string detail = "") : base(detail.Length > 0 ? detail : code) { Code = code; Detail = detail; }
    }

    public class Account
    {
        public string Key, Type, Name, Uuid, Secret = "", Source = "";
    }

    public class AccountStore
    {
        readonly string path;
        readonly ISecretProtector protector;
        readonly Dictionary<string, JObj> session = new Dictionary<string, JObj>();
        public List<Account> Accounts = new List<Account>();
        public string Active = ""; // "" = офлайн-профіль за нікнеймом

        public AccountStore(string gameDir, ISecretProtector protector)
        {
            path = Path.Combine(gameDir, "accounts.json");
            this.protector = protector;
            try
            {
                var data = Json.ReadFile(path);
                Accounts = data.Objs("accounts").Select(a => new Account
                {
                    Key = a.Str("key"), Type = a.Str("type"), Name = a.Str("name"), Uuid = a.Str("uuid"), Secret = a.Str("secret"), Source = a.Str("source")
                }).ToList();
                Active = data.Str("active");
            }
            catch (IOException) { }
            catch (FormatException) { }
            catch (UnauthorizedAccessException) { }
        }

        public static bool ValidNick(string name)
        {
            return name != null && name.Length >= 3 && name.Length <= 16 && name.All(c => c == '_' || (c < 128 && char.IsLetterOrDigit(c)));
        }

        /// <summary>Той самий UUID v3 від "OfflinePlayer:нік", що й у ванільному сервері.</summary>
        public static string OfflineUuid(string name)
        {
            byte[] d;
            using (var md5 = MD5.Create()) d = md5.ComputeHash(Encoding.UTF8.GetBytes("OfflinePlayer:" + name));
            d[6] = (byte)((d[6] & 0x0F) | 0x30);
            d[8] = (byte)((d[8] & 0x3F) | 0x80);
            var hex = BitConverter.ToString(d).Replace("-", "").ToLowerInvariant();
            return hex.Substring(0, 8) + "-" + hex.Substring(8, 4) + "-" + hex.Substring(12, 4) + "-" + hex.Substring(16, 4) + "-" + hex.Substring(20);
        }

        /// <summary>Яку модель рук гра до 1.19 показує офлайн-ніку.</summary>
        public static string SkinModelForNick(string name)
        {
            var hex = OfflineUuid(name).Replace("-", "");
            uint x = 0;
            for (int i = 0; i < 4; i++) x ^= Convert.ToUInt32(hex.Substring(i * 8, 8), 16);
            return (x & 1) != 0 ? "slim" : "classic";
        }

        public void Save()
        {
            Files.WriteText(path, Json.Write(JObj.Of("active", Active, "accounts",
                Accounts.Select(a => JObj.Of("key", a.Key, "type", a.Type, "name", a.Name, "uuid", a.Uuid, "secret", a.Secret, "source", a.Source)).ToList())));
        }

        public Account Get(string key = null)
        {
            var k = key ?? Active;
            lock (session) return Accounts.FirstOrDefault(a => a.Key == k);
        }

        public Account Put(string type, string name, string uuid, JObj secret, bool activate = true)
        {
            lock (session)
            {
                var account = new Account { Key = type + ":" + uuid, Type = type, Name = name, Uuid = uuid, Secret = protector.Seal(secret) };
                session[account.Key] = secret;
                Accounts = Accounts.Where(a => a.Key != account.Key).Concat(new[] { account }).ToList();
                if (activate) Active = account.Key;
                Save();
                return account;
            }
        }

        /// <returns>true, якщо створено новий (дублікатів не буває)</returns>
        public bool AddOffline(string name, string source, bool activate)
        {
            var key = "offline:" + name.ToLowerInvariant();
            bool created = Get(key) == null;
            if (created) Accounts.Add(new Account { Key = key, Type = "offline", Name = name, Uuid = OfflineUuid(name), Source = source });
            if (activate) Active = key;
            if (created || activate) Save();
            return created;
        }

        public JObj Secret(Account account)
        {
            lock (session)
            {
                JObj secret;
                return session.TryGetValue(account.Key, out secret) ? secret : protector.Unseal(account.Secret);
            }
        }

        public void Remove(string key)
        {
            lock (session)
            {
                Accounts = Accounts.Where(a => a.Key != key).ToList();
                session.Remove(key);
                if (Active == key) Active = "";
                Save();
            }
        }
    }
}
