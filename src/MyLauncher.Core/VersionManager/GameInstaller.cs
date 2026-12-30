using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Java;

namespace MyLauncher.Versions
{
    /// <summary>Встановлення та перевірка гри: бібліотеки, natives, assets, client.jar, log4j, Java.</summary>
    public class GameInstaller
    {
        const string MojangLibraries = "https://libraries.minecraft.net/";
        const string Resources = "https://resources.download.minecraft.net/";

        public readonly IHttp Http;
        public readonly VersionCatalog Catalog;
        public readonly Downloader Downloader;

        public GameInstaller(IHttp http, VersionCatalog catalog)
        {
            Http = http;
            Catalog = catalog;
            Downloader = new Downloader(http);
        }

        /// <param name="deep">повна перевірка SHA-1 усіх файлів (кнопка «Перевірити файли»)</param>
        /// <returns>кількість завантажених або виправлених файлів</returns>
        public int Install(string gameDir, string id, bool deep, bool withJava, IProgressSink sink, CancellationToken cancel)
        {
            int changed = 0;
            var raw = Catalog.LoadRaw(gameDir, id);
            var parent = raw.Str("inheritsFrom", null);
            if (parent != null) changed += Install(gameDir, parent, deep, false, sink, cancel);
            var data = Catalog.Load(gameDir, id);

            changed += InstallLibraries(gameDir, data.Objs("libraries").ToList(), deep, sink, cancel);
            ExtractNatives(gameDir, id, data);

            var downloads = data.Obj("downloads");
            var client = downloads == null ? null : downloads.Obj("client");
            var jar = JarPath(gameDir, data.Str("jar", id));
            var ownJar = JarPath(gameDir, id);
            if (parent == null && client != null)
            {
                sink.Status(I18n.T("Завантажую клієнт гри..."));
                if (Downloader.Ensure(new DownloadItem { Url = client.Str("url"), Path = jar, Sha1 = client.Str("sha1", null), Size = client.Long("size", -1) }, deep)) changed++;
            }
            else if (parent != null)
            {
                // Forge/Fabric не мають власного клієнта: копія базового jar
                var baseJar = JarPath(gameDir, parent);
                var info = new FileInfo(ownJar);
                if (File.Exists(baseJar) && (!info.Exists || info.Length == 0))
                {
                    Files.EnsureParent(ownJar);
                    File.Copy(baseJar, ownJar, true);
                    changed++;
                }
            }

            changed += InstallAssets(gameDir, data, deep, sink, cancel);

            var logging = data.Obj("logging");
            var logClient = logging == null ? null : logging.Obj("client");
            var file = logClient == null ? null : logClient.Obj("file");
            if (file != null && Downloader.Ensure(new DownloadItem
                {
                    Url = file.Str("url"),
                    Path = Files.SafeCombine(Path.Combine(gameDir, "assets"), "log_configs/" + file.Str("id")),
                    Sha1 = file.Str("sha1", null),
                    Size = file.Long("size", -1)
                }, deep)) changed++;

            var java = data.Obj("javaVersion");
            if (withJava && java != null)
                changed += new JavaRuntimes(Http).Install(gameDir, java.Str("component"), deep, sink, cancel);
            sink.Status(I18n.T("Встановлення завершено."));
            return changed;
        }

        public static string JarPath(string gameDir, string id)
        {
            return Path.ChangeExtension(VersionCatalog.JsonPath(gameDir, id), null) + ".jar";
        }

        public int InstallLibraries(string gameDir, IList<JObj> libraries, bool deep, IProgressSink sink, CancellationToken cancel)
        {
            var items = new List<DownloadItem>();
            var libRoot = Path.Combine(gameDir, "libraries");
            foreach (var lib in libraries)
            {
                if (!Rules.Allowed(lib.Arr("rules"))) continue;
                var name = lib.Str("name");
                if (name.Split(':').Length < 3) continue;
                var downloads = lib.Obj("downloads");
                var native = Library.NativeClassifier(lib);
                if (downloads != null)
                {
                    var artifact = downloads.Obj("artifact");
                    // порожній url - файл кладе інсталятор Forge
                    if (artifact != null && artifact.Str("url").Length > 0)
                        items.Add(new DownloadItem { Url = artifact.Str("url"), Path = Library.ArtifactPath(gameDir, lib), Sha1 = artifact.Str("sha1", null), Size = artifact.Long("size", -1) });
                    var cls = downloads.Obj("classifiers");
                    var entry = cls == null || native.Length == 0 ? null : cls.Obj(native);
                    if (entry != null)
                        items.Add(new DownloadItem { Url = entry.Str("url"), Path = Library.NativePath(gameDir, lib, native), Sha1 = entry.Str("sha1", null), Size = entry.Long("size", -1) });
                }
                else
                {
                    var repo = lib.Str("url", MojangLibraries).TrimEnd('/') + "/";
                    if (repo == "http://files.minecraftforge.net/maven/") repo = "https://maven.minecraftforge.net/";
                    repo = repo.Replace("http://", "https://");
                    var full = native.Length > 0 ? name + ":" + native : name;
                    var target = Library.FullPath(gameDir, full);
                    if (File.Exists(target) && new FileInfo(target).Length > 0 && !deep) continue;
                    var sha = lib.Str("sha1", null) ?? RemoteSha1(repo + Library.MavenPath(full));
                    items.Add(new DownloadItem { Url = repo + Library.MavenPath(full), Path = target, Sha1 = sha, Size = lib.Long("size", -1), Optional = true });
                }
            }
            return Downloader.EnsureAll(items, deep, I18n.T("Завантажую бібліотеки..."), sink, cancel);
        }

        /// <summary>Maven-репозиторії публікують поруч файл .sha1.</summary>
        public string RemoteSha1(string url)
        {
            try
            {
                var r = Http.Get(url + ".sha1", 20);
                if (!r.Ok) return null;
                var text = r.Text.Trim().Split(' ', '\n')[0];
                return text.Length == 40 ? text : null;
            }
            catch (IOException) { return null; }
        }

        public void ExtractNatives(string gameDir, string id, JObj data)
        {
            var target = Path.Combine(Path.GetDirectoryName(VersionCatalog.JsonPath(gameDir, id)), "natives");
            Directory.CreateDirectory(target);
            foreach (var lib in data.Objs("libraries"))
            {
                if (!Rules.Allowed(lib.Arr("rules"))) continue;
                var native = Library.NativeClassifier(lib);
                if (native.Length == 0) continue;
                var file = Library.NativePath(gameDir, lib, native);
                if (!File.Exists(file)) continue;
                var extract = lib.Obj("extract");
                var exclude = extract == null ? new List<string>() : extract.Arr("exclude").OfType<string>().ToList();
                using (var zip = ZipFile.OpenRead(file))
                    foreach (var entry in zip.Entries)
                    {
                        if (entry.FullName.EndsWith("/") || exclude.Any(e => entry.FullName.StartsWith(e))) continue;
                        var dest = Files.SafeCombine(target, entry.FullName);
                        if (File.Exists(dest) && new FileInfo(dest).Length == entry.Length) continue;
                        Files.EnsureParent(dest);
                        entry.ExtractToFile(dest, true);
                    }
            }
        }

        int InstallAssets(string gameDir, JObj data, bool deep, IProgressSink sink, CancellationToken cancel)
        {
            var index = data.Obj("assetIndex");
            if (index == null) return 0;
            var assets = Path.Combine(gameDir, "assets");
            var indexPath = Files.SafeCombine(assets, "indexes/" + data.Str("assets", index.Str("id")) + ".json");
            int changed = Downloader.Ensure(new DownloadItem { Url = index.Str("url"), Path = indexPath, Sha1 = index.Str("sha1", null), Size = index.Long("size", -1) }, true) ? 1 : 0;
            var json = Json.ReadFile(indexPath);
            var objects = json.Obj("objects") ?? new JObj();
            var items = new List<DownloadItem>();
            foreach (var kv in objects)
            {
                var o = kv.Value as JObj;
                if (o == null) continue;
                var hash = o.Str("hash");
                if (hash.Length != 40) continue;
                var rel = hash.Substring(0, 2) + "/" + hash;
                items.Add(new DownloadItem { Url = Resources + rel, Path = Files.SafeCombine(assets, "objects/" + rel), Sha1 = hash, Size = o.Long("size", -1) });
            }
            changed += Downloader.EnsureAll(items, deep, I18n.T("Завантажую ресурси гри..."), sink, cancel);

            // Версії до 1.7 читають ресурси за звичайними іменами, а не за хешами.
            bool toResources = json.Bool("map_to_resources"), isVirtual = json.Bool("virtual");
            if (toResources || isVirtual)
            {
                var root = toResources ? Path.Combine(gameDir, "resources") : Path.Combine(Path.Combine(assets, "virtual"), "legacy");
                foreach (var kv in objects)
                {
                    var o = kv.Value as JObj;
                    var hash = o == null ? "" : o.Str("hash");
                    if (hash.Length != 40) continue;
                    var source = Files.SafeCombine(assets, "objects/" + hash.Substring(0, 2) + "/" + hash);
                    var dest = Files.SafeCombine(root, kv.Key);
                    if (!File.Exists(source) || File.Exists(dest)) continue;
                    Files.EnsureParent(dest);
                    File.Copy(source, dest);
                }
            }
            return changed;
        }
    }
}
