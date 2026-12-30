using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MyLauncher.Core;

namespace MyLauncher.Settings
{
    public class StorageException : Exception
    {
        /// <summary>nested, not_empty, not_writable, no_space, same, copy, verify, cancelled, pointer</summary>
        public readonly string Code, Detail;
        public StorageException(string code, string detail = "") : base(detail.Length > 0 ? detail : code) { Code = code; Detail = detail; }
    }

    public class TransferResult
    {
        public List<string> Files;
        public string Backup;
    }

    /// <summary>Папка налаштувань (не переміщується) та папка гри (будь-який диск). Формат той самий, що у 2.x.</summary>
    public class Storage
    {
        public readonly string SettingsDir, DefaultGameDir, LegacyDir;
        public readonly bool Portable;
        string current;

        const long SmallFile = 32 * 1024 * 1024, Edge = 1024 * 1024, Reserve = 256 * 1024 * 1024;
        static readonly string[] CarryFiles = { "accounts.json", "friends.json" };
        public static readonly string[] KeyFolders = { "versions", "libraries", "assets", "mods", "resourcepacks", "saves", "screenshots", "logs", "backups" };

        public Storage(string settingsDir, string legacyDir, string defaultGameDir = null, bool portable = false)
        {
            SettingsDir = settingsDir;
            LegacyDir = legacyDir;
            DefaultGameDir = defaultGameDir ?? legacyDir;
            Portable = portable;
        }

        /// <summary>Portable: поруч із EXE є файл portable.flag, тоді все зберігається в підпапці data.</summary>
        public static Storage Default(string appDir)
        {
            if (File.Exists(Path.Combine(appDir, "portable.flag")))
            {
                var data = Path.Combine(appDir, "data");
                return new Storage(Path.Combine(data, "settings"), Path.Combine(data, "game"), null, true);
            }
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var settings = Environment.GetEnvironmentVariable("MYLAUNCHER_SETTINGS");
            var legacy = Environment.GetEnvironmentVariable("MYLAUNCHER_LEGACY");
            return new Storage(settings ?? Path.Combine(appData, "MyLauncher"), legacy ?? Path.Combine(appData, ".mylauncher"));
        }

        public string PointerPath { get { return Path.Combine(SettingsDir, "storage.json"); } }
        public string ConfigPath { get { return Path.Combine(SettingsDir, "launcher_config.json"); } }
        public string GameDir { get { return current ?? Init(); } }

        public string ReadPointer()
        {
            try
            {
                var raw = Json.ReadFile(PointerPath).Str("game_dir").Trim();
                if (raw.Length == 0) return null;
                // у portable-версії відносний шлях переживає зміну літери диска
                return Portable && !Path.IsPathRooted(raw) ? Path.GetFullPath(Path.Combine(SettingsDir, raw)) : raw;
            }
            catch (IOException) { return null; }
            catch (FormatException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        void WritePointer(string path)
        {
            var stored = Portable && Same(path, DefaultGameDir) ? Path.Combine("..", "game") : path;
            Files.WriteText(PointerPath, Json.Write(JObj.Of("game_dir", stored, "version", 1)));
        }

        /// <summary>Міграція з 2.0, читання вказівника.</summary>
        public string Init()
        {
            try
            {
                var oldConfig = Path.Combine(LegacyDir, "launcher_config.json");
                if (!File.Exists(PointerPath) && Directory.Exists(LegacyDir) &&
                    (File.Exists(oldConfig) || Directory.Exists(Path.Combine(LegacyDir, "versions")) || File.Exists(Path.Combine(LegacyDir, "accounts.json"))))
                {
                    if (File.Exists(oldConfig) && !File.Exists(ConfigPath))
                    {
                        Files.EnsureParent(ConfigPath);
                        File.Copy(oldConfig, ConfigPath);
                    }
                    WritePointer(LegacyDir);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return current = ReadPointer() ?? DefaultGameDir;
        }

        public void SetGameDir(string path) { WritePointer(path); current = path; }
        public void UseTemporarily(string path) { current = path; }

        public bool IsAvailable(string path = null)
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path ?? GameDir));
            return string.IsNullOrEmpty(root) || Directory.Exists(root);
        }

        public static string NearestExisting(string path)
        {
            var p = Path.GetFullPath(path);
            while (!Directory.Exists(p) && !File.Exists(p))
            {
                var parent = Path.GetDirectoryName(p);
                if (string.IsNullOrEmpty(parent)) break;
                p = parent;
            }
            return p;
        }

        public static long FreeSpace(string path)
        {
            try { return new DriveInfo(Path.GetPathRoot(NearestExisting(path))).AvailableFreeSpace; }
            catch (IOException) { return 0; }
            catch (ArgumentException) { return 0; }
            catch (UnauthorizedAccessException) { return 0; }
        }

        /// <summary>Усі файли (відносний шлях). Посилання (junction/symlink) не розкриваються.</summary>
        public static List<KeyValuePair<string, long>> ListFiles(string root)
        {
            var result = new List<KeyValuePair<string, long>>();
            if (!Directory.Exists(root)) return result;
            var prefix = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).Length + 1;
            var stack = new Stack<string>();
            stack.Push(Path.GetFullPath(root));
            while (stack.Count > 0)
            {
                var dir = new DirectoryInfo(stack.Pop());
                try
                {
                    foreach (var sub in dir.GetDirectories())
                        if ((sub.Attributes & FileAttributes.ReparsePoint) == 0) stack.Push(sub.FullName);
                    foreach (var file in dir.GetFiles())
                        if ((file.Attributes & FileAttributes.ReparsePoint) == 0)
                            result.Add(new KeyValuePair<string, long>(file.FullName.Substring(prefix), file.Length));
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return result;
        }

        public static Dictionary<string, long> FolderSizes(string root)
        {
            var sizes = KeyFolders.ToDictionary(k => k, k => 0L);
            sizes["other"] = 0;
            foreach (var f in ListFiles(root))
            {
                int slash = f.Key.IndexOf(Path.DirectorySeparatorChar);
                var top = slash > 0 ? f.Key.Substring(0, slash) : "";
                sizes[sizes.ContainsKey(top) ? top : "other"] += f.Value;
            }
            return sizes;
        }

        static string Normal(string path) { return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar; }
        static StringComparison Cmp { get { return Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal; } }
        public static bool Same(string a, string b) { return string.Equals(Normal(a), Normal(b), Cmp); }
        public static bool Inside(string child, string parent) { return Normal(child).StartsWith(Normal(parent), Cmp); }

        /// <summary>Корінь диска або непорожню чужу папку не займаємо: додаємо MyLauncher\GameData.</summary>
        public static string SuggestTarget(string chosen)
        {
            var sub = Path.Combine("MyLauncher", "GameData");
            var full = Path.GetFullPath(chosen);
            if (Path.GetDirectoryName(full) == null) return Path.Combine(full, sub);
            try { if (Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any()) return Path.Combine(full, sub); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return full;
        }

        public void CheckTarget(string target, string old, long needBytes)
        {
            if (Same(target, old)) throw new StorageException("same");
            if (Inside(target, old) || Inside(old, target)) throw new StorageException("nested");
            if (File.Exists(target)) throw new StorageException("not_writable");
            if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any()) throw new StorageException("not_empty");
            try
            {
                var probe = Path.Combine(NearestExisting(target), ".mylauncher_probe_" + Guid.NewGuid().ToString("N"));
                File.WriteAllText(probe, "x");
                File.Delete(probe);
            }
            catch (IOException e) { throw new StorageException("not_writable", e.Message); }
            catch (UnauthorizedAccessException e) { throw new StorageException("not_writable", e.Message); }
            if (needBytes > 0 && FreeSpace(target) < needBytes + Reserve) throw new StorageException("no_space");
        }

        string BackupConfig(string oldGameDir)
        {
            var dest = Path.Combine(Path.Combine(SettingsDir, "config_backups"), DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            Directory.CreateDirectory(dest);
            foreach (var src in new[] { PointerPath, ConfigPath, Path.Combine(oldGameDir, "accounts.json"), Path.Combine(oldGameDir, "servers.json") })
                if (File.Exists(src)) File.Copy(src, Path.Combine(dest, Path.GetFileName(src)), true);
            return dest;
        }

        static string Digest(string path, long size)
        {
            if (size <= SmallFile) return Files.Sha256(path);
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
            {
                var buffer = new byte[Edge * 2];
                ReadFully(stream, buffer, 0, (int)Edge);
                stream.Seek(Math.Max(0, size - Edge), SeekOrigin.Begin);
                ReadFully(stream, buffer, (int)Edge, (int)Edge);
                return Convert.ToBase64String(sha.ComputeHash(buffer));
            }
        }

        static void ReadFully(Stream s, byte[] buffer, int offset, int count)
        {
            while (count > 0)
            {
                int n = s.Read(buffer, offset, count);
                if (n <= 0) return;
                offset += n;
                count -= n;
            }
        }

        /// <summary>move: копія всієї папки з перевіркою; clean: нова порожня папка (переносяться лише акаунти та друзі).</summary>
        public TransferResult Transfer(string old, string target, bool move, Action<string, double> progress, CancellationToken cancel)
        {
            var files = move ? ListFiles(old)
                : CarryFiles.Where(n => File.Exists(Path.Combine(old, n))).Select(n => new KeyValuePair<string, long>(n, new FileInfo(Path.Combine(old, n)).Length)).ToList();
            long need = files.Sum(f => f.Value), done = 0;
            CheckTarget(target, old, move ? need : 0);
            var backup = BackupConfig(old);
            var createdFiles = new List<string>();
            var createdDirs = new List<string>();
            Action<string> makeDir = dir =>
            {
                for (var d = dir; !string.IsNullOrEmpty(d) && !Directory.Exists(d); d = Path.GetDirectoryName(d)) createdDirs.Add(d);
                Directory.CreateDirectory(dir);
            };
            try
            {
                makeDir(Path.GetFullPath(target));
                foreach (var f in files)
                {
                    cancel.ThrowIfCancellationRequested();
                    var dst = Path.Combine(target, f.Key);
                    makeDir(Path.GetDirectoryName(Path.GetFullPath(dst)));
                    createdFiles.Add(dst);
                    File.Copy(Path.Combine(old, f.Key), dst, false);
                    done += f.Value;
                    if (progress != null) progress("copy", need == 0 ? 0.8 : done * 0.8 / need);
                }
                if (move)
                    for (int i = 0; i < files.Count; i++)
                    {
                        cancel.ThrowIfCancellationRequested();
                        var a = Path.Combine(old, files[i].Key);
                        var b = Path.Combine(target, files[i].Key);
                        var size = files[i].Value;
                        if (new FileInfo(a).Length != size || new FileInfo(b).Length != size || Digest(a, size) != Digest(b, size))
                            throw new StorageException("verify", files[i].Key);
                        if (progress != null && i % 25 == 0) progress("verify", 0.8 + 0.2 * (i + 1) / files.Count);
                    }
                try { SetGameDir(target); }
                catch (IOException e) { throw new StorageException("pointer", e.Message); }
                catch (UnauthorizedAccessException e) { throw new StorageException("pointer", e.Message); }
            }
            catch (Exception e)
            {
                Rollback(createdFiles, createdDirs, old);
                if (e is StorageException) throw;
                if (e is OperationCanceledException) throw new StorageException("cancelled");
                throw new StorageException("copy", e.Message);
            }
            return new TransferResult { Files = files.Select(f => f.Key).ToList(), Backup = backup };
        }

        void Rollback(List<string> files, List<string> dirs, string old)
        {
            foreach (var f in files)
                try { File.Delete(f); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            foreach (var d in dirs.OrderByDescending(x => x.Length))
                try { Directory.Delete(d, false); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            current = old;
        }

        /// <summary>Видаляє зі старої папки лише перенесені та перевірені файли.</summary>
        public int DeleteOld(string old, IEnumerable<string> files, string target)
        {
            if (Same(GameDir, old) || !Same(GameDir, target) || Inside(target, old) || Inside(old, target)) return 0;
            int removed = 0;
            foreach (var rel in files)
            {
                var src = Path.Combine(old, rel);
                var dst = Path.Combine(target, rel);
                try
                {
                    if (File.Exists(src) && File.Exists(dst) && new FileInfo(src).Length == new FileInfo(dst).Length)
                    {
                        File.Delete(src);
                        removed++;
                    }
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (Directory.Exists(old))
                foreach (var d in Directory.GetDirectories(old, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                    try { Directory.Delete(d, false); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            return removed;
        }

        /// <summary>Шлях у налаштуваннях, що лежав у старій папці гри, переписуємо на нову.</summary>
        public static string Rebase(string value, string old, string target)
        {
            if (string.IsNullOrEmpty(value) || !Path.IsPathRooted(value) || !Inside(value, old) || Same(value, old)) return value;
            return Path.Combine(target, Path.GetFullPath(value).Substring(Normal(old).Length));
        }
    }
}
