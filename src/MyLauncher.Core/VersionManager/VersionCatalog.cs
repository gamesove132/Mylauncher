using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using MyLauncher.Core;
using MyLauncher.Downloads;

namespace MyLauncher.Versions
{
    public class VersionEntry
    {
        public string Id, Type, Url, Sha1;
    }

    public class VersionNotFoundException : Exception
    {
        public VersionNotFoundException(string id) : base("Версію не знайдено: " + id) { }
    }

    public class VersionCatalog
    {
        public const string ManifestUrl = "https://launchermeta.mojang.com/mc/game/version_manifest_v2.json";
        public static readonly string[] Loaders = { "forge", "fabric", "neoforge", "quilt" };
        public static readonly string[] Categories = { "all", "installed", "release", "snapshot", "forge", "fabric", "neoforge", "quilt", "old" };
        public static readonly string[] LightVersions = { "1.12.2", "1.8.9", "1.16.5", "1.7.10" };
        static readonly Regex SafeId = new Regex(@"^[\w.+\- ]{1,100}$");

        readonly IHttp http;
        List<VersionEntry> manifest;
        public readonly Dictionary<string, string> Types = new Dictionary<string, string>();

        public VersionCatalog(IHttp http) { this.http = http; }

        public static bool IsSafeId(string id) { return id != null && SafeId.IsMatch(id) && id.Trim('.', ' ').Length > 0; }

        public static string JsonPath(string gameDir, string id)
        {
            if (!IsSafeId(id)) throw new VersionNotFoundException(id);
            return Path.Combine(Path.Combine(Path.Combine(gameDir, "versions"), id), id + ".json");
        }

        public static bool IsInstalled(string gameDir, string id) { return IsSafeId(id) && File.Exists(JsonPath(gameDir, id)); }

        public IList<VersionEntry> Manifest()
        {
            lock (Types)
            {
                if (manifest == null)
                {
                    manifest = http.GetJson(ManifestUrl).Objs("versions")
                        .Select(v => new VersionEntry { Id = v.Str("id"), Type = v.Str("type"), Url = v.Str("url"), Sha1 = v.Str("sha1", null) })
                        .ToList();
                    foreach (var v in manifest) Types[v.Id] = v.Type;
                }
                return manifest;
            }
        }

        public static List<string> Installed(string gameDir)
        {
            var dir = Path.Combine(gameDir, "versions");
            if (!Directory.Exists(dir)) return new List<string>();
            return Directory.GetDirectories(dir).Select(Path.GetFileName).Where(id => IsInstalled(gameDir, id)).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }

        /// <summary>Встановлені локально (спершу) та список Mojang. Без інтернету - лише встановлені.</summary>
        public List<string> Fetch(string gameDir, bool snapshots)
        {
            var ids = new List<string>();
            try { ids.AddRange(Manifest().Where(v => snapshots || v.Type != "snapshot").Select(v => v.Id)); }
            catch (IOException) { }
            catch (FormatException) { }
            var seen = new HashSet<string>(ids);
            foreach (var id in Installed(gameDir)) if (seen.Add(id)) ids.Insert(0, id);
            return ids;
        }

        /// <summary>JSON версії з диска або від Mojang (із збереженням).</summary>
        public JObj LoadRaw(string gameDir, string id, bool download = true)
        {
            var path = JsonPath(gameDir, id);
            if (File.Exists(path))
            {
                try { return Json.ReadFile(path); }
                catch (FormatException)
                {
                    if (!download || !Manifest().Any(v => v.Id == id)) throw;
                    File.Delete(path); // пошкоджений офіційний JSON завантажимо знову
                }
            }
            if (!download) throw new VersionNotFoundException(id);
            var entry = Manifest().FirstOrDefault(v => v.Id == id);
            if (entry == null) throw new VersionNotFoundException(id);
            new Downloader(http).Ensure(new DownloadItem { Url = entry.Url, Path = path, Sha1 = entry.Sha1 }, true);
            return Json.ReadFile(path);
        }

        /// <summary>JSON версії разом з inheritsFrom.</summary>
        public JObj Load(string gameDir, string id, bool download = true, int depth = 0)
        {
            var data = LoadRaw(gameDir, id, download);
            var parent = data.Str("inheritsFrom", null);
            if (parent == null || depth > 4) return data;
            return Inherit(data, Load(gameDir, parent, download, depth + 1));
        }

        static string LibraryKey(JObj lib)
        {
            var parts = lib.Str("name").Split(':');
            // класифікатор (natives-windows тощо) - окрема бібліотека
            return parts.Length > 3 ? parts[0] + ":" + parts[1] + ":" + parts[3] : parts.Length > 1 ? parts[0] + ":" + parts[1] : lib.Str("name");
        }

        public static JObj Inherit(JObj child, JObj parent)
        {
            var result = new JObj();
            foreach (var kv in parent) result[kv.Key] = kv.Value;
            var libs = new List<object>(child.Arr("libraries"));
            var have = new HashSet<string>(child.Objs("libraries").Select(LibraryKey));
            libs.AddRange(parent.Objs("libraries").Where(l => !have.Contains(LibraryKey(l))).Cast<object>());
            result["libraries"] = libs;
            foreach (var kv in child)
            {
                if (kv.Key == "libraries") continue;
                var list = kv.Value as List<object>;
                var obj = kv.Value as JObj;
                if (list != null && result.Get(kv.Key) is List<object>)
                    result[kv.Key] = list.Concat((List<object>)result[kv.Key]).ToList();
                else if (obj != null && result.Obj(kv.Key) != null)
                {
                    var merged = new JObj();
                    foreach (var p in result.Obj(kv.Key)) merged[p.Key] = p.Value;
                    foreach (var p in obj)
                    {
                        var add = p.Value as List<object>;
                        if (add != null) merged[p.Key] = merged.Arr(p.Key).Concat(add).ToList();
                        else merged[p.Key] = p.Value;
                    }
                    result[kv.Key] = merged;
                }
                else result[kv.Key] = kv.Value;
            }
            return result;
        }

        public static string Kind(string id, IDictionary<string, string> types = null)
        {
            var low = (id ?? "").ToLowerInvariant();
            foreach (var key in new[] { "neoforge", "fabric", "quilt", "forge" })
                if (low.Contains(key)) return key;
            string kind = null;
            if (types != null && id != null) types.TryGetValue(id, out kind);
            if (kind == "old_beta" || kind == "old_alpha") return "old";
            if (kind == "release" || kind == "snapshot") return kind;
            return Regex.IsMatch(id ?? "", @"^\d+\.\d+(\.\d+)?$") ? "release" : "snapshot";
        }

        /// <summary>Ванільна версія, на якій побудовано профіль.</summary>
        public static string BaseVersion(string id, string gameDir)
        {
            try
            {
                var parent = Json.ReadFile(JsonPath(gameDir, id)).Str("inheritsFrom", null);
                if (parent != null) return parent;
            }
            catch (IOException) { }
            catch (FormatException) { }
            catch (VersionNotFoundException) { }
            if (id.StartsWith("fabric-loader-") || id.StartsWith("quilt-loader-"))
            {
                var parts = id.Split(new[] { '-' }, 4);
                return parts[parts.Length - 1];
            }
            int forge = id.IndexOf("-forge-", StringComparison.Ordinal);
            if (forge > 0) return id.Substring(0, forge);
            var m = Regex.Match(id, @"^neoforge-(\d+)\.(\d+)(?:\.(\d+))?");
            if (m.Success) return NeoForgeMinecraft(m.Value.Substring("neoforge-".Length));
            return id;
        }

        /// <summary>"21.1.77" -> "1.21.1"; "26.1.0.5" -> "26.1".</summary>
        public static string NeoForgeMinecraft(string neo)
        {
            var p = neo.Split('.', '-', '+');
            int a, b = 0, c = 0;
            if (!int.TryParse(p[0], out a)) return neo;
            if (p.Length > 1) int.TryParse(p[1], out b);
            if (p.Length > 2) int.TryParse(p[2], out c);
            if (a >= 26) return a + "." + b + (c != 0 ? "." + c : "");
            return b != 0 ? "1." + a + "." + b : "1." + a;
        }

        /// <summary>(major, minor, patch) із назви збірки або null.</summary>
        public static int[] McNumbers(string id)
        {
            var text = (id ?? "").Trim();
            var week = Regex.Match(text, @"^(\d{2})w\d{2}[a-z]$");
            if (week.Success) return new[] { int.Parse(week.Groups[1].Value), 0, 0 };
            foreach (Match m in Regex.Matches(text, @"\d+\.\d+(\.\d+)?"))
            {
                var p = m.Value.Split('.').Select(x => { int n; int.TryParse(x, out n); return n; }).ToList();
                if (p[0] == 1 || p[0] >= 26) { p.Add(0); return new[] { p[0], p[1], p[2] }; }
            }
            return null;
        }

        /// <summary>Вимогливі версії: 1.21.11 ... 26.4.x включно.</summary>
        public static bool IsHeavy(string id)
        {
            var v = McNumbers(id);
            if (v == null) return false;
            long n = v[0] * 1000000L + v[1] * 1000 + v[2];
            return n >= 1021011 && (v[0] < 26 || (v[0] == 26 && v[1] <= 4));
        }

        /// <summary>Формат ресурспака: з jar гри, інакше за таблицею.</summary>
        public static int PackFormat(string id, string gameDir)
        {
            var baseId = BaseVersion(id, gameDir);
            try
            {
                var jar = Path.Combine(Path.Combine(Path.Combine(gameDir, "versions"), baseId), baseId + ".jar");
                using (var zip = ZipFile.OpenRead(jar))
                {
                    var entry = zip.GetEntry("version.json");
                    if (entry != null)
                        using (var reader = new StreamReader(entry.Open()))
                        {
                            var pv = Json.ParseObject(reader.ReadToEnd()).Get("pack_version");
                            if (pv is long) return (int)(long)pv;
                            var o = pv as JObj;
                            if (o != null)
                            {
                                long value = o.Long("resource_major", o.Long("resource", -1));
                                if (value > 0) return (int)value;
                            }
                        }
                }
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (FormatException) { }
            return PackFormatTable(MinorVersion(baseId), PatchVersion(baseId));
        }

        public static int MinorVersion(string baseId)
        {
            var m = Regex.Match(baseId, @"^1\.(\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : 99;
        }

        public static int PatchVersion(string baseId)
        {
            var m = Regex.Match(baseId, @"^1\.\d+\.(\d+)");
            return m.Success ? int.Parse(m.Groups[1].Value) : 0;
        }

        public static int PackFormatTable(int minor, int patch)
        {
            if (minor <= 8) return 1;
            if (minor <= 10) return 2;
            if (minor <= 12) return 3;
            if (minor <= 14) return 4;
            if (minor == 15) return 5;
            if (minor == 16) return patch >= 2 ? 6 : 5;
            if (minor == 17) return 7;
            if (minor == 18) return 8;
            if (minor == 19) return patch >= 4 ? 13 : patch == 3 ? 12 : 9;
            if (minor == 20) return patch <= 1 ? 15 : patch == 2 ? 18 : patch <= 4 ? 22 : 32;
            return 34;
        }
    }
}
