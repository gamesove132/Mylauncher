using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Launch;
using MyLauncher.Settings;

namespace MyLauncher.Import
{
    public enum ImportState { New, Duplicate, Conflict }
    /// <summary>Replace є лише для options*.txt: наявний файл спершу перейменовується на *.before-import.</summary>
    public enum ImportAction { Copy, Skip, Rename, Replace }

    public class SourceFile
    {
        /// <summary>Шлях відносно папки елемента ("" якщо елемент сам є файлом).</summary>
        public string Relative = "";
        public string Path;
        public long Size;
    }

    /// <summary>Неподільна одиниця імпорту: світ або пакунок (папка) чи один файл.</summary>
    public class ImportItem
    {
        public string Category, Relative;
        public bool IsFolder;
        public List<SourceFile> Files = new List<SourceFile>();
        public ImportState State = ImportState.New;
        public ImportAction Action = ImportAction.Copy;
        /// <summary>Чому конфлікт: different або same_mod.</summary>
        public string Reason = "";
        public bool CanRename = true, CanReplace;
        /// <summary>Частину папки не вдалося прочитати: копія вважатиметься неповною.</summary>
        public bool Partial;
        public long Size { get { return Files.Sum(f => f.Size); } }
    }

    public class ImportNote
    {
        public string Path, Reason;
        public ImportNote(string path, string reason) { Path = path; Reason = reason; }
    }

    public class ImportPreview
    {
        public string Source, Target;
        public List<ImportItem> Items = new List<ImportItem>();
        /// <summary>Навмисно не копіюється: executable, credentials, link, access.</summary>
        public List<ImportNote> Excluded = new List<ImportNote>();
    }

    public class ImportProgress
    {
        public int DoneFiles, TotalFiles;
        public long DoneBytes, TotalBytes;
        public string Current = "";
        public double BytesPerSecond;
        public double? SecondsLeft;
        public int Errors, Skipped;
    }

    public class ImportReport
    {
        public int Copied, Renamed, Duplicates, SkippedConflicts;
        public long Bytes;
        public bool Cancelled;
        public List<ImportNote> Failed = new List<ImportNote>();
        public List<ImportNote> Excluded = new List<ImportNote>();
        /// <summary>Папки, копіювання яких перервано: лишаються з позначкою "неповний імпорт".</summary>
        public List<string> Incomplete = new List<string>();
        public string LogFile = "";
    }

    /// <summary>
    /// Копіювання з TLauncher. Джерело відкривається лише на читання; у папці призначення нічого не перезаписується.
    /// </summary>
    public static class Importer
    {
        public static readonly string[] Categories = { "saves", "screenshots", "mods", "resourcepacks", "shaderpacks", "config", "options", "other" };
        static readonly string[] OptionFiles = { "options.txt", "optionsof.txt", "optionsshaders.txt" };
        static readonly string[] OtherFiles = { "servers.dat", "hotbar.nbt" };
        static readonly string[] OtherFolders = { "schematics", "XaeroWaypoints", "XaeroWorldMap", "journeymap" };
        static readonly HashSet<string> Executables = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".exe", ".dll", ".bat", ".cmd", ".com", ".msi", ".scr", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk",
            ".sh", ".jar", ".jnlp", ".reg", ".pif", ".cpl", ".msp", ".sys", ".so", ".dylib", ".url",
        };
        static readonly string[] SecretNames = { "account", "token", "credential", "password", "passwd", "launcher_profiles", "tlauncherprofiles", "launcher_msa" };
        static readonly string[] SecretContents = { "accessToken", "access_token", "refreshToken", "refresh_token", "client_secret" };
        const string Suffix = "TLauncher";
        const string Temp = ".mlimport";
        const long Reserve = 256 * 1024 * 1024;
        /// <summary>Як часто повідомляти про хід копіювання; тести ставлять 0.</summary>
        public static int ProgressIntervalMs = 150;

        // ---------------- огляд ----------------

        public static void CheckFolders(string source, string target)
        {
            if (Storage.Same(source, target) || Storage.Inside(source, target) || Storage.Inside(target, source))
                throw new ImportException("same");
        }

        public static ImportPreview Preview(string source, string target, IEnumerable<string> categories, Action<string> status, CancellationToken cancel)
        {
            if (!Directory.Exists(source)) throw new ImportException("source");
            CheckFolders(source, target);
            var preview = new ImportPreview { Source = Path.GetFullPath(source), Target = Path.GetFullPath(target) };
            var wanted = new HashSet<string>(categories);
            foreach (var category in Categories.Where(wanted.Contains))
            {
                cancel.ThrowIfCancellationRequested();
                if (status != null) status(category);
                Collect(preview, category, cancel);
            }
            Compare(preview, status, cancel);
            return preview;
        }

        static void Collect(ImportPreview preview, string category, CancellationToken cancel)
        {
            if (category == "options" || category == "other")
            {
                foreach (var name in category == "options" ? OptionFiles : OtherFiles) AddFile(preview, category, name);
                if (category == "other")
                    foreach (var folder in OtherFolders) AddTree(preview, category, folder, cancel);
                return;
            }
            if (category != "saves" && category != "resourcepacks" && category != "shaderpacks")
            {
                AddTree(preview, category, category, cancel);
                return;
            }
            // світи та пакунки: кожен елемент верхнього рівня - одне ціле
            var dir = new DirectoryInfo(Path.Combine(preview.Source, category));
            if (!dir.Exists) return;
            if (IsLink(dir)) { preview.Excluded.Add(new ImportNote(category, "link")); return; }
            foreach (var sub in Children(preview, dir, category))
            {
                cancel.ThrowIfCancellationRequested();
                var relative = category + "/" + sub.Name;
                if (IsLink(sub)) preview.Excluded.Add(new ImportNote(relative, "link"));
                else if (sub is FileInfo) AddFile(preview, category, relative);
                else
                {
                    var item = new ImportItem { Category = category, Relative = relative, IsFolder = true };
                    var before = preview.Excluded.Count;
                    Walk(preview, (DirectoryInfo)sub, relative, "", item.Files, category, cancel);
                    item.Partial = preview.Excluded.Skip(before).Any(n => n.Reason == "access");
                    if (item.Files.Count > 0) preview.Items.Add(item);
                }
            }
        }

        static bool IsLink(FileSystemInfo info) { return (info.Attributes & FileAttributes.ReparsePoint) != 0; }

        static List<FileSystemInfo> Children(ImportPreview preview, DirectoryInfo dir, string relative)
        {
            try { return dir.GetFileSystemInfos().OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList(); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            preview.Excluded.Add(new ImportNote(relative, "access"));
            return new List<FileSystemInfo>();
        }

        static void Walk(ImportPreview preview, DirectoryInfo dir, string relative, string inner, List<SourceFile> files, string category, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            foreach (var child in Children(preview, dir, relative))
            {
                var path = relative + "/" + child.Name;
                var within = inner.Length == 0 ? child.Name : inner + "/" + child.Name;
                if (IsLink(child)) { preview.Excluded.Add(new ImportNote(path, "link")); continue; }
                var sub = child as DirectoryInfo;
                if (sub != null) { Walk(preview, sub, path, within, files, category, cancel); continue; }
                var reason = Excluded(category, (FileInfo)child);
                if (reason == "lock") continue;
                if (reason != null) preview.Excluded.Add(new ImportNote(path, reason));
                else files.Add(new SourceFile { Relative = within, Path = child.FullName, Size = ((FileInfo)child).Length });
            }
        }

        static void AddFile(ImportPreview preview, string category, string relative)
        {
            var file = new FileInfo(Path.Combine(preview.Source, Native(relative)));
            if (!file.Exists) return;
            var reason = IsLink(file) ? "link" : Excluded(category, file);
            if (reason == "lock") return;
            if (reason != null) { preview.Excluded.Add(new ImportNote(relative, reason)); return; }
            var item = new ImportItem { Category = category, Relative = relative };
            item.Files.Add(new SourceFile { Path = file.FullName, Size = file.Length });
            preview.Items.Add(item);
        }

        static void AddTree(ImportPreview preview, string category, string folder, CancellationToken cancel)
        {
            var dir = new DirectoryInfo(Path.Combine(preview.Source, folder));
            if (!dir.Exists) return;
            if (IsLink(dir)) { preview.Excluded.Add(new ImportNote(folder, "link")); return; }
            var files = new List<SourceFile>();
            Walk(preview, dir, folder, "", files, category, cancel);
            foreach (var f in files)
            {
                var item = new ImportItem { Category = category, Relative = folder + "/" + f.Relative };
                item.Files.Add(new SourceFile { Path = f.Path, Size = f.Size });
                preview.Items.Add(item);
            }
        }

        /// <summary>null - можна копіювати; інакше executable, credentials, access або lock.</summary>
        static string Excluded(string category, FileInfo file)
        {
            var name = file.Name.ToLowerInvariant();
            if (name == "session.lock") return "lock";
            var mod = category == "mods" && (name.EndsWith(".jar", StringComparison.Ordinal) || name.EndsWith(".jar.disabled", StringComparison.Ordinal));
            if (!mod && (Executables.Contains(file.Extension) || IsProgram(file))) return "executable";
            // region-файли, знімки та пакунки з "token" у назві - не облікові дані
            if (category == "config" || category == "other" || category == "options")
            {
                if (SecretNames.Any(s => name.IndexOf(s, StringComparison.Ordinal) >= 0)) return "credentials";
                if (category == "config" && file.Length < 1 << 20)
                {
                    try
                    {
                        string text;
                        using (var reader = new StreamReader(OpenRead(file.FullName), Encoding.UTF8)) text = reader.ReadToEnd();
                        if (SecretContents.Any(s => text.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0)) return "credentials";
                    }
                    catch (IOException) { return "access"; }
                    catch (UnauthorizedAccessException) { return "access"; }
                }
            }
            return null;
        }

        /// <summary>Перейменований .exe чи .dll: заголовок "MZ". Нечитабельний файл покаже помилку під час копіювання.</summary>
        static bool IsProgram(FileInfo file)
        {
            try
            {
                using (var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    return stream.ReadByte() == 'M' && stream.ReadByte() == 'Z';
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static FileStream OpenRead(string path)
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
        }

        static string Native(string relative) { return relative.Replace('/', Path.DirectorySeparatorChar); }

        // ---------------- порівняння ----------------

        static string Hash(string path, CancellationToken cancel)
        {
            using (var sha = SHA256.Create())
            using (var stream = OpenRead(path))
            {
                var buffer = new byte[1 << 16];
                int n;
                while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.TransformBlock(buffer, 0, n, buffer, 0);
                }
                sha.TransformFinalBlock(buffer, 0, 0);
                return Convert.ToBase64String(sha.Hash);
            }
        }

        static bool SameFile(SourceFile source, string target, CancellationToken cancel)
        {
            var info = new FileInfo(target);
            return info.Exists && info.Length == source.Size && Hash(source.Path, cancel) == Hash(target, cancel);
        }

        static bool SameContent(ImportItem item, string target, CancellationToken cancel)
        {
            try
            {
                if (!item.IsFolder) return SameFile(item.Files[0], target, cancel);
                if (!Directory.Exists(target)) return false;
                var existing = Storage.ListFiles(target).Where(f => !string.Equals(Path.GetFileName(f.Key), "session.lock", StringComparison.OrdinalIgnoreCase))
                    .ToDictionary(f => f.Key.Replace(Path.DirectorySeparatorChar, '/'), f => f.Value, StringComparer.OrdinalIgnoreCase);
                long size;
                // спочатку дешева перевірка назв і розмірів, лише потім SHA-256
                if (existing.Count != item.Files.Count || item.Files.Any(f => !existing.TryGetValue(f.Relative, out size) || size != f.Size)) return false;
                return item.Files.All(f => SameFile(f, Path.Combine(target, Native(f.Relative)), cancel));
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

        /// <summary>"name (TLauncher).ext", "name (TLauncher 2).ext" ...</summary>
        static string Variant(string path, bool folder, int n)
        {
            var name = Path.GetFileName(path);
            var extension = folder ? "" : Path.GetExtension(name);
            var stem = name.Substring(0, name.Length - extension.Length);
            return Path.Combine(Path.GetDirectoryName(path), stem + " (" + Suffix + (n > 1 ? " " + n : "") + ")" + extension);
        }

        static void Compare(ImportPreview preview, Action<string> status, CancellationToken cancel)
        {
            var mods = Path.Combine(preview.Target, "mods");
            var jars = preview.Items.Any(i => i.Category == "mods") && Directory.Exists(mods)
                ? Directory.GetFiles(mods).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).ToList()
                : new List<string>();
            var ids = jars.Select(BoostMods.ModId).Where(i => i.Length > 0).Distinct().ToList();
            foreach (var item in preview.Items)
            {
                cancel.ThrowIfCancellationRequested();
                if (status != null) status(item.Relative);
                var target = Path.Combine(preview.Target, Native(item.Relative));
                if (Exists(target))
                {
                    var same = SameContent(item, target, cancel);
                    for (int n = 1; !same && n < 100 && Exists(Variant(target, item.IsFolder, n)); n++)
                        same = SameContent(item, Variant(target, item.IsFolder, n), cancel);
                    if (same) { item.State = ImportState.Duplicate; item.Action = ImportAction.Skip; continue; }
                    item.State = ImportState.Conflict;
                    item.Reason = "different";
                    item.CanReplace = item.Category == "options";
                    // перейменований конфіг гра не читає, а другий той самий мод не дасть їй запуститись
                    item.CanRename = item.Category != "mods" || !target.EndsWith(".jar", StringComparison.OrdinalIgnoreCase);
                    item.Action = item.Category == "saves" || item.Category == "screenshots" || item.Category == "resourcepacks" || item.Category == "shaderpacks"
                        ? ImportAction.Rename : ImportAction.Skip;
                    continue;
                }
                if (item.Category != "mods" || !target.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)) continue;
                var source = item.Files[0];
                if (jars.Any(j => SameContent(item, j, cancel))) { item.State = ImportState.Duplicate; item.Action = ImportAction.Skip; }
                else if (ids.Contains(BoostMods.ModId(source.Path)))
                {
                    item.State = ImportState.Conflict;
                    item.Reason = "same_mod";
                    item.CanRename = false;
                    item.Action = ImportAction.Skip;
                }
            }
        }

        // ---------------- копіювання ----------------

        class Meter
        {
            readonly ImportProgress state = new ImportProgress();
            readonly Action<ImportProgress> report;
            readonly Stopwatch clock = Stopwatch.StartNew();
            long last = -1000;

            readonly ImportReport counts;

            public Meter(Action<ImportProgress> report, int files, long bytes, ImportReport counts)
            {
                this.counts = counts;
                this.report = report;
                state.TotalFiles = files;
                state.TotalBytes = bytes;
            }

            public void Start(string current) { state.Current = current; Send(false); }
            public void Add(long bytes) { state.DoneBytes += bytes; Send(false); }
            public void FileDone() { state.DoneFiles++; Send(false); }

            public void Send(bool always)
            {
                if (report == null || (!always && clock.ElapsedMilliseconds - last < ProgressIntervalMs)) return;
                last = clock.ElapsedMilliseconds;
                var seconds = clock.Elapsed.TotalSeconds;
                state.BytesPerSecond = seconds > 0.2 ? state.DoneBytes / seconds : 0;
                state.SecondsLeft = state.BytesPerSecond > 1 ? (state.TotalBytes - state.DoneBytes) / state.BytesPerSecond : (double?)null;
                report(new ImportProgress
                {
                    DoneFiles = state.DoneFiles, TotalFiles = state.TotalFiles, DoneBytes = state.DoneBytes, TotalBytes = state.TotalBytes,
                    Current = state.Current, BytesPerSecond = state.BytesPerSecond, SecondsLeft = state.SecondsLeft,
                    Errors = counts.Failed.Count, Skipped = counts.Excluded.Count + counts.Duplicates + counts.SkippedConflicts,
                });
            }
        }

        /// <summary>Підпапки в MyLauncher не повинні бути посиланнями: інакше запис міг би піти в TLauncher.</summary>
        static void CheckNoLinks(string root, string folder)
        {
            for (var d = folder; !string.IsNullOrEmpty(d) && !Storage.Same(d, root) && Storage.Inside(d, root); d = Path.GetDirectoryName(d))
                if (Directory.Exists(d) && IsLink(new DirectoryInfo(d))) throw new ImportException("link", d);
        }

        class ExecutableContent : Exception { }

        static void CopyFile(SourceFile source, string destination, Meter meter, CancellationToken cancel)
        {
            var part = destination + Temp;
            var created = false;
            try
            {
                string digest;
                using (var input = OpenRead(source.Path))
                using (var sha = SHA256.Create())
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(destination));
                    using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        var buffer = new byte[1 << 17];
                        int n;
                        var first = true;
                        while ((n = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            cancel.ThrowIfCancellationRequested();
                            // перейменований .exe: заголовок "MZ" у файлі без очікуваного розширення
                            if (first && n > 1 && buffer[0] == 'M' && buffer[1] == 'Z') throw new ExecutableContent();
                            first = false;
                            output.Write(buffer, 0, n);
                            sha.TransformBlock(buffer, 0, n, buffer, 0);
                            meter.Add(n);
                        }
                        sha.TransformFinalBlock(buffer, 0, 0);
                        digest = Convert.ToBase64String(sha.Hash);
                    }
                }
                if (Hash(part, cancel) != digest) throw new IOException("SHA-256");
                try { File.SetLastWriteTimeUtc(part, File.GetLastWriteTimeUtc(source.Path)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                File.Move(part, destination); // кидає виняток, якщо файл уже є: перезапису немає
            }
            finally
            {
                if (created && File.Exists(part))
                    try { File.Delete(part); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
            }
        }

        static string FreeName(string path, bool folder)
        {
            if (!Exists(path)) return path;
            int n = 1;
            while (Exists(Variant(path, folder, n))) n++;
            return Variant(path, folder, n);
        }

        public static ImportReport Run(ImportPreview preview, Action<ImportProgress> progress, CancellationToken cancel)
        {
            CheckFolders(preview.Source, preview.Target);
            var report = new ImportReport();
            report.Excluded.AddRange(preview.Excluded);
            report.Duplicates = preview.Items.Count(i => i.State == ImportState.Duplicate);
            report.SkippedConflicts = preview.Items.Count(i => i.State == ImportState.Conflict && i.Action == ImportAction.Skip);
            var items = preview.Items.Where(i => i.Action != ImportAction.Skip && i.State != ImportState.Duplicate).ToList();
            var need = items.Sum(i => i.Size);
            Directory.CreateDirectory(preview.Target);
            if (need > 0 && Platform.IsWindows && Storage.FreeSpace(preview.Target) < need + Reserve) throw new ImportException("no_space");
            var meter = new Meter(progress, items.Sum(i => i.Files.Count), need, report);
            foreach (var item in items)
            {
                if (cancel.IsCancellationRequested) { report.Cancelled = true; break; }
                try
                {
                    var target = Path.Combine(preview.Target, Native(item.Relative));
                    CheckNoLinks(preview.Target, Path.GetDirectoryName(target));
                    if (item.Action == ImportAction.Replace && item.CanReplace && File.Exists(target))
                        File.Move(target, FreeName(target + ".before-import", false));
                    if (item.IsFolder) CopyFolder(item, target, report, meter, cancel);
                    else
                    {
                        var destination = FreeName(target, false);
                        if (destination != target && !item.CanRename) { report.SkippedConflicts++; continue; }
                        meter.Start(item.Relative);
                        CopyFile(item.Files[0], destination, meter, cancel);
                        meter.FileDone();
                        report.Copied++;
                        report.Bytes += item.Files[0].Size;
                        if (destination != target) report.Renamed++;
                    }
                }
                catch (OperationCanceledException) { report.Cancelled = true; break; }
                catch (ExecutableContent) { report.Excluded.Add(new ImportNote(item.Relative, "executable")); }
                catch (ImportException e) { report.Failed.Add(new ImportNote(item.Relative, e.Code)); }
                catch (IOException e) { report.Failed.Add(new ImportNote(item.Relative, e.Message)); }
                catch (UnauthorizedAccessException e) { report.Failed.Add(new ImportNote(item.Relative, e.Message)); }
                catch (NotSupportedException e) { report.Failed.Add(new ImportNote(item.Relative, e.Message)); }
            }
            meter.Send(true);
            report.LogFile = WriteLog(preview, report);
            return report;
        }

        /// <summary>Папка копіюється під тимчасовою назвою й отримує справжню лише цілою.</summary>
        static void CopyFolder(ImportItem item, string target, ImportReport report, Meter meter, CancellationToken cancel)
        {
            var staging = FreeName(target + Temp, true);
            var complete = !item.Partial;
            var copied = 0;
            var finished = false;
            try
            {
                Directory.CreateDirectory(staging);
                foreach (var file in item.Files)
                {
                    cancel.ThrowIfCancellationRequested();
                    var relative = item.Relative + "/" + file.Relative;
                    meter.Start(relative);
                    try
                    {
                        CopyFile(file, Files.SafeCombine(staging, file.Relative), meter, cancel);
                        meter.FileDone();
                        copied++;
                        report.Copied++;
                        report.Bytes += file.Size;
                    }
                    catch (ExecutableContent) { report.Excluded.Add(new ImportNote(relative, "executable")); }
                    catch (IOException e) { complete = false; report.Failed.Add(new ImportNote(relative, e.Message)); }
                    catch (UnauthorizedAccessException e) { complete = false; report.Failed.Add(new ImportNote(relative, e.Message)); }
                }
                finished = true;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    if (copied == 0) TryDeleteEmpty(staging);
                    else
                    {
                        var whole = finished && complete;
                        var destination = FreeName(whole ? target : target + " (" + I18n.T("неповний імпорт") + ")", true);
                        Directory.Move(staging, destination);
                        if (!whole) report.Incomplete.Add(Path.GetFileName(destination));
                        else if (destination != target) report.Renamed++;
                    }
                }
            }
        }

        /// <summary>Прибирає власну тимчасову папку, у якій немає жодного файлу.</summary>
        static void TryDeleteEmpty(string folder)
        {
            try
            {
                foreach (var d in Directory.GetDirectories(folder, "*", SearchOption.AllDirectories).OrderByDescending(x => x.Length))
                    Directory.Delete(d, false);
                Directory.Delete(folder, false);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        static string WriteLog(ImportPreview preview, ImportReport report)
        {
            var text = new StringBuilder();
            text.AppendLine("Import from TLauncher " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            text.AppendLine("source: " + preview.Source);
            text.AppendLine("target: " + preview.Target);
            text.AppendLine("copied files: " + report.Copied + ", bytes: " + report.Bytes + ", renamed: " + report.Renamed +
                ", duplicates: " + report.Duplicates + ", conflicts skipped: " + report.SkippedConflicts + (report.Cancelled ? ", CANCELLED" : ""));
            foreach (var item in preview.Items) text.AppendLine(item.State + " " + item.Action + " " + item.Relative);
            foreach (var n in report.Excluded) text.AppendLine("EXCLUDED " + n.Reason + " " + n.Path);
            foreach (var n in report.Failed) text.AppendLine("FAILED " + n.Path + ": " + n.Reason);
            foreach (var n in report.Incomplete) text.AppendLine("INCOMPLETE " + n);
            try
            {
                var logs = Path.Combine(preview.Target, "logs");
                var path = FreeName(Path.Combine(logs, "import-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"), false);
                CheckNoLinks(preview.Target, logs);
                Files.WriteText(path, text.ToString());
                return path;
            }
            catch (ImportException) { return ""; }
            catch (IOException) { return ""; }
            catch (UnauthorizedAccessException) { return ""; }
        }
    }

    public class ImportException : Exception
    {
        /// <summary>same, source, no_space, link</summary>
        public readonly string Code;
        public ImportException(string code, string detail = "") : base(detail.Length > 0 ? code + ": " + detail : code) { Code = code; }
    }
}
