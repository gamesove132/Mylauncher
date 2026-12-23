using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    /// <summary>Панорама головного меню з уже встановленого клієнта (лише читання).</summary>
    public static class Panorama
    {
        public static string ClientJar(string gameDir, string id, int depth = 0)
        {
            if (!VersionCatalog.IsSafeId(id)) return null;
            var jar = GameInstaller.JarPath(gameDir, id);
            if (File.Exists(jar) && new FileInfo(jar).Length > 0) return jar;
            if (depth >= 3) return null;
            try
            {
                var parent = Json.ReadFile(VersionCatalog.JsonPath(gameDir, id)).Str("inheritsFrom", null);
                return parent == null || parent == id ? null : ClientJar(gameDir, parent, depth + 1);
            }
            catch (IOException) { return null; }
            catch (FormatException) { return null; }
        }

        /// <summary>PNG лівої, передньої та правої граней або null.</summary>
        public static List<byte[]> Faces(string gameDir, string id)
        {
            var jar = ClientJar(gameDir, id);
            if (jar == null) return null;
            var faces = new List<byte[]>();
            try
            {
                using (var zip = ZipFile.OpenRead(jar))
                    foreach (var n in new[] { 3, 0, 1 })
                    {
                        var entry = zip.GetEntry("assets/minecraft/textures/gui/title/background/panorama_" + n + ".png");
                        if (entry == null || entry.Length > 16 << 20) return null;
                        using (var s = entry.Open())
                        using (var m = new MemoryStream()) { s.CopyTo(m); faces.Add(m.ToArray()); }
                    }
            }
            catch (IOException) { return null; }
            catch (InvalidDataException) { return null; }
            return faces;
        }
    }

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
