using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MyLauncher.Core;

namespace MyLauncher.Launch
{
    /// <summary>Bedrock: лише офіційні механізми Windows, Microsoft Store та самої гри.</summary>
    public static class Bedrock
    {
        public const string StoreUrl = "ms-windows-store://pdp/?ProductId=9NBLGGH2JHXJ";
        public const string XboxUrl = "https://www.xbox.com/games/store/minecraft-for-windows/9nblggh2jhxj";
        public static readonly string[] SubFolders = { "minecraftWorlds", "resource_packs", "behavior_packs", "skin_packs" };

        public static string Package(string edition) { return edition == "preview" ? "Microsoft.MinecraftWindowsBeta" : "Microsoft.MinecraftUWP"; }
        public static string Scheme(string edition) { return edition == "preview" ? "minecraft-preview" : "minecraft"; }
        public static string Title(string edition) { return edition == "preview" ? "Minecraft Preview" : "Minecraft for Windows"; }

        public static Dictionary<string, string> ParseAppx(string output)
        {
            var found = new Dictionary<string, string>();
            if (string.IsNullOrWhiteSpace(output)) return found;
            var data = Json.Parse(output.Trim());
            var items = data as List<object> ?? new List<object> { data };
            foreach (var item in items.OfType<JObj>())
                foreach (var edition in new[] { "release", "preview" })
                    if (item.Str("Name") == Package(edition)) found[edition] = item.Str("Version");
            return found;
        }

        /// <summary>Помилка PowerShell піднімається, а не видається за «не встановлено».</summary>
        public static Dictionary<string, string> Detect()
        {
            if (!Platform.IsWindows10OrNewer) throw new PlatformNotSupportedException("Windows 10+");
            var script = "@('" + Package("release") + "','" + Package("preview") + "') | ForEach-Object { Get-AppxPackage -Name $_ } | Select-Object Name,Version | ConvertTo-Json -Compress";
            var powershell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            var info = new ProcessStartInfo(powershell, CommandLine.Join(new[] { "-NoProfile", "-NonInteractive", "-Command", script }))
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var process = Process.Start(info))
            {
                var read = process.StandardOutput.ReadToEndAsync();
                if (!process.WaitForExit(40000)) { process.Kill(); throw new TimeoutException("PowerShell"); }
                if (process.ExitCode != 0) throw new IOException("PowerShell: " + process.ExitCode);
                return ParseAppx(read.Result);
            }
        }

        /// <summary>Папка com.mojang: нова (GDK) або стара (UWP); null, якщо ще не створена.</summary>
        public static string DataDir(string edition)
        {
            var folder = edition == "preview" ? "Minecraft Bedrock Preview" : "Minecraft Bedrock";
            var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var candidates = new[]
            {
                Path.Combine(roaming, folder, "Users", "Shared", "games", "com.mojang"),
                Path.Combine(local, "Packages", Package(edition) + "_8wekyb3d8bbwe", "LocalState", "games", "com.mojang"),
            };
            return candidates.FirstOrDefault(p => Path.IsPathRooted(p) && Directory.Exists(p));
        }

        /// <summary>Назви паків; FormatException, якщо файл не схожий на пак.</summary>
        public static List<string> CheckPack(string path)
        {
            var ext = Path.GetExtension(path).ToLowerInvariant();
            if (ext != ".mcpack" && ext != ".mcaddon") throw new FormatException("extension");
            var found = new List<string>();
            try
            {
                using (var zip = ZipFile.OpenRead(path))
                {
                    foreach (var entry in zip.Entries)
                    {
                        var name = entry.FullName.Replace('\\', '/').Split('/').Last();
                        if (name == "manifest.json" && entry.Length < 1 << 20)
                        {
                            try { using (var r = new StreamReader(entry.Open(), Encoding.UTF8)) found.Add(Json.ParseObject(r.ReadToEnd()).Obj("header").Str("name", entry.FullName)); }
                            catch (FormatException) { found.Add(entry.FullName); }
                            catch (NullReferenceException) { found.Add(entry.FullName); }
                        }
                        else if (name.EndsWith(".mcpack", StringComparison.OrdinalIgnoreCase)) found.Add(entry.FullName);
                    }
                }
            }
            catch (InvalidDataException e) { throw new FormatException("zip", e); }
            if (found.Count == 0) throw new FormatException("manifest");
            return found;
        }
    }
}
