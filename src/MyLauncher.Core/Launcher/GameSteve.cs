using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Launch
{
    /// <summary>
    /// Стів для перегляду скінів. Текстура не входить до лаунчера: вона читається з client.jar гри,
    /// яку користувач уже встановив, і кешується локально.
    /// </summary>
    public static class GameSteve
    {
        static readonly string[] Entries =
        {
            "assets/minecraft/textures/entity/player/wide/steve.png", // 1.19.3+
            "assets/minecraft/textures/entity/steve.png",
        };

        /// <returns>шлях до PNG або "" , якщо жодна встановлена версія його не містить</returns>
        public static string Find(string gameDir, string cacheFile)
        {
            if (File.Exists(cacheFile) && SkinPack.Validate(cacheFile) == null) return cacheFile;
            try
            {
                foreach (var jar in VersionCatalog.Installed(gameDir).Select(id => GameInstaller.JarPath(gameDir, id))
                    .Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    var png = Read(jar);
                    if (png == null) continue;
                    Files.WriteAtomic(cacheFile, png);
                    return cacheFile;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return "";
        }

        static byte[] Read(string jar)
        {
            try
            {
                using (var zip = ZipFile.OpenRead(jar))
                {
                    var entry = Entries.Select(zip.GetEntry).FirstOrDefault(e => e != null);
                    if (entry == null || entry.Length > 100000) return null;
                    using (var source = entry.Open())
                    using (var copy = new MemoryStream())
                    {
                        source.CopyTo(copy);
                        return copy.ToArray();
                    }
                }
            }
            catch (InvalidDataException) { return null; } // пошкоджений jar - пробуємо наступний
            catch (IOException) { return null; }
        }
    }
}
