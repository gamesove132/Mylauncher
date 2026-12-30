using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;

namespace MyLauncher.Java
{
    public class JavaInfo
    {
        public int Major;
        public bool Is64Bit = true;
        /// <summary>IBM/Semeru: не розуміє параметрів HotSpot.</summary>
        public bool OpenJ9;

        /// <summary>Розбирає вивід java -XshowSettings:properties -version.</summary>
        public static JavaInfo Parse(string output, bool osIs64Bit)
        {
            var info = new JavaInfo { Major = JavaLocator.ParseMajor(output), Is64Bit = osIs64Bit };
            var model = Regex.Match(output ?? "", @"sun\.arch\.data\.model\s*=\s*(\d+)");
            if (model.Success) info.Is64Bit = model.Groups[1].Value == "64";
            else if ((output ?? "").IndexOf("64-Bit", StringComparison.OrdinalIgnoreCase) >= 0) info.Is64Bit = true;
            else if (Regex.IsMatch(output ?? "", @"(Client|Server) VM")) info.Is64Bit = false;
            info.OpenJ9 = (output ?? "").IndexOf("OpenJ9", StringComparison.OrdinalIgnoreCase) >= 0;
            return info;
        }

        /// <summary>Файл з відомостями про перевірені Java; null - не запам'ятовувати.</summary>
        public static string CacheFile;

        /// <returns>Major = 0, якщо Java не запустилась</returns>
        public static JavaInfo Inspect(string java)
        {
            var stamp = Stamp(java);
            var cache = stamp == null ? null : ReadCache();
            var saved = cache == null ? null : cache.Obj(java);
            if (saved != null && saved.Str("stamp") == stamp)
                return new JavaInfo { Major = (int)saved.Long("major"), Is64Bit = saved.Bool("x64"), OpenJ9 = saved.Bool("openj9") };
            var result = Run(java);
            if (cache != null && result.Major > 0)
            {
                cache[java] = JObj.Of("stamp", stamp, "major", result.Major, "x64", result.Is64Bit, "openj9", result.OpenJ9);
                try { Files.WriteText(CacheFile, Json.Write(cache)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        /// <summary>Розмір і час зміни файлу; null для «javaw.exe» з PATH (невідомо, що саме запуститься).</summary>
        static string Stamp(string java)
        {
            if (CacheFile == null || !Path.IsPathRooted(java)) return null;
            var file = new FileInfo(java);
            return file.Exists ? file.Length + "/" + file.LastWriteTimeUtc.Ticks : null;
        }

        static JObj ReadCache()
        {
            try { if (File.Exists(CacheFile)) return Json.ReadFile(CacheFile); }
            catch (FormatException) { }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return new JObj();
        }

        static JavaInfo Run(string java)
        {
            try
            {
                var exe = java.EndsWith("javaw.exe", StringComparison.OrdinalIgnoreCase) ? java.Substring(0, java.Length - 5) + ".exe" : java;
                var info = new ProcessStartInfo(exe, "-XshowSettings:properties -version")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true,
                };
                using (var process = Process.Start(info))
                {
                    var output = process.StandardOutput.ReadToEndAsync();
                    var error = process.StandardError.ReadToEnd();
                    if (!process.WaitForExit(10000)) process.Kill();
                    return Parse(error + output.Result, Platform.Is64Bit);
                }
            }
            catch (Win32Exception) { return new JavaInfo { Is64Bit = Platform.Is64Bit }; }
            catch (InvalidOperationException) { return new JavaInfo { Is64Bit = Platform.Is64Bit }; }
        }
    }

    public class JvmPlan
    {
        public List<string> Args = new List<string>();
        /// <summary>Що прибрано чи змінено і чому - для журналу.</summary>
        public List<string> Notes = new List<string>();
        public int HeapMb;
    }

    public static class JvmOptimizer
    {
        class Obsolete
        {
            public string Pattern;
            public int From, Until = int.MaxValue;
            public Obsolete(string pattern, int from, int until = int.MaxValue) { Pattern = pattern; From = from; Until = until; }
        }

        /// <summary>Параметр прибирається, якщо версія Java у межах [From; Until].</summary>
        static readonly Obsolete[] Rules =
        {
            new Obsolete(@"^-XX:[+-]UseConcMarkSweepGC$", 14), new Obsolete(@"^-XX:[+-]?CMS", 14), new Obsolete(@"^-XX:[+-]UseParNewGC$", 10),
            new Obsolete(@"^-Xincgc$", 9), new Obsolete(@"^-XX:(Max)?PermSize=", 8), new Obsolete(@"^-XX:[+-]AggressiveOpts$", 12),
            new Obsolete(@"^-XX:[+-]UseFastAccessorMethods$", 11), new Obsolete(@"^-XX:[+-]UseBiasedLocking$", 18),
            new Obsolete(@"^-d(32|64)$", 10), new Obsolete(@"^-XX:[+-]ZGenerational$", 24), new Obsolete(@"^-XX:[+-]ZGenerational$", 0, 20),
            new Obsolete(@"^-XX:\+UseZGC$", 0, 14), new Obsolete(@"^--(add-opens|add-exports|add-modules|enable-preview|enable-native-access)", 0, 8),
        };

        public static int ParseSizeMb(string value)
        {
            var m = Regex.Match(value ?? "", @"^(\d{1,9})([kKmMgG]?)$");
            if (!m.Success) return 0;
            double n = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var unit = m.Groups[2].Value.ToLowerInvariant();
            var mb = unit == "g" ? n * 1024 : unit == "m" ? n : unit == "k" ? n / 1024 : n / (1024 * 1024);
            return (int)Math.Min(int.MaxValue, mb);
        }

        static bool IsGcChoice(string a) { return a.StartsWith("-XX:+Use") && a.EndsWith("GC"); }

        /// <param name="maxHeapGb">скільки пам'яті цей комп'ютер і ця Java можуть віддати грі</param>
        public static JvmPlan Build(int ramGb, string profile, string extra, JavaInfo java, int cores, int maxHeapGb)
        {
            var plan = new JvmPlan();
            var major = java == null || java.Major <= 0 ? 8 : java.Major;
            var is64 = java == null || java.Is64Bit;
            var more = new List<string>();
            foreach (var a in CommandLine.Split(extra))
            {
                if (Rules.Any(r => major >= r.From && major <= r.Until && Regex.IsMatch(a, r.Pattern)))
                    plan.Notes.Add(I18n.T("Прибрано параметр {arg}: Java {v} його не підтримує.", "arg", a, "v", major));
                else more.Add(a);
            }

            // захист від надмірного виділення пам'яті, в тому числі заданого вручну
            int limitMb = Math.Max(1, is64 ? maxHeapGb : 1) * 1024;
            int heapMb = Math.Max(1, ramGb) * 1024;
            var manual = more.LastOrDefault(a => a.StartsWith("-Xmx"));
            if (manual != null && ParseSizeMb(manual.Substring(4)) > 0) heapMb = ParseSizeMb(manual.Substring(4));
            if (heapMb > limitMb)
            {
                plan.Notes.Add(I18n.T("Пам'ять обмежено до {n} МБ: більше цей комп'ютер або ця Java не витримають.", "n", limitMb));
                heapMb = limitMb;
                manual = null;
                more.RemoveAll(a => a.StartsWith("-Xmx"));
            }
            plan.HeapMb = heapMb;
            var xms = more.LastOrDefault(a => a.StartsWith("-Xms"));
            if (xms != null && ParseSizeMb(xms.Substring(4)) > heapMb) { more.RemoveAll(a => a.StartsWith("-Xms")); xms = null; }

            if (manual == null) plan.Args.Add(heapMb % 1024 == 0 ? "-Xmx" + heapMb / 1024 + "G" : "-Xmx" + heapMb + "M");
            if (xms == null)
            {
                var start = (profile == "max" || profile == "auto") && heapMb >= 4096 ? 1024 : Math.Min(512, heapMb);
                plan.Args.Add(start == 1024 ? "-Xms1G" : "-Xms" + start + "M");
            }

            var effective = profile;
            if (profile == "auto") effective = !is64 || heapMb <= 1536 || cores <= 2 ? "low" : "max";
            if (!is64 && effective == "max") effective = "low";
            bool ownGc = more.Any(IsGcChoice);
            if ((java == null || !java.OpenJ9) && effective != "standard")
            {
                plan.Args.Add("-XX:-UsePerfData");
                if (effective == "low" && !ownGc) plan.Args.Add("-XX:+UseSerialGC");
                if (effective == "max")
                {
                    plan.Args.Add("-XX:+DisableExplicitGC");
                    if (!ownGc)
                        plan.Args.AddRange(new[]
                        {
                            "-XX:+UnlockExperimentalVMOptions", "-XX:+UseG1GC", "-XX:+ParallelRefProcEnabled", "-XX:MaxGCPauseMillis=50",
                            "-XX:G1NewSizePercent=20", "-XX:G1ReservePercent=20", "-XX:G1HeapRegionSize=" + (heapMb >= 4096 ? "16M" : "8M"),
                        });
                }
            }
            plan.Args.AddRange(more);
            return plan;
        }
    }
}
