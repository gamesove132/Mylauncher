using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;

namespace MyLauncher.Java
{
    /// <summary>Java від Mojang (ті самі збірки, що використовує офіційний лаунчер).</summary>
    public class JavaRuntimes
    {
        public const string IndexUrl = "https://launchermeta.mojang.com/v1/products/java-runtime/2ec0cc96c44e5a76b9c8b7c39df7210883d12871/all.json";
        readonly IHttp http;
        public JavaRuntimes(IHttp http) { this.http = http; }

        public static string PlatformKey { get { return Platform.IsWindows ? (Platform.Is64Bit ? "windows-x64" : "windows-x86") : (Platform.Is64Bit ? "linux" : "linux-i386"); } }

        static string Base(string gameDir, string component)
        {
            return Files.SafeCombine(Path.Combine(gameDir, "runtime"), component + "/" + PlatformKey + "/" + component);
        }

        public static string Executable(string gameDir, string component)
        {
            var bin = Path.Combine(Base(gameDir, component), "bin");
            foreach (var name in Platform.IsWindows ? new[] { "javaw.exe", "java.exe" } : new[] { "java" })
                if (File.Exists(Path.Combine(bin, name))) return Path.Combine(bin, name);
            return null;
        }

        /// <summary>Як часто (без «Перевірити файли») питати Mojang про нову збірку Java.</summary>
        public static readonly TimeSpan Recheck = TimeSpan.FromDays(7);

        public int Install(string gameDir, string component, bool deep, IProgressSink sink, CancellationToken cancel)
        {
            var marker = Path.Combine(Base(gameDir, component), ".mylauncher-complete");
            bool complete = File.Exists(marker) && Executable(gameDir, component) != null;
            // повністю встановлена Java не потребує двох мережевих запитів перед кожним запуском
            if (!deep && complete && DateTime.UtcNow - File.GetLastWriteTimeUtc(marker) < Recheck) return 0;
            try
            {
                int changed = Download(gameDir, component, deep, sink, cancel);
                if (Executable(gameDir, component) != null) Files.WriteText(marker, component);
                return changed;
            }
            catch (NetworkException) when (complete && !deep) { return 0; }
        }

        int Download(string gameDir, string component, bool deep, IProgressSink sink, CancellationToken cancel)
        {
            var platform = http.GetJson(IndexUrl).Obj(PlatformKey);
            var builds = platform == null ? null : platform.Arr(component);
            if (builds == null || builds.Count == 0) return 0; // для цієї платформи Mojang не має такої Java
            var manifest = ((JObj)builds[0]).Obj("manifest");
            var files = http.GetJson(manifest.Str("url")).Obj("files") ?? new JObj();
            var root = Base(gameDir, component);
            var items = new List<DownloadItem>();
            foreach (var kv in files)
            {
                var value = kv.Value as JObj;
                if (value == null) continue;
                var path = Files.SafeCombine(root, kv.Key);
                if (value.Str("type") == "directory") { Directory.CreateDirectory(path); continue; }
                if (value.Str("type") != "file") continue;
                var raw = value.Obj("downloads").Obj("raw");
                items.Add(new DownloadItem { Url = raw.Str("url"), Path = path, Sha1 = raw.Str("sha1", null), Size = raw.Long("size", -1) });
            }
            return new Downloader(http).EnsureAll(items, deep, "Java " + component, sink, cancel);
        }
    }

    public static class JavaLocator
    {
        /// <summary>Java, яку вказав гравець, інакше завантажена з грою, інакше з системи.</summary>
        public static string ForVersion(string gameDir, JObj version, string custom)
        {
            if (!string.IsNullOrWhiteSpace(custom)) return custom.Trim();
            var java = version.Obj("javaVersion");
            var path = JavaRuntimes.Executable(gameDir, java == null ? "jre-legacy" : java.Str("component", "jre-legacy"));
            if (path != null) return path;
            var required = RequiredMajor(version);
            // серед сумісних перевага 64-бітній: 32-бітній не можна дати більше 1 ГБ
            var fit = FindInstalled().Select(j => new { Path = j, Info = JavaInfo.Inspect(j) }).Where(j => Compatible(j.Info.Major, required, version)).ToList();
            var found = fit.OrderByDescending(j => j.Info.Is64Bit).ThenBy(j => j.Info.Major).Select(j => j.Path).FirstOrDefault();
            return found ?? (Platform.IsWindows ? "javaw.exe" : "java");
        }

        public static int RequiredMajor(JObj version)
        {
            var java = version.Obj("javaVersion");
            return java == null ? 8 : (int)java.Long("majorVersion", 8);
        }

        /// <summary>Java не старша за потрібну; версії для Java 8 (старі, особливо з Forge) - лише з Java 8.</summary>
        public static bool Compatible(int major, int required, JObj version)
        {
            if (major <= 0) return false;
            return required <= 8 ? major == 8 : major >= required;
        }

        public static int ParseMajor(string versionOutput)
        {
            var m = Regex.Match(versionOutput ?? "", "version \"(\\d+)(?:\\.(\\d+))?");
            if (!m.Success) return 0;
            int major = int.Parse(m.Groups[1].Value);
            return major == 1 && m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : major;
        }

        public static int MajorOf(string java)
        {
            try
            {
                var exe = java.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase) ? java.Substring(0, java.Length - 5) + ".exe" : java;
                var info = new ProcessStartInfo(exe, "-version") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                using (var process = Process.Start(info))
                {
                    var text = process.StandardError.ReadToEnd() + process.StandardOutput.ReadToEnd();
                    process.WaitForExit(10000);
                    return ParseMajor(text);
                }
            }
            catch (System.ComponentModel.Win32Exception) { return 0; }
            catch (InvalidOperationException) { return 0; }
        }

        /// <summary>Встановлені в системі Java: JAVA_HOME і стандартні папки Program Files.</summary>
        public static List<string> FindInstalled()
        {
            var found = new List<string>();
            var exe = Platform.IsWindows ? "javaw.exe" : "java";
            Action<string> add = home =>
            {
                if (string.IsNullOrEmpty(home)) return;
                var path = Path.Combine(Path.Combine(home, "bin"), exe);
                if (File.Exists(path) && !found.Contains(path)) found.Add(path);
            };
            add(Environment.GetEnvironmentVariable("JAVA_HOME"));
            var roots = new List<string>();
            if (Platform.IsWindows)
            {
                foreach (var env in new[] { "ProgramW6432", "ProgramFiles", "ProgramFiles(x86)" })
                {
                    var pf = Environment.GetEnvironmentVariable(env);
                    if (pf == null) continue;
                    foreach (var vendor in new[] { "Java", "Eclipse Adoptium", "Microsoft", "Zulu", "BellSoft", "Amazon Corretto" })
                        roots.Add(Path.Combine(pf, vendor));
                }
            }
            else roots.Add("/usr/lib/jvm");
            foreach (var root in roots.Distinct())
            {
                try { if (Directory.Exists(root)) foreach (var home in Directory.GetDirectories(root)) add(home); }
                catch (UnauthorizedAccessException) { }
                catch (IOException) { }
            }
            return found;
        }
    }
}
