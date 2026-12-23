using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using MyLauncher.Core;

namespace MyLauncher.Versions
{
    public static class Rules
    {
        /// <summary>Правила allow/disallow з JSON версії (як у minecraft-launcher-lib).</summary>
        public static bool Allowed(List<object> rules, ICollection<string> features = null)
        {
            foreach (var rule in rules.OfType<JObj>())
            {
                bool allow = rule.Str("action") == "allow";
                if (!Matches(rule, features)) { if (allow) return false; }
                else if (!allow) return false;
            }
            return true;
        }

        static bool Matches(JObj rule, ICollection<string> features)
        {
            var os = rule.Obj("os");
            if (os != null)
            {
                var name = os.Str("name", null);
                if (name != null && name != Platform.McOsName) return false;
                var arch = os.Str("arch", null);
                if (arch == "x86" && Platform.Is64Bit) return false;
                var version = os.Str("version", null);
                if (version != null && !Regex.IsMatch(Platform.OsVersion.Major + "." + Platform.OsVersion.Minor, version)) return false;
            }
            var wanted = rule.Obj("features");
            if (wanted != null)
                foreach (var f in wanted.Keys)
                    if (features == null || !features.Contains(f)) return false;
            return true;
        }
    }

    public static class Library
    {
        /// <summary>"group:artifact:version[:classifier][@ext]" -> "group/artifact/version/artifact-version[-classifier].ext"</summary>
        public static string MavenPath(string name)
        {
            var ext = "jar";
            int at = name.IndexOf('@');
            if (at >= 0) { ext = name.Substring(at + 1); name = name.Substring(0, at); }
            var p = name.Split(':');
            if (p.Length < 3) throw new FormatException("Некоректна бібліотека: " + name);
            var file = p[1] + "-" + p[2] + string.Concat(p.Skip(3).Select(x => "-" + x)) + "." + ext;
            return p[0].Replace('.', '/') + "/" + p[1] + "/" + p[2] + "/" + file;
        }

        public static string FullPath(string gameDir, string name) { return Files.SafeCombine(Path.Combine(gameDir, "libraries"), MavenPath(name)); }

        /// <summary>Класифікатор нативної бібліотеки старого формату або "".</summary>
        public static string NativeClassifier(JObj lib)
        {
            var natives = lib.Obj("natives");
            if (natives == null) return "";
            return natives.Str(Platform.McOsName).Replace("${arch}", Platform.Is64Bit ? "64" : "32");
        }

        public static string NativePath(string gameDir, JObj lib, string native)
        {
            var downloads = lib.Obj("downloads");
            var cls = downloads == null ? null : downloads.Obj("classifiers");
            var entry = cls == null ? null : cls.Obj(native);
            var path = entry == null ? null : entry.Str("path", null);
            return path != null ? Files.SafeCombine(Path.Combine(gameDir, "libraries"), path) : FullPath(gameDir, lib.Str("name") + ":" + native);
        }

        /// <summary>Шлях основного jar бібліотеки: явний downloads.artifact.path або з назви Maven.</summary>
        public static string ArtifactPath(string gameDir, JObj lib)
        {
            var downloads = lib.Obj("downloads");
            var artifact = downloads == null ? null : downloads.Obj("artifact");
            var path = artifact == null ? null : artifact.Str("path", null);
            return path != null ? Files.SafeCombine(Path.Combine(gameDir, "libraries"), path) : FullPath(gameDir, lib.Str("name"));
        }
    }
}
