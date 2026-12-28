using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Java;

namespace MyLauncher.Versions
{
    public class LoaderException : Exception
    {
        public LoaderException(string message) : base(message) { }
    }

    /// <summary>Forge, Fabric, NeoForge, Quilt з офіційних репозиторіїв; інсталятори перевіряються за SHA-1.</summary>
    public class LoaderInstaller
    {
        const string ForgeMaven = "https://maven.minecraftforge.net/net/minecraftforge/forge/";
        const string NeoMaven = "https://maven.neoforged.net/releases/net/neoforged/neoforge/";

        readonly GameInstaller game;
        public Action<string> Log = s => { };

        public LoaderInstaller(GameInstaller game) { this.game = game; }

        public static string Name(string loader)
        {
            return loader == "neoforge" ? "NeoForge" : char.ToUpperInvariant(loader[0]) + loader.Substring(1);
        }

        public static List<string> MavenVersions(string xml)
        {
            return Regex.Matches(xml, "<version>(.*?)</version>").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        }

        public static string Newest(IEnumerable<string> versions)
        {
            string best = null;
            foreach (var v in versions) if (best == null || Versioning.Compare(v, best) > 0) best = v;
            return best;
        }

        public static string LatestForge(IEnumerable<string> all, string mc)
        {
            return Newest(all.Where(v => v.StartsWith(mc + "-", StringComparison.Ordinal)));
        }

        public static string LatestNeoForge(IEnumerable<string> all, string mc)
        {
            var fit = all.Where(v => !v.StartsWith("0.") && VersionCatalog.NeoForgeMinecraft(v) == mc).ToList();
            var stable = fit.Where(v => v.IndexOf("beta", StringComparison.Ordinal) < 0 && v.IndexOf("alpha", StringComparison.Ordinal) < 0).ToList();
            return Newest(stable.Count > 0 ? stable : fit);
        }

        string Unsupported(string loader, string mc) { return I18n.T("{name} не підтримує версію {version}.", "name", Name(loader), "version", mc); }

        /// <returns>id встановленої версії</returns>
        public string Install(string gameDir, string loader, string mc, string customJava, IProgressSink sink, CancellationToken cancel)
        {
            // Спершу ваніль разом із Java, щоб інсталятору було чим працювати.
            game.Install(gameDir, mc, false, true, sink, cancel);
            if (loader == "fabric") return Profile(gameDir, "fabric", "https://meta.fabricmc.net/v2/versions/loader", mc, sink, cancel);
            if (loader == "quilt") return Profile(gameDir, "quilt", "https://meta.quiltmc.org/v3/versions/loader", mc, sink, cancel);
            var vanilla = game.Catalog.Load(gameDir, mc);
            var java = JavaLocator.ForVersion(gameDir, vanilla, customJava);
            if (loader == "forge") return Forge(gameDir, mc, java, sink, cancel);
            if (loader == "neoforge") return NeoForge(gameDir, mc, java, sink, cancel);
            throw new LoaderException("loader: " + loader);
        }

        string Profile(string gameDir, string loader, string api, string mc, IProgressSink sink, CancellationToken cancel)
        {
            var list = Json.Parse(game.Http.GetText(api + "/" + Uri.EscapeDataString(mc))) as List<object>;
            var entries = (list ?? new List<object>()).OfType<JObj>().Select(o => o.Obj("loader")).Where(o => o != null).ToList();
            var pick = entries.FirstOrDefault(o => o.Bool("stable", true) && o.Str("version").IndexOf("beta", StringComparison.Ordinal) < 0) ?? entries.FirstOrDefault();
            if (pick == null) throw new LoaderException(Unsupported(loader, mc));
            var version = pick.Str("version");
            var profile = game.Http.GetJson(api + "/" + Uri.EscapeDataString(mc) + "/" + Uri.EscapeDataString(version) + "/profile/json");
            var id = loader + "-loader-" + version + "-" + mc;
            profile["id"] = id;
            Files.WriteText(VersionCatalog.JsonPath(gameDir, id), Json.Write(profile));
            game.Install(gameDir, id, false, false, sink, cancel);
            return id;
        }

        string DownloadInstaller(string url, string folder)
        {
            var sha = game.RemoteSha1(url);
            if (sha == null) throw new LoaderException(I18n.T("Не вдалося отримати контрольну суму інсталятора, тому його не запущено."));
            var path = Path.Combine(folder, "installer.jar");
            game.Downloader.Ensure(new DownloadItem { Url = url, Path = path, Sha1 = sha }, true);
            return path;
        }

        static void EnsureProfiles(string gameDir)
        {
            var path = Path.Combine(gameDir, "launcher_profiles.json");
            if (!File.Exists(path)) Files.WriteText(path, "{\"profiles\": {}, \"version\": 3}");
        }

        void Run(string java, IEnumerable<string> args, string workDir, CancellationToken cancel)
        {
            var info = new ProcessStartInfo(java, CommandLine.Join(args))
            {
                WorkingDirectory = workDir, UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            using (var process = new Process { StartInfo = info })
            {
                process.OutputDataReceived += (s, e) => { if (e.Data != null) Log(e.Data); };
                process.ErrorDataReceived += (s, e) => { if (e.Data != null) Log(e.Data); };
                process.Start();
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
                while (!process.WaitForExit(500))
                    if (cancel.IsCancellationRequested) { process.Kill(); cancel.ThrowIfCancellationRequested(); }
                process.WaitForExit();
                if (process.ExitCode != 0) throw new LoaderException(I18n.T("Інсталятор завершився з кодом {code}. Деталі дивіться в журналі.", "code", process.ExitCode));
            }
        }

        static string TempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "mylauncher-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        static void Cleanup(string dir)
        {
            try { Directory.Delete(dir, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        string NeoForge(string gameDir, string mc, string java, IProgressSink sink, CancellationToken cancel)
        {
            var version = LatestNeoForge(MavenVersions(game.Http.GetText(NeoMaven + "maven-metadata.xml")), mc);
            if (version == null) throw new LoaderException(Unsupported("neoforge", mc));
            var temp = TempDir();
            try
            {
                var installer = DownloadInstaller(NeoMaven + version + "/neoforge-" + version + "-installer.jar", temp);
                EnsureProfiles(gameDir);
                sink.Status(I18n.T("Працює інсталятор {name}...", "name", "NeoForge"));
                Run(java, new[] { "-jar", installer, "--install-client", Path.GetFullPath(gameDir) }, temp, cancel);
            }
            finally { Cleanup(temp); }
            var id = "neoforge-" + version;
            game.Install(gameDir, id, false, false, sink, cancel);
            return id;
        }

        static string ReadEntry(ZipArchive zip, string name)
        {
            var entry = zip.GetEntry(name);
            if (entry == null) return null;
            using (var reader = new StreamReader(entry.Open())) return reader.ReadToEnd();
        }

        string Forge(string gameDir, string mc, string java, IProgressSink sink, CancellationToken cancel)
        {
            var full = LatestForge(MavenVersions(game.Http.GetText(ForgeMaven + "maven-metadata.xml")), mc);
            if (full == null) throw new LoaderException(Unsupported("forge", mc));
            var temp = TempDir();
            try
            {
                var installer = DownloadInstaller(ForgeMaven + full + "/forge-" + full + "-installer.jar", temp);
                JObj profile;
                using (var zip = ZipFile.OpenRead(installer)) profile = Json.ParseObject(ReadEntry(zip, "install_profile.json") ?? "");
                if (profile.Arr("processors").Count > 0)
                {
                    // Сучасний Forge: офіційний інсталятор у режимі без вікна.
                    var id = profile.Str("version");
                    EnsureProfiles(gameDir);
                    sink.Status(I18n.T("Працює інсталятор {name}...", "name", "Forge"));
                    Run(java, new[] { "-jar", installer, "--installClient", Path.GetFullPath(gameDir) }, temp, cancel);
                    game.Install(gameDir, id, false, false, sink, cancel);
                    return id;
                }
                return LegacyForge(gameDir, mc, full, installer, profile, sink, cancel);
            }
            finally { Cleanup(temp); }
        }

        /// <summary>Forge до 1.12: версія описана в install_profile.json.versionInfo, universal.jar лежить в архіві.</summary>
        string LegacyForge(string gameDir, string mc, string full, string installer, JObj profile, IProgressSink sink, CancellationToken cancel)
        {
            var info = profile.Obj("versionInfo");
            var install = profile.Obj("install");
            if (info == null || install == null) throw new LoaderException(Unsupported("forge", mc));
            var id = mc + "-forge-" + full.Substring(mc.Length + 1);
            info["id"] = id;
            if (info.Str("inheritsFrom", null) == null) info["inheritsFrom"] = mc;
            info.Remove("jar");
            // universal.jar є лише всередині інсталятора; не завантажуємо його з репозиторію.
            var forgeName = install.Str("path");
            using (var zip = ZipFile.OpenRead(installer))
            {
                var entry = zip.GetEntry(install.Str("filePath"));
                if (entry == null) throw new LoaderException(Unsupported("forge", mc));
                var target = Library.FullPath(gameDir, forgeName);
                Files.EnsureParent(target);
                entry.ExtractToFile(target, true);
            }
            var libs = info.Arr("libraries").OfType<JObj>().ToList();
            foreach (var lib in libs)
                if (lib.Str("name") == forgeName)
                    lib["downloads"] = JObj.Of("artifact", JObj.Of("url", "", "path", Library.MavenPath(forgeName)));
            info["libraries"] = libs.Where(l => l.Bool("clientreq", true) || !l.ContainsKey("serverreq")).Cast<object>().ToList();
            Files.WriteText(VersionCatalog.JsonPath(gameDir, id), Json.Write(info));
            game.Install(gameDir, id, false, false, sink, cancel);
            return id;
        }
    }
}
