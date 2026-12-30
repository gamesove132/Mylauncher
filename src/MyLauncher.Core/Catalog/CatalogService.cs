using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Launch;

namespace MyLauncher.Catalog
{
    public class SearchResult
    {
        public List<CatalogItem> Items = new List<CatalogItem>();
        /// <summary>Джерело, що не відповіло, -> помилка.</summary>
        public Dictionary<string, Exception> Errors = new Dictionary<string, Exception>();
        public bool More;
    }

    public class InstallPlan
    {
        public List<CatalogFile> Files = new List<CatalogFile>();
        /// <summary>Файли, які доведеться завантажити вручну (ідентифікатори проєктів).</summary>
        public List<CatalogFile> Manual = new List<CatalogFile>();
        /// <summary>Залежності без сумісної версії.</summary>
        public List<string> Missing = new List<string>();
        public List<string> Incompatible = new List<string>();
    }

    public class InstallReport
    {
        public List<string> Installed = new List<string>(), Kept = new List<string>();
    }

    public class CatalogService
    {
        readonly IHttp http;
        readonly List<ICatalogSource> sources;

        public CatalogService(IHttp http, IEnumerable<ICatalogSource> sources) { this.http = http; this.sources = sources.ToList(); }

        ICatalogSource Source(string key)
        {
            var s = sources.FirstOrDefault(x => x.Key == key);
            if (s == null) throw new InvalidOperationException("source disabled: " + key);
            return s;
        }

        // ---------------- пошук ----------------

        public SearchResult Search(SearchQuery query, CatalogFilter filter, CancellationToken cancel)
        {
            var terms = query.Terms.Take(3).ToList();
            if (terms.Count == 0) terms.Add("");
            // джерела опитуються паралельно
            var tasks = sources.Select(s => new { s.Key, Task = Task.Run(() => terms.SelectMany(t => s.Search(t, filter, cancel)).ToList()) }).ToList();
            var result = new SearchResult();
            var all = new List<CatalogItem>();
            foreach (var t in tasks)
            {
                try
                {
                    var found = t.Task.GetAwaiter().GetResult();
                    result.More |= found.Count >= ModrinthSource.Page;
                    all.AddRange(found.GroupBy(i => i.Id).Select(g => g.First()));
                }
                catch (IOException e) { result.Errors[t.Key] = e; }
                catch (InvalidCastException e) { result.Errors[t.Key] = new NetworkException(e.Message, e); }
            }
            cancel.ThrowIfCancellationRequested();
            result.Items = Sort(Merge(all), query, filter);
            return result;
        }

        static string Norm(string s)
        {
            s = Regex.Replace((s ?? "").ToLowerInvariant(), @"[\(\[](fabric|forge|neoforge|quilt)[^\)\]]*[\)\]]", "");
            return Regex.Replace(s, @"[^\p{L}\d]", "");
        }

        /// <summary>Однакові назва та автор (або slug) з різних джерел - один проєкт; основним стає той, де більше завантажень.</summary>
        public static List<CatalogItem> Merge(IEnumerable<CatalogItem> items)
        {
            var result = new List<CatalogItem>();
            foreach (var item in items.OrderByDescending(i => i.Downloads))
            {
                var twin = result.FirstOrDefault(o => o.Also == null && o.Source != item.Source && Norm(o.Title) == Norm(item.Title)
                    && (Norm(o.Author) == Norm(item.Author) || Norm(o.Slug) == Norm(item.Slug)));
                if (twin != null) twin.Also = item;
                else result.Add(item);
            }
            return result;
        }

        static List<CatalogItem> Sort(List<CatalogItem> items, SearchQuery query, CatalogFilter f)
        {
            var category = Categories.Find(f.Kind == ProjectKind.Mod ? Categories.Mods : Categories.Packs, query.Category);
            foreach (var i in items)
            {
                double score = 0;
                var title = i.Title.ToLowerInvariant();
                var summary = i.Summary.ToLowerInvariant();
                var tags = string.Join(" ", i.Tags).ToLowerInvariant();
                foreach (var term in query.Terms)
                {
                    var word = @"\b" + Regex.Escape(term);
                    if (Regex.IsMatch(title, word)) score += 6;
                    if (Regex.IsMatch(summary, word)) score += 3;
                    if (Regex.IsMatch(tags, word)) score += 2;
                }
                if (category != null && category.Facet != null && i.Tags.Contains(category.Facet)) score += 3;
                if (f.GameVersion.Length > 0 && i.GameVersions.Contains(f.GameVersion)) score += 2;
                if (f.Loader.Length > 0 && i.Loaders.Contains(f.Loader)) score += 2;
                i.Score = score + Math.Log10(i.Downloads + 1) - i.Position * 0.02;
            }
            switch (f.Sort)
            {
                case "downloads": return items.OrderByDescending(i => i.Downloads).ToList();
                case "rating": return items.OrderByDescending(i => i.Likes).ToList();
                case "date": return items.OrderByDescending(i => i.Released).ToList();
                case "name": return items.OrderBy(i => i.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
                // порядок самих джерел, по черзі
                case "popularity": return items.OrderBy(i => i.Position).ThenByDescending(i => i.Downloads).ToList();
                case "compatibility":
                    return items.OrderByDescending(i => (i.GameVersions.Contains(f.GameVersion) ? 2 : 0) + (i.Loaders.Contains(f.Loader) ? 1 : 0))
                        .ThenByDescending(i => i.Score).ToList();
                default: return items.OrderByDescending(i => i.Score).ToList();
            }
        }

        public CatalogFile Latest(CatalogItem item, ProjectKind kind, string gameVersion, string loader, CancellationToken cancel)
        {
            return Source(item.Source).Latest(item.Id, kind, gameVersion, loader, cancel);
        }

        public CatalogDetails Details(CatalogItem item, CancellationToken cancel) { return Source(item.Source).Details(item, cancel); }

        public Dictionary<string, string> Titles(string source, IList<string> ids, CancellationToken cancel) { return Source(source).Titles(ids, cancel); }

        // ---------------- встановлення ----------------

        /// <summary>Сумісний файл проєкту разом з обов'язковими залежностями. null - сумісної версії немає.</summary>
        public InstallPlan Plan(CatalogItem item, ProjectKind kind, string gameVersion, string loader, CancellationToken cancel)
        {
            var source = Source(item.Source);
            var first = source.Latest(item.Id, kind, gameVersion, loader, cancel);
            if (first == null) return null;
            var plan = new InstallPlan();
            var seen = new HashSet<string> { item.Id };
            var queue = new Queue<CatalogFile>();
            queue.Enqueue(first);
            while (queue.Count > 0)
            {
                var file = queue.Dequeue();
                (file.CanDownload && SafeName(file.FileName, kind) && file.Hash.Length >= 40 ? plan.Files : plan.Manual).Add(file);
                plan.Incompatible.AddRange(file.Incompatible);
                foreach (var id in file.Requires.Where(x => kind == ProjectKind.Mod && seen.Add(x)))
                {
                    if (seen.Count > 40) throw new IOException("too many dependencies");
                    var dep = source.Latest(id, ProjectKind.Mod, gameVersion, loader, cancel);
                    if (dep == null) plan.Missing.Add(id); else queue.Enqueue(dep);
                }
            }
            return plan;
        }

        public static bool SafeName(string name, ProjectKind kind)
        {
            return !string.IsNullOrEmpty(name) && name == Path.GetFileName(name) && name.IndexOfAny(new[] { '/', '\\', ':' }) < 0
                && name.EndsWith(kind == ProjectKind.Mod ? ".jar" : ".zip", StringComparison.OrdinalIgnoreCase);
        }

        static string Hash(string path, string kind)
        {
            using (var sha = kind == "sha1" ? (HashAlgorithm)SHA1.Create() : SHA512.Create())
            using (var s = File.OpenRead(path))
                return BitConverter.ToString(sha.ComputeHash(s)).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>
        /// Спершу все завантажується й перевіряється у тимчасові файли, потім переноситься в папку. Наявні файли не
        /// перезаписуються й не видаляються.
        /// </summary>
        public InstallReport Install(InstallPlan plan, ProjectKind kind, string folder, IProgressSink sink, CancellationToken cancel)
        {
            Directory.CreateDirectory(folder);
            var report = new InstallReport();
            var parts = new List<KeyValuePair<string, string>>();
            var present = kind == ProjectKind.Mod ? new HashSet<string>(Directory.GetFiles(folder, "*.jar").Select(BoostMods.ModId).Where(i => i.Length > 0)) : new HashSet<string>();
            try
            {
                for (int i = 0; i < plan.Files.Count; i++)
                {
                    var file = plan.Files[i];
                    var target = Path.Combine(folder, file.FileName);
                    if (File.Exists(target)) { report.Kept.Add(file.FileName); continue; }
                    var part = target + ".part";
                    parts.Add(new KeyValuePair<string, string>(part, target));
                    int index = i;
                    http.DownloadFile(file.Url, part, (done, total) => { if (total > 0) sink.Progress((index + (double)done / total) * 100 / plan.Files.Count); }, cancel);
                    if (!string.Equals(Hash(part, file.HashKind), file.Hash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException(file.FileName + ": checksum mismatch");
                }
                cancel.ThrowIfCancellationRequested();
                foreach (var p in parts)
                {
                    var id = kind == ProjectKind.Mod ? BoostMods.ModId(p.Key) : "";
                    // той самий мод іншої версії вже є: дві копії зламали б запуск
                    if (id.Length > 0 && present.Contains(id)) { report.Kept.Add(Path.GetFileName(p.Value)); continue; }
                    File.Move(p.Key, p.Value);
                    report.Installed.Add(Path.GetFileName(p.Value));
                }
                return report;
            }
            finally
            {
                foreach (var p in parts)
                    if (File.Exists(p.Key))
                        try { File.Delete(p.Key); }
                        catch (IOException) { }
            }
        }
    }
}
