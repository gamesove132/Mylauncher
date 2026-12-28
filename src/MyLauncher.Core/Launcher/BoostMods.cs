using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    public class BoostMod
    {
        public string Project, ModId, VersionId, VersionNumber, File, Sha512;
    }

    public class BoostReport
    {
        public readonly List<string> Installed = new List<string>();
        public readonly List<string> Updated = new List<string>();
        public readonly List<string> Kept = new List<string>();
        public readonly List<string> Removed = new List<string>();
        /// <summary>мод -> причина, з якої його не встановлено</summary>
        public readonly List<KeyValuePair<string, string>> Skipped = new List<KeyValuePair<string, string>>();
        public int Total { get { return Installed.Count + Updated.Count + Kept.Count; } }
    }

    /// <summary>
    /// Моди продуктивності з офіційного Modrinth для Fabric, Quilt, Forge та NeoForge. Зберігаються окремо від mods
    /// (boost-mods/завантажувач-версія). Fabric отримує їх параметром запуску; для інших лаунчер копіює їх у mods
    /// перед запуском і прибирає лише ті копії, які створив сам.
    /// </summary>
    public static class BoostMods
    {
        public static readonly string[] Loaders = { "fabric", "quilt", "forge", "neoforge" };
        const string Api = "https://api.modrinth.com/v2/";
        const string Cdn = "https://cdn.modrinth.com/";
        const string FabricApi = "P7dR8mSH";

        /// <summary>Кожен рядок - одна роль; у рядку перший сумісний варіант перемагає.</summary>
        public static string[][] Wanted(string loader)
        {
            var renderer = loader == "forge" ? new[] { "embeddium" } : loader == "neoforge" ? new[] { "sodium", "embeddium" } : new[] { "sodium" };
            var list = new List<string[]> { renderer };
            if (loader != "forge") list.Add(new[] { "lithium" });
            list.AddRange(new[] { new[] { "ferrite-core" }, new[] { "immediatelyfast" }, new[] { "entityculling" }, new[] { "modernfix" } });
            if (loader == "fabric" || loader == "quilt") list.Add(new[] { "ebe" });
            return list.ToArray();
        }

        static readonly Dictionary<string, string> KnownIds = new Dictionary<string, string>
        {
            { "sodium", "sodium" }, { "embeddium", "embeddium" }, { "lithium", "lithium" }, { "ferrite-core", "ferritecore" },
            { "immediatelyfast", "immediatelyfast" }, { "entityculling", "entityculling" }, { "modernfix", "modernfix" },
            { "ebe", "enhancedblockentities" }, { "indium", "indium" },
        };

        static readonly string[][] Conflicts =
        {
            new[] { "sodium", "embeddium", "rubidium", "optifine" },
            new[] { "lithium", "canary", "radium" },
            new[] { "optifine", "immediatelyfast" },
            new[] { "optifine", "indium" },
            new[] { "optifine", "enhancedblockentities" },
        };

        static bool Clashes(string modId, ICollection<string> own)
        {
            return own.Contains(modId) || Conflicts.Any(g => g.Contains(modId) && g.Any(o => o != modId && own.Contains(o)));
        }

        public static string Root(string gameDir) { return Path.Combine(gameDir, "boost-mods"); }
        public static string Folder(string gameDir, string loader, string mc) { return Path.Combine(Root(gameDir), loader + "-" + mc); }
        static string Manifest(string folder) { return Path.Combine(folder, "fps_boost.json"); }
        static string Ledger(string gameDir) { return Path.Combine(Root(gameDir), "synced.json"); }
        static string ModsDir(string gameDir) { return Path.Combine(gameDir, "mods"); }

        /// <summary>Ідентифікатор мода з jar (Fabric, Quilt, Forge, NeoForge); "" якщо не розпізнано.</summary>
        public static string ModId(string jar)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(jar))
                {
                    var text = Entry(zip, "fabric.mod.json");
                    if (text != null) return Json.ParseObject(text).Str("id");
                    text = Entry(zip, "quilt.mod.json");
                    if (text != null) { var q = Json.ParseObject(text).Obj("quilt_loader"); return q == null ? "" : q.Str("id"); }
                    text = Entry(zip, "META-INF/neoforge.mods.toml") ?? Entry(zip, "META-INF/mods.toml");
                    if (text != null)
                    {
                        var block = Regex.Match(text, @"^\s*\[\[mods\]\](.*?)(^\s*\[|\z)", RegexOptions.Multiline | RegexOptions.Singleline);
                        var m = Regex.Match(block.Success ? block.Groups[1].Value : text, "^\\s*modId\\s*=\\s*[\"']([\\w\\-]+)[\"']", RegexOptions.Multiline);
                        return m.Success ? m.Groups[1].Value : "";
                    }
                    text = Entry(zip, "mcmod.info");
                    if (text != null)
                    {
                        var m = Regex.Match(text, "\"modid\"\\s*:\\s*\"([\\w\\-]+)\"");
                        return m.Success ? m.Groups[1].Value : "";
                    }
                    return "";
                }
            }
            catch (IOException) { return ""; }
            catch (InvalidDataException) { return ""; }
            catch (FormatException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }

        static string Entry(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null || entry.Length > 1 << 20) return null;
            using (var reader = new StreamReader(entry.Open())) return reader.ReadToEnd();
        }

        static IEnumerable<string> Jars(string dir)
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jar") : new string[0];
        }

        static string Sha512(string path)
        {
            using (var sha = SHA512.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        static bool SafeJar(string name)
        {
            return !string.IsNullOrEmpty(name) && name == Path.GetFileName(name) && name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
        }

        // ---------------- стан на диску ----------------

        public static List<BoostMod> Installed(string gameDir, string loader, string mc)
        {
            if (!Loaders.Contains(loader) || !VersionCatalog.IsSafeId(mc)) return new List<BoostMod>();
            var folder = Folder(gameDir, loader, mc);
            Recover(folder);
            try
            {
                if (File.Exists(Manifest(folder)))
                    return Json.ReadFile(Manifest(folder)).Objs("mods").Select(o => new BoostMod
                    {
                        Project = o.Str("project"), ModId = o.Str("mod_id"), VersionId = o.Str("version_id"),
                        VersionNumber = o.Str("version_number"), File = o.Str("file"), Sha512 = o.Str("sha512"),
                    }).Where(m => SafeJar(m.File) && File.Exists(Path.Combine(folder, m.File))).ToList();
            }
            catch (FormatException) { return new List<BoostMod>(); }
            // набір від 2.6: boost-mods/версія без опису, лише Fabric
            if (loader != "fabric") return new List<BoostMod>();
            return Jars(Path.Combine(Root(gameDir), mc)).Select(j => new BoostMod
            {
                Project = "", ModId = ModId(j), VersionId = "", VersionNumber = "", File = Path.GetFileName(j), Sha512 = "",
            }).ToList();
        }

        static string FileOf(string gameDir, string loader, string mc, BoostMod m)
        {
            var path = Path.Combine(Folder(gameDir, loader, mc), m.File);
            return File.Exists(path) ? path : Path.Combine(Path.Combine(Root(gameDir), mc), m.File);
        }

        /// <summary>Заміна папки обірвалась посередині: повертаємо попередню.</summary>
        static void Recover(string folder)
        {
            var old = folder + ".old";
            if (!Directory.Exists(folder) && Directory.Exists(old)) Directory.Move(old, folder);
        }

        static HashSet<string> OwnMods(string gameDir, IEnumerable<string> ignore)
        {
            var ours = new HashSet<string>(ignore, StringComparer.OrdinalIgnoreCase);
            var jars = Jars(ModsDir(gameDir)).Where(j => !ours.Contains(Path.GetFileName(j))).ToList();
            var ids = new HashSet<string>(jars.Select(ModId).Where(i => i.Length > 0));
            if (jars.Any(j => Path.GetFileName(j).IndexOf("optifine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              Path.GetFileName(j).IndexOf("optifabric", StringComparison.OrdinalIgnoreCase) >= 0))
                ids.Add("optifine");
            return ids;
        }

        /// <summary>Моди гравця в папці mods (без копій, які зробив лаунчер).</summary>
        public static List<string> UserMods(string gameDir)
        {
            var ours = new HashSet<string>(ReadLedger(gameDir).Keys, StringComparer.OrdinalIgnoreCase);
            return Jars(ModsDir(gameDir)).Select(Path.GetFileName).Where(n => !ours.Contains(n)).OrderBy(n => n).ToList();
        }

        static Dictionary<string, string> ReadLedger(string gameDir)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(Ledger(gameDir)))
                    foreach (var o in Json.ReadFile(Ledger(gameDir)).Objs("files"))
                        if (SafeJar(o.Str("file"))) result[o.Str("file")] = o.Str("sha512");
            }
            catch (FormatException) { }
            return result;
        }

        static void WriteLedger(string gameDir, IDictionary<string, string> files)
        {
            Files.WriteText(Ledger(gameDir), Json.Write(JObj.Of("files", files.Select(f => (object)JObj.Of("file", f.Key, "sha512", f.Value)).ToList())));
        }

        /// <summary>Прибирає з mods лише копії лаунчера, які гравець не змінював.</summary>
        public static void Unsync(string gameDir)
        {
            var ledger = ReadLedger(gameDir);
            if (ledger.Count == 0) return;
            var left = new Dictionary<string, string>();
            foreach (var f in ledger)
            {
                var path = Path.Combine(ModsDir(gameDir), f.Key);
                try
                {
                    if (File.Exists(path) && string.Equals(Sha512(path), f.Value, StringComparison.OrdinalIgnoreCase)) File.Delete(path);
                }
                catch (IOException) { left[f.Key] = f.Value; }
                catch (UnauthorizedAccessException) { left[f.Key] = f.Value; }
            }
            WriteLedger(gameDir, left);
        }

        /// <summary>Готує моди до запуску. Повертає параметри JVM (лише для Fabric).</summary>
        public static List<string> Prepare(string gameDir, string versionId, bool enabled)
        {
            Unsync(gameDir);
            var result = new List<string>();
            var loader = VersionCatalog.Kind(versionId);
            if (!enabled || !Loaders.Contains(loader)) return result;
            var mc = VersionCatalog.BaseVersion(versionId, gameDir);
            var own = OwnMods(gameDir, new string[0]);
            var mods = Installed(gameDir, loader, mc).Where(m => !Clashes(m.ModId, own)).ToList();
            if (mods.Count == 0) return result;
            if (loader == "fabric")
            {
                result.Add("-Dfabric.addMods=" + string.Join(Platform.PathSeparator, mods.Select(m => FileOf(gameDir, loader, mc, m))));
                return result;
            }
            Directory.CreateDirectory(ModsDir(gameDir));
            var ledger = ReadLedger(gameDir);
            var copy = mods.Where(m => !File.Exists(Path.Combine(ModsDir(gameDir), m.File))).ToList();
            foreach (var m in copy) ledger[m.File] = Sha512(FileOf(gameDir, loader, mc, m));
            WriteLedger(gameDir, ledger); // спершу запис, потім файли: після збою копії все одно буде прибрано
            foreach (var m in copy) File.Copy(FileOf(gameDir, loader, mc, m), Path.Combine(ModsDir(gameDir), m.File), false);
            return result;
        }

        /// <summary>Видаляє лише файли, які встановив FPS Boost.</summary>
        public static int Remove(string gameDir, string loader, string mc)
        {
            var mods = Installed(gameDir, loader, mc);
            Unsync(gameDir);
            foreach (var m in mods)
            {
                var path = FileOf(gameDir, loader, mc, m);
                if (File.Exists(path)) File.Delete(path);
            }
            var folder = Folder(gameDir, loader, mc);
            if (File.Exists(Manifest(folder))) File.Delete(Manifest(folder));
            foreach (var dir in new[] { folder, Path.Combine(Root(gameDir), mc) })
                if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir);
            return mods.Count;
        }

        // ---------------- Modrinth ----------------

        class Candidate
        {
            public string Project, ProjectId, VersionId, VersionNumber, File, Url, Sha512;
            public JObj Version;
        }

        static string Query(string value) { return "%5B%22" + Uri.EscapeDataString(value) + "%22%5D"; }

        public static string VersionsUrl(string project, string loader, string mc)
        {
            return Api + "project/" + Uri.EscapeDataString(project) + "/version?loaders=" + Query(loader) + "&game_versions=" + Query(mc);
        }

        static object Ask(IHttp http, string url, CancellationToken cancel)
        {
            for (int attempt = 1; ; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var reply = http.Get(url);
                    if (reply.Status == 404) return null;
                    if (reply.Status == 429)
                    {
                        int seconds;
                        int.TryParse(reply.Header("X-Ratelimit-Reset"), out seconds);
                        throw new RateLimitException("Modrinth", (seconds + 59) / 60);
                    }
                    if (!reply.Ok) throw new NetworkException("HTTP " + reply.Status + ": " + url);
                    return Json.Parse(reply.Text);
                }
                catch (RateLimitException) { throw; }
                catch (NetworkException) { if (attempt >= 3) throw; }
                catch (FormatException e) { throw new NetworkException("Modrinth: " + e.Message, e); }
                if (cancel.WaitHandle.WaitOne(500 * attempt)) cancel.ThrowIfCancellationRequested();
            }
        }

        static bool Fits(JObj v, string loader, string mc)
        {
            var loaders = v.Arr("loaders").OfType<string>().ToList();
            var games = v.Arr("game_versions").OfType<string>().ToList();
            return (loaders.Count == 0 || loaders.Contains(loader)) && (games.Count == 0 || games.Contains(mc));
        }

        static Candidate Read(string project, JObj v)
        {
            var files = v.Objs("files").ToList();
            var file = files.FirstOrDefault(f => f.Bool("primary")) ?? files.FirstOrDefault();
            if (file == null) return null;
            var name = file.Str("filename");
            var url = file.Str("url");
            var hash = file.Obj("hashes") == null ? "" : file.Obj("hashes").Str("sha512");
            // лише jar з офіційного сховища і лише з контрольною сумою
            if (!SafeJar(name) || !url.StartsWith(Cdn, StringComparison.Ordinal) || hash.Length != 128) return null;
            return new Candidate
            {
                Project = project, ProjectId = v.Str("project_id"), VersionId = v.Str("id"), VersionNumber = v.Str("version_number"),
                File = name, Url = url, Sha512 = hash, Version = v,
            };
        }

        /// <summary>Найновіший реліз (або beta, якщо релізу ще нема) саме для цього завантажувача й версії.</summary>
        static Candidate Latest(IHttp http, string project, string loader, string mc, CancellationToken cancel)
        {
            var list = Ask(http, VersionsUrl(project, loader, mc), cancel) as List<object>;
            var versions = (list ?? new List<object>()).OfType<JObj>().Where(v => Fits(v, loader, mc)).ToList(); // від новіших
            var pick = versions.FirstOrDefault(v => v.Str("version_type", "release") == "release")
                    ?? versions.FirstOrDefault(v => v.Str("version_type") == "beta");
            return pick == null ? null : Read(project, pick);
        }

        /// <summary>Мод разом з обов'язковими залежностями; null - якщо чогось для цієї версії немає.</summary>
        static List<Candidate> Closure(IHttp http, string project, string loader, string mc, CancellationToken cancel, out string missing)
        {
            missing = null;
            var root = Latest(http, project, loader, mc, cancel);
            // Quilt уміє запускати Fabric-моди; беремо їх лише коли окремої збірки для Quilt немає
            if (root == null && loader == "quilt") root = Latest(http, project, "fabric", mc, cancel);
            if (root == null) return null;
            var all = new List<Candidate> { root };
            for (int i = 0; i < all.Count && all.Count < 20; i++)
                foreach (var d in all[i].Version.Objs("dependencies"))
                {
                    if (d.Str("dependency_type") != "required") continue;
                    var id = d.Str("project_id");
                    if (id.Length == 0) continue;
                    if (loader == "quilt" && id == FabricApi) id = "qsl";
                    if (all.Any(c => c.ProjectId == id || c.Project == id)) continue;
                    var dep = Latest(http, id, loader, mc, cancel);
                    if (dep == null && loader == "quilt") dep = Latest(http, id == "qsl" ? FabricApi : id, "fabric", mc, cancel);
                    if (dep == null) { missing = id; return null; }
                    all.Add(dep);
                }
            return all;
        }

        static bool Incompatible(Candidate a, Candidate b)
        {
            return a.Version.Objs("dependencies").Any(d => d.Str("dependency_type") == "incompatible" && d.Str("project_id") == b.ProjectId);
        }

        static bool OldSodium(string version) { return Regex.IsMatch(version, @"(^|[^\d.])0\.[0-5]\.\d"); }

        static bool OldEbe(string version)
        {
            var m = Regex.Match(version, @"^v?(\d+(\.\d+)+)");
            return m.Success && Versioning.Compare(m.Groups[1].Value, "0.10.2") < 0;
        }

        /// <summary>Підбирає сумісний набір без дублікатів і конфліктів.</summary>
        static List<Candidate> Resolve(IHttp http, string gameDir, string loader, string mc, BoostReport report, IProgressSink sink, CancellationToken cancel)
        {
            var own = OwnMods(gameDir, ReadLedger(gameDir).Keys);
            var chosen = new List<Candidate>();
            var roles = Wanted(loader);
            for (int i = 0; i < roles.Length; i++)
            {
                var names = string.Join("/", roles[i]);
                sink.Status(I18n.T("Перевіряю сумісність: {mod}", "mod", names));
                var taken = roles[i].FirstOrDefault(p => Clashes(KnownIds[p], own));
                if (taken != null) report.Skipped.Add(new KeyValuePair<string, string>(taken, I18n.T("у папці mods вже є ваш такий самий або несумісний мод")));
                else
                {
                    List<Candidate> closure = null;
                    string missing = null;
                    foreach (var project in roles[i])
                    {
                        closure = Closure(http, project, loader, mc, cancel, out missing);
                        if (closure != null) break;
                    }
                    if (closure == null)
                        report.Skipped.Add(new KeyValuePair<string, string>(names, missing == null
                            ? I18n.T("немає сумісної версії")
                            : I18n.T("немає сумісної залежності {name}", "name", missing)));
                    else if (closure.Any(c => chosen.Any(x => x.ProjectId != c.ProjectId && (Incompatible(c, x) || Incompatible(x, c)))))
                        report.Skipped.Add(new KeyValuePair<string, string>(names, I18n.T("несумісний з іншим модом набору")));
                    else
                        foreach (var c in closure)
                            if (chosen.All(x => x.ProjectId != c.ProjectId && x.File != c.File)) chosen.Add(c);
                }
                sink.Progress((i + 1) * 40.0 / roles.Length);
            }

            // Enhanced Block Entities і Sodium: старим парам потрібен Indium, змішані пари несумісні
            var ebe = chosen.FirstOrDefault(c => c.Project == "ebe");
            var sodium = chosen.FirstOrDefault(c => c.Project == "sodium");
            if (ebe != null && sodium != null)
            {
                if (OldSodium(sodium.VersionNumber))
                {
                    string missing;
                    var indium = own.Contains("indium") ? new List<Candidate>() : Closure(http, "indium", loader, mc, cancel, out missing);
                    if (indium == null) Drop(chosen, ebe, report, I18n.T("немає сумісної залежності {name}", "name", "indium"));
                    else chosen.AddRange(indium.Where(c => chosen.All(x => x.ProjectId != c.ProjectId)));
                }
                else if (OldEbe(ebe.VersionNumber)) Drop(chosen, ebe, report, I18n.T("несумісний з іншим модом набору"));
            }
            return chosen;
        }

        static void Drop(List<Candidate> chosen, Candidate c, BoostReport report, string reason)
        {
            chosen.Remove(c);
            report.Skipped.Add(new KeyValuePair<string, string>(c.Project, reason));
        }

        /// <summary>
        /// Встановлює або оновлює набір. Все завантажується в тимчасову папку й перевіряється за SHA-512;
        /// попередній набір замінюється лише після повного успіху.
        /// </summary>
        public static BoostReport Install(IHttp http, string gameDir, string loader, string mc, IProgressSink sink, CancellationToken cancel)
        {
            var report = new BoostReport();
            if (!Loaders.Contains(loader) || !VersionCatalog.IsSafeId(mc)) return report;
            var before = Installed(gameDir, loader, mc);
            var chosen = Resolve(http, gameDir, loader, mc, report, sink, cancel);
            if (chosen.Count == 0) return report;

            var folder = Folder(gameDir, loader, mc);
            var staging = folder + ".new";
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            try
            {
                var entries = new List<object>();
                for (int i = 0; i < chosen.Count; i++)
                {
                    var c = chosen[i];
                    var target = Path.Combine(staging, c.File);
                    var same = before.FirstOrDefault(m => string.Equals(m.Sha512, c.Sha512, StringComparison.OrdinalIgnoreCase));
                    if (same != null && string.Equals(Sha512(FileOf(gameDir, loader, mc, same)), c.Sha512, StringComparison.OrdinalIgnoreCase))
                    {
                        File.Copy(FileOf(gameDir, loader, mc, same), target);
                        report.Kept.Add(c.File);
                    }
                    else
                    {
                        sink.Status(I18n.T("Завантажую {file}", "file", c.File));
                        Fetch(http, c, target, cancel);
                        var replaced = before.Any(m => m.Project.Length > 0 && m.Project == c.Project);
                        (replaced ? report.Updated : report.Installed).Add(c.File);
                    }
                    var modId = ModId(target);
                    if (modId.Length == 0) KnownIds.TryGetValue(c.Project, out modId);
                    entries.Add(JObj.Of("project", c.Project, "mod_id", modId ?? "", "version_id", c.VersionId,
                        "version_number", c.VersionNumber, "file", c.File, "sha512", c.Sha512));
                    sink.Progress(40 + (i + 1) * 60.0 / chosen.Count);
                }
                Files.WriteText(Manifest(staging), Json.Write(JObj.Of("mc", mc, "loader", loader, "mods", entries)));
                cancel.ThrowIfCancellationRequested();

                Unsync(gameDir);
                var old = folder + ".old";
                if (Directory.Exists(old)) Directory.Delete(old, true);
                if (Directory.Exists(folder)) Directory.Move(folder, old);
                Directory.Move(staging, folder);
                if (Directory.Exists(old)) Directory.Delete(old, true);
            }
            finally
            {
                if (Directory.Exists(staging)) Directory.Delete(staging, true);
                Recover(folder);
            }
            var names = new HashSet<string>(chosen.Select(c => c.File), StringComparer.OrdinalIgnoreCase);
            report.Removed.AddRange(before.Where(m => !names.Contains(m.File)).Select(m => m.File));
            // набір від 2.6 замінено новим
            var legacy = Path.Combine(Root(gameDir), mc);
            if (loader == "fabric" && Directory.Exists(legacy))
            {
                foreach (var jar in Jars(legacy)) File.Delete(jar);
                if (!Directory.EnumerateFileSystemEntries(legacy).Any()) Directory.Delete(legacy);
            }
            return report;
        }

        static void Fetch(IHttp http, Candidate c, string target, CancellationToken cancel)
        {
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    http.DownloadFile(c.Url, target, null, cancel);
                    if (!string.Equals(Sha512(target), c.Sha512, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(I18n.T("Контрольна сума не збігається: {file}", "file", c.File));
                    return;
                }
                catch (IOException) { if (attempt >= 3) throw; }
                if (cancel.WaitHandle.WaitOne(500 * attempt)) cancel.ThrowIfCancellationRequested();
            }
        }
    }
}
