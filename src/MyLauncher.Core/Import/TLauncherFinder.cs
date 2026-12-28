using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Import
{
    /// <summary>Знайдена папка з даними гри, з якої можна копіювати.</summary>
    public class GameProfile
    {
        public string Name, Folder;
        /// <summary>Корінь .minecraft, якщо це окрема папка версії; інакше те саме, що Folder.</summary>
        public string Root;
        /// <summary>Порожньо = невідомо. Loader: forge, fabric, neoforge, quilt, optifine або vanilla.</summary>
        public string Version = "", Loader = "";
        /// <summary>Місцевий час; null = невідомо.</summary>
        public DateTime? LastPlayed;
        /// <summary>Знайдено сліди TLauncher (його налаштування або файли).</summary>
        public bool FromTLauncher;
    }

    /// <summary>
    /// Пошук TLauncher. Тільки читає: налаштування з шляхом до гри, назви папок, журнали та level.dat.
    /// Файли з акаунтами (TlauncherProfiles.json тощо) не відкриваються.
    /// </summary>
    public class TLauncherFinder
    {
        public string AppData = "", LocalAppData = "", UserProfile = "";
        public List<string> Drives = new List<string>();
        /// <summary>Папка гри MyLauncher: її не пропонуємо як джерело.</summary>
        public string Exclude = "";
        public int MaxFolders = 40000;
        public TimeSpan TimeLimit = TimeSpan.FromSeconds(90);
        /// <summary>Поточна папка сканування (для інтерфейсу).</summary>
        public Action<string> Scanning;
        /// <summary>Пошук на дисках зупинено через обмеження часу чи кількості папок.</summary>
        public bool Truncated { get; private set; }

        static readonly HashSet<string> SystemFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "windows", "windows.old", "program files", "program files (x86)", "programdata", "$recycle.bin", "system volume information",
            "recovery", "perflogs", "msocache", "$winreagent", "appdata", "node_modules", ".git", "steamapps", "winsxs",
        };
        static readonly string[] Contents = { "saves", "mods", "resourcepacks", "shaderpacks", "config", "screenshots" };

        public static TLauncherFinder Default()
        {
            var finder = new TLauncherFinder
            {
                AppData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                UserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            };
            if (!Platform.IsWindows) return finder;
            try
            {
                foreach (var drive in DriveInfo.GetDrives())
                    if ((drive.DriveType == DriveType.Fixed || drive.DriveType == DriveType.Removable) && drive.IsReady)
                        finder.Drives.Add(drive.RootDirectory.FullName);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return finder;
        }

        public List<GameProfile> Find(CancellationToken cancel)
        {
            Truncated = false;
            var roots = new Dictionary<string, bool>(Platform.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            var bases = new[] { AppData, LocalAppData, UserProfile }.Where(b => b.Length > 0).Distinct().ToList();
            // 1. папка гри з налаштувань TLauncher, потім стандартні розташування
            foreach (var b in bases)
            {
                foreach (var dir in ConfiguredGameDirs(Path.Combine(b, ".tlauncher"))) Add(roots, dir, true);
                Add(roots, Path.Combine(b, ".minecraft"), false);
                Add(roots, Path.Combine(b, ".tlauncher"), false);
                Add(roots, Path.Combine(b, "TLauncher"), true);
                Add(roots, Path.Combine(Path.Combine(b, "TLauncher"), ".minecraft"), true);
            }
            // 2. типові місця користувача, потім інші диски
            var clock = Stopwatch.StartNew();
            int visited = 0;
            var places = new List<KeyValuePair<string, int>>();
            if (UserProfile.Length > 0)
            {
                foreach (var name in new[] { "Desktop", "Documents", "Downloads", "Games" })
                    places.Add(new KeyValuePair<string, int>(Path.Combine(UserProfile, name), 3));
                places.Add(new KeyValuePair<string, int>(UserProfile, 1));
            }
            places.AddRange(Drives.Select(d => new KeyValuePair<string, int>(d, 3)));
            foreach (var place in places) Walk(roots, place.Key, place.Value, clock, ref visited, cancel);
            return Profiles(roots, cancel);
        }

        /// <summary>Папка, яку користувач вибрав вручну.</summary>
        public List<GameProfile> FindIn(string folder, CancellationToken cancel)
        {
            Truncated = false;
            var roots = new Dictionary<string, bool>(Platform.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
            foreach (var dir in ConfiguredGameDirs(folder)) Add(roots, dir, true);
            foreach (var dir in ConfiguredGameDirs(Path.Combine(folder, ".tlauncher"))) Add(roots, dir, true);
            if (IsGameDir(folder)) Add(roots, folder, false);
            else
            {
                int visited = 0;
                Walk(roots, folder, 4, Stopwatch.StartNew(), ref visited, cancel);
            }
            return Profiles(roots, cancel);
        }

        void Add(Dictionary<string, bool> roots, string dir, bool tlauncher)
        {
            try
            {
                if (!Path.IsPathRooted(dir) || !Directory.Exists(dir) || !IsGameDir(dir)) return;
                var full = Path.GetFullPath(dir);
                if (full.Length > Path.GetPathRoot(full).Length) full = full.TrimEnd(Path.DirectorySeparatorChar);
                if (Exclude.Length > 0 && (Storage.Same(full, Exclude) || Storage.Inside(full, Exclude))) return;
                bool known;
                roots.TryGetValue(full, out known);
                roots[full] = known || tlauncher || HasTLauncherMarks(full);
            }
            catch (ArgumentException) { }
            catch (NotSupportedException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static bool HasTLauncherMarks(string dir)
        {
            return File.Exists(Path.Combine(dir, "TlauncherProfiles.json")) || File.Exists(Path.Combine(dir, "TLauncher.exe")) ||
                Directory.Exists(Path.Combine(dir, "tlauncher_libraries")) || Directory.Exists(Path.Combine(dir, "tlLoader"));
        }

        public static bool IsGameDir(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            if (Directory.Exists(Path.Combine(dir, "saves")) || Directory.Exists(Path.Combine(dir, "versions")) || Directory.Exists(Path.Combine(dir, "home"))) return true;
            return File.Exists(Path.Combine(dir, "options.txt")) || HasTLauncherMarks(dir) && Contents.Any(c => Directory.Exists(Path.Combine(dir, c)));
        }

        void Walk(Dictionary<string, bool> roots, string start, int depth, Stopwatch clock, ref int visited, CancellationToken cancel)
        {
            var queue = new Queue<KeyValuePair<string, int>>();
            queue.Enqueue(new KeyValuePair<string, int>(start, 0));
            while (queue.Count > 0)
            {
                cancel.ThrowIfCancellationRequested();
                if (visited >= MaxFolders || clock.Elapsed > TimeLimit) { Truncated = true; return; }
                var item = queue.Dequeue();
                DirectoryInfo[] children;
                try
                {
                    if (!Directory.Exists(item.Key)) continue;
                    children = new DirectoryInfo(item.Key).GetDirectories();
                }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                catch (ArgumentException) { continue; }
                if (++visited % 50 == 1 && Scanning != null) Scanning(item.Key);
                foreach (var child in children)
                {
                    FileAttributes attributes;
                    try { attributes = child.Attributes; }
                    catch (IOException) { continue; }
                    if ((attributes & FileAttributes.ReparsePoint) != 0 || SystemFolders.Contains(child.Name)) continue;
                    var tlauncher = child.Name.IndexOf("tlauncher", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (string.Equals(child.Name, ".tlauncher", StringComparison.OrdinalIgnoreCase))
                        foreach (var dir in ConfiguredGameDirs(child.FullName)) Add(roots, dir, true);
                    bool game = false;
                    try { game = string.Equals(child.Name, ".minecraft", StringComparison.OrdinalIgnoreCase) || tlauncher || HasTLauncherMarks(child.FullName); }
                    catch (UnauthorizedAccessException) { }
                    if (game)
                    {
                        Add(roots, child.FullName, tlauncher);
                        if (tlauncher) Add(roots, Path.Combine(child.FullName, ".minecraft"), true);
                        if (IsGameDir(child.FullName)) continue;
                    }
                    if (item.Value + 1 < depth) queue.Enqueue(new KeyValuePair<string, int>(child.FullName, item.Value + 1));
                }
            }
        }

        /// <summary>minecraft.gamedir з налаштувань TLauncher та Legacy Launcher (колишній TLauncher Legacy).</summary>
        public static List<string> ConfiguredGameDirs(string launcherDir)
        {
            var result = new List<string>();
            foreach (var relative in new[] { "tlauncher-2.0.properties", "legacy/Minecraft/tl.properties", "legacy.properties", "mcl.properties" })
            {
                try
                {
                    var path = Path.Combine(launcherDir, relative.Replace('/', Path.DirectorySeparatorChar));
                    var info = new FileInfo(path);
                    if (!info.Exists || info.Length > 1 << 20) continue;
                    foreach (var line in ReadShared(path).Split('\n'))
                    {
                        var text = line.Trim();
                        if (!text.StartsWith("minecraft.gamedir=", StringComparison.Ordinal)) continue;
                        var value = Unescape(text.Substring("minecraft.gamedir=".Length).Trim());
                        if (value.Length > 0) result.Add(value);
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (NotSupportedException) { }
            }
            return result;
        }

        /// <summary>Екранування файлів .properties: \\ \: \uXXXX.</summary>
        public static string Unescape(string value)
        {
            var b = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] != '\\' || i + 1 >= value.Length) { b.Append(value[i]); continue; }
                char next = value[++i];
                int code;
                if (next == 'u' && i + 4 < value.Length && int.TryParse(value.Substring(i + 1, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                {
                    b.Append((char)code);
                    i += 4;
                }
                else b.Append(next);
            }
            return b.ToString();
        }

        static FileStream OpenShared(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }

        static string ReadShared(string path)
        {
            using (var reader = new StreamReader(OpenShared(path), Encoding.UTF8)) return reader.ReadToEnd();
        }

        // ---------------- профілі ----------------

        List<GameProfile> Profiles(Dictionary<string, bool> roots, CancellationToken cancel)
        {
            var result = new List<GameProfile>();
            foreach (var root in roots)
            {
                cancel.ThrowIfCancellationRequested();
                if (Scanning != null) Scanning(root.Key);
                if (HasData(root.Key)) result.Add(Describe(root.Key, root.Key, null, root.Value));
                // окремі папки версій (TLauncher) та "home/..." (Legacy Launcher)
                foreach (var group in new[] { "versions", "home" })
                    foreach (var dir in SubFolders(Path.Combine(root.Key, group)))
                    {
                        cancel.ThrowIfCancellationRequested();
                        if (HasData(dir)) result.Add(Describe(dir, root.Key, group == "versions" ? Path.GetFileName(dir) : null, root.Value));
                    }
            }
            return result.OrderByDescending(p => p.LastPlayed ?? DateTime.MinValue).ThenBy(p => p.Folder, StringComparer.OrdinalIgnoreCase).ToList();
        }

        static IEnumerable<string> SubFolders(string dir)
        {
            try
            {
                if (!Directory.Exists(dir)) return new string[0];
                return new DirectoryInfo(dir).GetDirectories().Where(d => (d.Attributes & FileAttributes.ReparsePoint) == 0).Select(d => d.FullName).ToList();
            }
            catch (IOException) { return new string[0]; }
            catch (UnauthorizedAccessException) { return new string[0]; }
        }

        static bool HasData(string dir)
        {
            try
            {
                return File.Exists(Path.Combine(dir, "options.txt")) ||
                    Contents.Any(c => Directory.Exists(Path.Combine(dir, c)) && Directory.EnumerateFileSystemEntries(Path.Combine(dir, c)).Any());
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static GameProfile Describe(string folder, string root, string versionId, bool tlauncher)
        {
            var home = !Storage.Same(folder, root) && versionId == null;
            var profile = new GameProfile
            {
                Folder = folder, Root = root, FromTLauncher = tlauncher,
                Name = versionId ?? (home ? "home/" + Path.GetFileName(folder) : Path.GetFileName(folder)),
            };
            if (profile.Name.Length == 0) profile.Name = folder;
            if (versionId != null) FromVersion(profile, root, versionId);
            FromLog(profile);
            profile.LastPlayed = LastPlayed(folder);
            return profile;
        }

        static readonly Regex McNumber = new Regex(@"(?<![\d.])(1\.\d{1,2}(\.\d{1,2})?|2[6-9]\.\d{1,2}(\.\d{1,2})?)(?![\d.])");

        static void FromVersion(GameProfile profile, string root, string id)
        {
            var libraries = "";
            var version = "";
            try
            {
                var path = Path.Combine(profile.Folder, id + ".json");
                if (File.Exists(path) && new FileInfo(path).Length < 8 << 20)
                {
                    var json = Json.ParseObject(ReadShared(path));
                    libraries = string.Join(" ", json.Objs("libraries").Select(l => l.Str("name"))).ToLowerInvariant();
                    version = json.Str("inheritsFrom");
                    if (version.Length == 0 && McNumber.IsMatch(json.Str("jar"))) version = McNumber.Match(json.Str("jar")).Value;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (FormatException) { }
            var low = id.ToLowerInvariant();
            if (version.Length == 0)
            {
                var m = McNumber.Match(id);
                if (m.Success) version = m.Value;
                else if (low.StartsWith("neoforge-", StringComparison.Ordinal)) version = VersionCatalog.NeoForgeMinecraft(id.Substring("neoforge-".Length));
            }
            profile.Version = version;
            if (libraries.IndexOf("net.neoforged", StringComparison.Ordinal) >= 0 || low.IndexOf("neoforge", StringComparison.Ordinal) >= 0) profile.Loader = "neoforge";
            else if (libraries.IndexOf("fabric-loader", StringComparison.Ordinal) >= 0 || low.IndexOf("fabric", StringComparison.Ordinal) >= 0) profile.Loader = "fabric";
            else if (libraries.IndexOf("quilt-loader", StringComparison.Ordinal) >= 0 || low.IndexOf("quilt", StringComparison.Ordinal) >= 0) profile.Loader = "quilt";
            else if (libraries.IndexOf("net.minecraftforge:", StringComparison.Ordinal) >= 0 || low.IndexOf("forge", StringComparison.Ordinal) >= 0) profile.Loader = "forge";
            else if (libraries.IndexOf("optifine", StringComparison.Ordinal) >= 0 || low.IndexOf("optifine", StringComparison.Ordinal) >= 0) profile.Loader = "optifine";
            else if (version.Length > 0) profile.Loader = "vanilla";
        }

        /// <summary>Версія та завантажувач із перших рядків latest.log - те, що запускали насправді.</summary>
        static void FromLog(GameProfile profile)
        {
            var path = Path.Combine(Path.Combine(profile.Folder, "logs"), "latest.log");
            if (!File.Exists(path)) return;
            var head = new StringBuilder();
            try
            {
                using (var reader = new StreamReader(OpenShared(path), Encoding.UTF8))
                {
                    var buffer = new char[65536];
                    head.Append(buffer, 0, reader.ReadBlock(buffer, 0, buffer.Length));
                }
            }
            catch (IOException) { return; }
            catch (UnauthorizedAccessException) { return; }
            var text = head.ToString();
            var fabric = Regex.Match(text, @"Loading Minecraft (\S+) with (Fabric|Quilt) Loader");
            var mc = Regex.Match(text, @"--fml\.mcVersion, (\d[\d.]+)");
            var old = Regex.Match(text, @"Forge Mod Loader version \S+ for Minecraft (\d[\d.]+)");
            string version = "", loader = "";
            if (fabric.Success) { version = fabric.Groups[1].Value; loader = fabric.Groups[2].Value.ToLowerInvariant(); }
            else if (mc.Success)
            {
                version = mc.Groups[1].Value.TrimEnd('.');
                loader = text.IndexOf("--fml.neoForgeVersion", StringComparison.Ordinal) >= 0 ? "neoforge" : "forge";
            }
            else if (old.Success) { version = old.Groups[1].Value.TrimEnd('.'); loader = "forge"; }
            if (version.Length > 0) profile.Version = version;
            if (loader.Length > 0) profile.Loader = loader;
        }

        /// <summary>Найпізніша дата з журналів гри та level.dat світів. Час зміни інших файлів ненадійний.</summary>
        public static DateTime? LastPlayed(string folder)
        {
            DateTime? best = null;
            Action<DateTime> consider = time =>
            {
                if (time.Year < 2009 || time > DateTime.Now.AddDays(1)) return;
                if (best == null || time > best) best = time;
            };
            try
            {
                var logs = Path.Combine(folder, "logs");
                if (Directory.Exists(logs))
                {
                    var latest = Path.Combine(logs, "latest.log");
                    if (File.Exists(latest)) consider(File.GetLastWriteTime(latest));
                    foreach (var file in Directory.EnumerateFiles(logs, "*.log.gz").Take(5000))
                    {
                        DateTime day;
                        var name = Path.GetFileName(file);
                        if (name.Length > 10 && DateTime.TryParseExact(name.Substring(0, 10), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out day))
                            consider(day);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            foreach (var world in SubFolders(Path.Combine(folder, "saves")).Take(500))
            {
                var level = Path.Combine(world, "level.dat");
                if (!File.Exists(level)) continue;
                var inside = LevelLastPlayed(level);
                if (inside != null) consider(inside.Value);
                else
                    try { consider(File.GetLastWriteTime(level)); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
            return best;
        }

        /// <summary>Тег LastPlayed (мілісекунди) з level.dat (gzip NBT).</summary>
        public static DateTime? LevelLastPlayed(string path)
        {
            try
            {
                using (var zip = new GZipStream(OpenShared(path), CompressionMode.Decompress))
                using (var memory = new MemoryStream())
                {
                    var buffer = new byte[65536];
                    int n;
                    while (memory.Length < 8 << 20 && (n = zip.Read(buffer, 0, buffer.Length)) > 0) memory.Write(buffer, 0, n);
                    var data = memory.ToArray();
                    var tag = new byte[] { 4, 0, 10 }.Concat(Encoding.ASCII.GetBytes("LastPlayed")).ToArray();
                    for (int i = 0; i + tag.Length + 8 <= data.Length; i++)
                    {
                        int j = 0;
                        while (j < tag.Length && data[i + j] == tag[j]) j++;
                        if (j < tag.Length) continue;
                        long ms = 0;
                        for (int k = 0; k < 8; k++) ms = (ms << 8) | data[i + tag.Length + k];
                        if (ms <= 0 || ms > 4102444800000L) return null;
                        return new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(ms).ToLocalTime();
                    }
                }
            }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
            return null;
        }
    }
}
