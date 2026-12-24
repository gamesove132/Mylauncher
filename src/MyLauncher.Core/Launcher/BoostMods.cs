using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    /// <summary>
    /// Моди продуктивності для Fabric з офіційного Modrinth. Лежать окремо від mods (boost-mods/версія)
    /// і підключаються лише під час запуску Fabric тієї самої версії гри.
    /// </summary>
    public static class BoostMods
    {
        public static readonly string[] Projects = { "sodium", "lithium", "ferrite-core" };
        const string Api = "https://api.modrinth.com/v2/project/";
        const string Cdn = "https://cdn.modrinth.com/";

        public static string Folder(string gameDir, string mc) { return Path.Combine(Path.Combine(gameDir, "boost-mods"), mc); }

        /// <summary>Ідентифікатор Fabric-мода з jar; "" якщо це не Fabric-мод.</summary>
        public static string ModId(string jar)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(jar))
                {
                    var entry = zip.GetEntry("fabric.mod.json");
                    if (entry == null || entry.Length > 1 << 20) return "";
                    using (var reader = new StreamReader(entry.Open())) return Json.ParseObject(reader.ReadToEnd()).Str("id");
                }
            }
            catch (IOException) { return ""; }
            catch (InvalidDataException) { return ""; }
            catch (FormatException) { return ""; }
        }

        static IEnumerable<string> Jars(string dir)
        {
            return Directory.Exists(dir) ? Directory.GetFiles(dir, "*.jar") : new string[0];
        }

        /// <summary>Моди, які гравець поставив сам, мають пріоритет; з OptiFine Sodium несумісний.</summary>
        static HashSet<string> OwnMods(string gameDir)
        {
            var jars = Jars(Path.Combine(gameDir, "mods")).ToList();
            var ids = new HashSet<string>(jars.Select(ModId).Where(i => i.Length > 0));
            if (jars.Any(j => Path.GetFileName(j).IndexOf("optifine", StringComparison.OrdinalIgnoreCase) >= 0 ||
                              Path.GetFileName(j).IndexOf("optifabric", StringComparison.OrdinalIgnoreCase) >= 0))
                ids.Add("sodium");
            return ids;
        }

        /// <summary>Параметр JVM для запуску; порожньо, якщо версія не Fabric або модів немає.</summary>
        public static List<string> Arguments(string gameDir, string versionId)
        {
            var result = new List<string>();
            if (VersionCatalog.Kind(versionId) != "fabric") return result;
            var own = OwnMods(gameDir);
            var jars = Jars(Folder(gameDir, VersionCatalog.BaseVersion(versionId, gameDir)))
                .Where(j => !own.Contains(ModId(j))).ToList();
            if (jars.Count > 0) result.Add("-Dfabric.addMods=" + string.Join(Platform.PathSeparator, jars));
            return result;
        }

        class Found { public string Name; public byte[] Data; }

        static JObj Latest(IHttp http, string project, string mc)
        {
            var url = Api + Uri.EscapeDataString(project) + "/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%22" +
                Uri.EscapeDataString(mc) + "%22%5D";
            var reply = http.Get(url);
            if (reply.Status == 404) return null;
            if (!reply.Ok) throw new NetworkException("HTTP " + reply.Status + ": " + url);
            var list = Json.Parse(reply.Text) as List<object>;
            if (list == null) return null;
            var versions = list.OfType<JObj>().ToList(); // сервер віддає від новіших до старіших
            return versions.FirstOrDefault(v => v.Str("version_type") == "release") ?? versions.FirstOrDefault();
        }

        static string Sha512(byte[] data)
        {
            using (var sha = SHA512.Create())
                return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
        }

        /// <returns>імена встановлених файлів; порожньо - для цієї версії модів немає</returns>
        public static List<string> Install(IHttp http, string gameDir, string mc, IProgressSink sink, CancellationToken cancel)
        {
            if (!VersionCatalog.IsSafeId(mc)) return new List<string>();
            var found = new List<Found>();
            var queue = new Queue<string>(Projects);
            var seen = new HashSet<string>();
            while (queue.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                var project = queue.Dequeue();
                if (!seen.Add(project)) continue;
                JObj version;
                try { version = Latest(http, project, mc); }
                catch (FormatException) { version = null; }
                if (version == null) continue;
                if (!seen.Add("id:" + version.Str("project_id"))) continue;
                var files = version.Objs("files").ToList();
                var file = files.FirstOrDefault(f => f.Bool("primary")) ?? files.FirstOrDefault();
                if (file == null) continue;
                var name = file.Str("filename");
                var url = file.Str("url");
                var hash = file.Obj("hashes") == null ? "" : file.Obj("hashes").Str("sha512");
                // лише jar з офіційного сховища і лише з контрольною сумою
                if (name != Path.GetFileName(name) || !name.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)
                    || !url.StartsWith(Cdn, StringComparison.Ordinal) || hash.Length != 128) continue;
                sink.Status(name);
                var data = http.GetBytes(url, 600);
                if (!string.Equals(Sha512(data), hash, StringComparison.OrdinalIgnoreCase))
                    throw new IOException("Контрольна сума не збігається: " + url);
                found.Add(new Found { Name = name, Data = data });
                foreach (var dependency in version.Objs("dependencies"))
                    if (dependency.Str("dependency_type") == "required" && dependency.Str("project_id").Length > 0)
                        queue.Enqueue(dependency.Str("project_id"));
                sink.Progress(Math.Min(100, found.Count * 100.0 / Projects.Length));
            }
            if (found.Count > 0)
            {
                var folder = Folder(gameDir, mc);
                Directory.CreateDirectory(folder);
                foreach (var old in Jars(folder)) File.Delete(old);
                foreach (var f in found) Files.WriteAtomic(Path.Combine(folder, f.Name), f.Data);
            }
            return found.Select(f => f.Name).ToList();
        }
    }
}
