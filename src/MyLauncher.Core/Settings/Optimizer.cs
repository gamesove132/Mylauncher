using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Settings
{
    /// <summary>options.txt гри (рядки "ключ:значення").</summary>
    public static class GameOptions
    {
        public static List<string> Read(string gameDir)
        {
            var path = Path.Combine(gameDir, "options.txt");
            return File.Exists(path) ? File.ReadAllLines(path, Encoding.UTF8).ToList() : new List<string>();
        }

        public static void Save(string gameDir, IList<string> lines)
        {
            Files.WriteText(Path.Combine(gameDir, "options.txt"), string.Join("\n", lines) + "\n");
        }

        /// <summary>Оновлює або додає ключі, решту не чіпає.</summary>
        public static void Write(string gameDir, IList<KeyValuePair<string, string>> options)
        {
            var lines = Read(gameDir);
            var done = new HashSet<string>();
            for (int i = 0; i < lines.Count; i++)
            {
                var key = lines[i].Split(new[] { ':' }, 2)[0];
                foreach (var o in options)
                    if (o.Key == key) { lines[i] = key + ":" + o.Value; done.Add(key); }
            }
            lines.AddRange(options.Where(o => !done.Contains(o.Key)).Select(o => o.Key + ":" + o.Value));
            Save(gameDir, lines);
        }
    }

    public static class Optimizer
    {
        /// <summary>Режими FPS Boost.</summary>
        public static readonly string[] BoostLevels = { "low", "medium", "extreme" };

        public static bool IsBoost(string level) { return BoostLevels.Contains(level); }

        static string Current(IList<string> lines, string key)
        {
            var line = (lines ?? new string[0]).LastOrDefault(l => l.StartsWith(key + ":", StringComparison.Ordinal));
            return line == null ? null : line.Substring(key.Length + 1).Trim();
        }

        /// <summary>Режими лише зменшують навантаження: те, що гравець уже поставив нижче, не піднімається.</summary>
        static List<KeyValuePair<string, string>> Boost(string baseVersion, string level, IList<string> current)
        {
            int minor = VersionCatalog.MinorVersion(baseVersion);
            var o = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (k, v) => o.Add(new KeyValuePair<string, string>(k, v));
            Action<string, int, int> atMost = (k, max, fallback) =>
            {
                int now;
                if (!int.TryParse(Current(current, k), out now)) now = fallback;
                add(k, Math.Min(now, max).ToString());
            };
            Action<int> particles = least =>
            {
                int now;
                int.TryParse(Current(current, "particles"), out now);
                add("particles", Math.Max(now, least).ToString());
            };
            int rank = Array.IndexOf(BoostLevels, level);
            atMost("renderDistance", rank == 0 ? 12 : rank == 1 ? 8 : 5, 12);
            if (minor >= 18) atMost("simulationDistance", rank == 0 ? 10 : rank == 1 ? 6 : 5, 12);
            add("enableVsync", "false");
            add("maxFps", "260");
            if (rank == 0) return o;

            particles(rank == 1 ? 1 : 2);
            add("entityShadows", "false");
            atMost("mipmapLevels", rank == 1 ? 2 : 0, 4);
            var clouds = rank == 1 ? "\"fast\"" : "false";
            if (minor <= 8) add("clouds", "false");
            else add("renderClouds", rank == 1 && Current(current, "renderClouds") != null && Current(current, "renderClouds").Contains("false") ? "false" : clouds);
            if (minor >= 16) atMost("biomeBlendRadius", rank == 1 ? 1 : 0, 2);
            if (rank == 1) return o;

            if (minor <= 12) add("ao", "0");
            else if (minor >= 19) add("ao", "false");
            if (minor <= 15) { add("fancyGraphics", "false"); add("useVbo", "true"); }
            else add("graphicsMode", "0");
            if (minor >= 16) add("entityDistanceScaling", "0.75");
            return o;
        }

        public static List<KeyValuePair<string, string>> Options(string baseVersion, string level, IList<string> current = null)
        {
            if (IsBoost(level)) return Boost(baseVersion, level, current);
            int minor = VersionCatalog.MinorVersion(baseVersion);
            var o = new List<KeyValuePair<string, string>>();
            Action<string, string> add = (k, v) => o.Add(new KeyValuePair<string, string>(k, v));
            if (level == "high")
            {
                add("renderDistance", "16"); add("particles", "0"); add("enableVsync", "true"); add("entityShadows", "true"); add("mipmapLevels", "4");
                if (minor <= 12) add("ao", "2");
                if (minor <= 15) add("fancyGraphics", "true"); else add("graphicsMode", "1");
                if (minor >= 18) add("simulationDistance", "12");
                return o;
            }
            if (level == "boost")
            {
                add("renderDistance", "6"); add("particles", "2"); add("enableVsync", "false"); add("maxFps", "260");
                add("entityShadows", "false"); add("mipmapLevels", "0");
                if (minor <= 8) add("clouds", "false"); else add("renderClouds", "false");
                if (minor <= 12) add("ao", "0");
                if (minor <= 15) { add("fancyGraphics", "false"); add("useVbo", "true"); }
                else { add("graphicsMode", "0"); add("biomeBlendRadius", "0"); add("entityDistanceScaling", "0.75"); }
                if (minor >= 18) add("simulationDistance", "5");
                return o;
            }
            bool max = level == "max";
            add("renderDistance", max ? "4" : "6"); add("particles", max ? "2" : "1"); add("enableVsync", "false");
            add("entityShadows", "false"); add("mipmapLevels", max ? "0" : "1"); add("snooperEnabled", "false");
            if (minor <= 12) add("ao", "0");
            if (minor <= 15) { add("fancyGraphics", "false"); add("useVbo", "true"); }
            else { add("graphicsMode", "0"); add("biomeBlendRadius", "0"); }
            if (minor <= 8) add("clouds", "false");
            if (minor >= 16 && max) add("entityDistanceScaling", "0.5");
            if (minor >= 18) add("simulationDistance", max ? "5" : "8");
            return o;
        }

        public static string ProfileFor(string level) { return IsBoost(level) ? "auto" : level == "max" ? "max" : level == "high" || level == "boost" ? "standard" : "low"; }

        static string BackupPath(string gameDir) { return Path.Combine(gameDir, "optimizer_backup.json"); }
        public static bool HasBackup(string gameDir) { return File.Exists(BackupPath(gameDir)); }

        /// <summary>Перша копія зберігає стан ДО оптимізації й надалі не перезаписується.</summary>
        public static void Apply(string gameDir, Config cfg, string baseVersion, string level)
        {
            if (!HasBackup(gameDir))
            {
                var options = Path.Combine(gameDir, "options.txt");
                Files.WriteText(BackupPath(gameDir), Json.Write(JObj.Of(
                    "options_txt", File.Exists(options) ? File.ReadAllText(options, Encoding.UTF8) : null,
                    "cfg", JObj.Of("jvm_profile", cfg.JvmProfile, "auto_ram", cfg.AutoRam, "high_priority", cfg.HighPriority, "close_on_launch", cfg.CloseOnLaunch, "opt_level", cfg.OptLevel, "ram_gb", cfg.RamGb))));
            }
            else
            {
                // копія від старішої версії лаунчера не знала про пам'ять
                var data = Json.ReadFile(BackupPath(gameDir));
                if (data.Get("applied") == null) { data["applied"] = true; Files.WriteText(BackupPath(gameDir), Json.Write(data)); }
                var old = data.Obj("cfg");
                if (old != null && old.Get("ram_gb") == null)
                {
                    old["ram_gb"] = cfg.RamGb;
                    Files.WriteText(BackupPath(gameDir), Json.Write(data));
                }
            }
            var changes = Options(baseVersion, level, GameOptions.Read(gameDir));
            Remember(gameDir, changes.Select(c => c.Key));
            GameOptions.Write(gameDir, changes);
            cfg.JvmProfile = ProfileFor(level);
            if (!IsBoost(level))
            {
                cfg.HighPriority = level == "max" || level == "boost";
                cfg.CloseOnLaunch = true;
            }
            cfg.OptLevel = level;
        }

        /// <summary>Запам'ятовує, які саме ключі міняв лаунчер: відкат не зачепить решту налаштувань гравця.</summary>
        static void Remember(string gameDir, IEnumerable<string> keys)
        {
            var data = Json.ReadFile(BackupPath(gameDir));
            // копія від 2.6 без списку ключів відновлює файл цілком, як і раніше
            if (data.Get("keys") == null && data.Get("applied") != null) return;
            data["applied"] = true;
            data["keys"] = data.Arr("keys").OfType<string>().Union(keys).Cast<object>().ToList();
            Files.WriteText(BackupPath(gameDir), Json.Write(data));
        }

        static void RestoreOptions(string path, string original, ICollection<string> keys)
        {
            if (keys.Count == 0 || !File.Exists(path))
            {
                if (original == null) File.Delete(path);
                else Files.WriteText(path, original);
                return;
            }
            Func<string, string> key = line => line.Split(new[] { ':' }, 2)[0];
            var before = new Dictionary<string, string>();
            foreach (var line in (original ?? "").Replace("\r", "").Split('\n').Where(l => l.Length > 0)) before[key(line)] = line;
            var result = new List<string>();
            var seen = new HashSet<string>();
            foreach (var line in File.ReadAllLines(path, Encoding.UTF8))
            {
                var k = key(line);
                seen.Add(k);
                if (!keys.Contains(k)) result.Add(line);
                else if (before.ContainsKey(k)) result.Add(before[k]);
            }
            result.AddRange(keys.Where(k => !seen.Contains(k) && before.ContainsKey(k)).Select(k => before[k]));
            if (result.Count == 0 && original == null) File.Delete(path);
            else Files.WriteText(path, string.Join("\n", result) + "\n");
        }

        public static bool Restore(string gameDir, Config cfg)
        {
            if (!HasBackup(gameDir)) return false;
            var data = Json.ReadFile(BackupPath(gameDir));
            var options = Path.Combine(gameDir, "options.txt");
            RestoreOptions(options, data.Get("options_txt") as string, data.Arr("keys").OfType<string>().ToList());
            var saved = data.Obj("cfg") ?? new JObj();
            cfg.JvmProfile = saved.Str("jvm_profile", cfg.JvmProfile);
            cfg.HighPriority = saved.Bool("high_priority", cfg.HighPriority);
            cfg.CloseOnLaunch = saved.Bool("close_on_launch", cfg.CloseOnLaunch);
            cfg.OptLevel = "";
            cfg.RamGb = (int)saved.Long("ram_gb", cfg.RamGb);
            cfg.AutoRam = saved.Bool("auto_ram", false);
            cfg.FpsBoostMods = false;
            File.Delete(BackupPath(gameDir));
            return true;
        }

        public static int RecommendedRam(double totalGb, int maxAllowed, bool modded)
        {
            if (totalGb <= 0) return Math.Min(2, maxAllowed);
            int value = totalGb < 6 ? 2 : totalGb < 12 ? 3 : totalGb < 24 ? 4 : 6;
            return Math.Max(1, Math.Min(maxAllowed, value + (modded ? 1 : 0)));
        }

        /// <summary>Системі лишаємо ~1.5 ГБ; 32-бітній Java більше 1 ГБ не дати надійно.</summary>
        public static int MaxAllowedRam(double totalGb, bool is64Bit)
        {
            int max = totalGb <= 0 ? 4 : Math.Max(1, Math.Min(16, (int)(totalGb - 1.5)));
            return is64Bit ? max : 1;
        }
    }

    /// <summary>Копії налаштувань. accounts.json (токени) навмисно не входить.</summary>
    public static class Backup
    {
        static readonly string[] GameFiles = { "options.txt", "servers.json", "optimizer_backup.json" };

        public static string Create(string gameDir, string configPath, string tag = "manual")
        {
            var folder = Path.Combine(gameDir, "backups");
            Directory.CreateDirectory(folder);
            var stem = "settings-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + tag;
            var target = Path.Combine(folder, stem + ".zip");
            for (int n = 2; File.Exists(target); n++) target = Path.Combine(folder, stem + "~" + n + ".zip");
            using (var zip = ZipFile.Open(target, ZipArchiveMode.Create))
            {
                if (File.Exists(configPath)) zip.CreateEntryFromFile(configPath, "launcher_config.json");
                foreach (var name in GameFiles)
                    if (File.Exists(Path.Combine(gameDir, name))) zip.CreateEntryFromFile(Path.Combine(gameDir, name), name);
            }
            return target;
        }

        /// <summary>Відновлює лише відомі файли; спершу зберігає поточний стан.</summary>
        public static int Restore(string gameDir, string configPath, string archive)
        {
            var data = new Dictionary<string, byte[]>();
            using (var zip = ZipFile.OpenRead(archive))
                foreach (var name in GameFiles.Concat(new[] { "launcher_config.json" }))
                {
                    var entry = zip.GetEntry(name);
                    if (entry == null || entry.Length > 4 << 20) continue;
                    using (var s = entry.Open())
                    using (var m = new MemoryStream()) { s.CopyTo(m); data[name] = m.ToArray(); }
                }
            if (data.Count == 0) throw new InvalidDataException("empty backup");
            Create(gameDir, configPath, "before-restore");
            foreach (var kv in data)
                Files.WriteAtomic(kv.Key == "launcher_config.json" ? configPath : Path.Combine(gameDir, kv.Key), kv.Value);
            return data.Count;
        }
    }
}
