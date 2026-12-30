using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace MyLauncher.Core
{
    public static class Platform
    {
        public static bool IsWindows { get { return Path.DirectorySeparatorChar == '\\'; } }
        public static bool Is64Bit { get { return Environment.Is64BitOperatingSystem; } }
        static Version osVersion;
        /// <summary>Справжня версія системи: Environment.OSVersion у .NET Framework без маніфесту бачить Windows 10 як 6.2.</summary>
        public static Version OsVersion { get { return osVersion ?? (osVersion = ReadOsVersion()); } }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct VersionInfo
        {
            public int Size, Major, Minor, Build, PlatformId;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string ServicePack;
        }

        [DllImport("ntdll.dll", CharSet = CharSet.Unicode)]
        static extern int RtlGetVersion(ref VersionInfo info);

        static Version ReadOsVersion()
        {
            if (IsWindows)
            {
                var info = new VersionInfo();
                info.Size = Marshal.SizeOf(typeof(VersionInfo));
                if (RtlGetVersion(ref info) == 0) return new Version(info.Major, info.Minor, info.Build);
            }
            return Environment.OSVersion.Version;
        }
        public static bool IsWindows10OrNewer { get { return IsWindows && OsVersion.Major >= 10; } }
        public static bool IsWindows7 { get { return IsWindows && OsVersion.Major == 6 && OsVersion.Minor == 1; } }
        public static string McOsName { get { return IsWindows ? "windows" : "linux"; } }
        public static string PathSeparator { get { return IsWindows ? ";" : ":"; } }
    }

    public static class Files
    {
        public static void EnsureParent(string path)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        }

        public static void Replace(string tmp, string path)
        {
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
        }

        public static void WriteAtomic(string path, byte[] data)
        {
            EnsureParent(path);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            Replace(tmp, path);
        }

        public static void WriteText(string path, string text) { WriteAtomic(path, new UTF8Encoding(false).GetBytes(text)); }

        /// <summary>Відносний шлях із JSON чи архіву не може вийти за межі кореня.</summary>
        public static string SafeCombine(string root, string relative)
        {
            var full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
                throw new IOException("Шлях поза дозволеною папкою: " + relative);
            return full;
        }

        static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        public static string Sha1(string path) { using (var h = SHA1.Create()) using (var s = File.OpenRead(path)) return Hex(h.ComputeHash(s)); }
        public static string Sha256(string path) { using (var h = SHA256.Create()) using (var s = File.OpenRead(path)) return Hex(h.ComputeHash(s)); }
        public static string Sha256(byte[] data) { using (var h = SHA256.Create()) return Hex(h.ComputeHash(data)); }
        public static string Sha1(byte[] data) { using (var h = SHA1.Create()) return Hex(h.ComputeHash(data)); }

        public static string Human(double n)
        {
            var units = new[] { "Б", "КБ", "МБ", "ГБ", "ТБ" };
            int i = 0;
            while (n >= 1024 && i < units.Length - 1) { n /= 1024; i++; }
            return n.ToString(i == 0 ? "0" : "0.0", System.Globalization.CultureInfo.InvariantCulture) + " " + units[i];
        }
    }

    public static class CommandLine
    {
        /// <summary>Екранування аргументів за правилами CommandLineToArgvW (у .NET 4.6 немає ArgumentList).</summary>
        public static string Quote(string arg)
        {
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '\n', '"' }) < 0) return arg;
            var b = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in arg)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') b.Append('\\', slashes * 2 + 1).Append('"');
                else b.Append('\\', slashes).Append(c);
                slashes = 0;
            }
            return b.Append('\\', slashes * 2).Append('"').ToString();
        }

        public static string Join(IEnumerable<string> args) { return string.Join(" ", args.Select(Quote)); }

        /// <summary>Розбиває рядок додаткових аргументів JVM з урахуванням лапок.</summary>
        public static List<string> Split(string line)
        {
            var result = new List<string>();
            var b = new StringBuilder();
            bool quoted = false, any = false;
            foreach (char c in line ?? "")
            {
                if (c == '"') { quoted = !quoted; any = true; }
                else if (char.IsWhiteSpace(c) && !quoted)
                {
                    if (any || b.Length > 0) result.Add(b.ToString());
                    b.Length = 0;
                    any = false;
                }
                else b.Append(c);
            }
            if (any || b.Length > 0) result.Add(b.ToString());
            return result;
        }
    }

    public static class Versioning
    {
        /// <summary>Порівнює "47.2.0" і "47.10.0" за числами, а не як рядки. Реліз новіший за beta.</summary>
        public static int Compare(string a, string b)
        {
            var x = a.Split('.', '-', '+');
            var y = b.Split('.', '-', '+');
            for (int i = 0; i < Math.Max(x.Length, y.Length); i++)
            {
                var p = i < x.Length ? x[i] : null;
                var q = i < y.Length ? y[i] : null;
                long m, n;
                bool pn = long.TryParse(p, out m), qn = long.TryParse(q, out n);
                // "3.0" і "3.0.0" - та сама версія: відсутню числову частину вважаємо нулем
                if (p == null && qn) pn = true;
                if (q == null && pn) qn = true;
                if (p == null && !pn) return 1;
                if (q == null && !qn) return -1;
                int c = pn && qn ? m.CompareTo(n) : pn != qn ? (pn ? 1 : -1) : string.CompareOrdinal(p, q);
                if (c != 0) return c;
            }
            return 0;
        }
    }
}
