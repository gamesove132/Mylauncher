using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    /// <summary>Імпорт із TLauncher читає лише нікнейми.</summary>
    public static class TLauncherImport
    {
        static readonly Regex Nick = new Regex("^[A-Za-z0-9_]{3,16}$");
        static readonly string[] Keys = { "username", "displayName", "nickname" };

        public static List<string> FindFiles()
        {
            var root = Environment.GetFolderPath(Platform.IsWindows ? Environment.SpecialFolder.ApplicationData : Environment.SpecialFolder.UserProfile);
            var result = new List<string>();
            foreach (var dir in new[] { ".minecraft", ".tlauncher", "TLauncher", Path.Combine(".tlauncher", "legacy") }.Select(d => Path.Combine(root, d)))
            {
                try
                {
                    if (!Directory.Exists(dir)) continue;
                    result.AddRange(Directory.GetFiles(dir).Where(f =>
                    {
                        var n = Path.GetFileName(f).ToLowerInvariant();
                        return n.Contains("tlauncher") && (n.EndsWith(".json") || n.EndsWith(".properties"));
                    }));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        static void Walk(object node, List<string> found)
        {
            var obj = node as JObj;
            var list = node as List<object>;
            if (obj != null)
                foreach (var kv in obj)
                {
                    if (Keys.Contains(kv.Key) && kv.Value is string) found.Add((string)kv.Value);
                    else Walk(kv.Value, found);
                }
            else if (list != null)
                foreach (var v in list) Walk(v, found);
        }

        public static List<string> ParseFile(string path)
        {
            var raw = new List<string>();
            try
            {
                if (new FileInfo(path).Length > 8 << 20) return raw;
                var text = File.ReadAllText(path, Encoding.UTF8);
                if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) Walk(Json.Parse(text), raw);
                else
                    foreach (var line in text.Split('\n'))
                    {
                        int eq = line.IndexOf('=');
                        if (eq < 0) continue;
                        var key = line.Substring(0, eq).Trim().ToLowerInvariant();
                        if (Keys.Any(k => key.EndsWith(k.ToLowerInvariant()))) raw.Add(line.Substring(eq + 1));
                    }
            }
            catch (IOException) { }
            catch (FormatException) { }
            catch (UnauthorizedAccessException) { }
            return raw.Select(n => n.Trim()).Where(n => Nick.IsMatch(n)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
