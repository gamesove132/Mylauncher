using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;

namespace MyLauncher.Catalog
{
    public enum ProjectKind { Mod, ResourcePack }

    public class CatalogItem
    {
        public string Source, Id, Slug, Title = "", Author = "", Summary = "", IconUrl = "", PageUrl = "";
        public long Downloads, Likes;
        public DateTime Released;
        public List<string> Tags = new List<string>(), GameVersions = new List<string>(), Loaders = new List<string>();
        /// <summary>Місце у відповіді свого джерела (для сортування за популярністю).</summary>
        public int Position;
        public double Score;
        /// <summary>Той самий проєкт в іншому джерелі.</summary>
        public CatalogItem Also;
    }

    public class CatalogFilter
    {
        public ProjectKind Kind;
        public string GameVersion = "", Loader = "", Category = "", Sort = "relevance";
        public int Offset;
    }

    public class CatalogFile
    {
        public string Source, ProjectId, FileName, Url, Hash, HashKind, VersionName;
        /// <summary>false - автор заборонив завантаження сторонніми програмами (CurseForge).</summary>
        public bool CanDownload = true;
        public List<string> Requires = new List<string>(), Incompatible = new List<string>();
    }

    public class CatalogDetails
    {
        public string Description = "";
        public List<string> Screenshots = new List<string>();
    }

    public interface ICatalogSource
    {
        string Key { get; }
        List<CatalogItem> Search(string term, CatalogFilter filter, CancellationToken cancel);
        CatalogDetails Details(CatalogItem item, CancellationToken cancel);
        /// <returns>найновіший сумісний файл або null</returns>
        CatalogFile Latest(string projectId, ProjectKind kind, string gameVersion, string loader, CancellationToken cancel);
        /// <returns>ідентифікатор -> назва</returns>
        Dictionary<string, string> Titles(IList<string> ids, CancellationToken cancel);
    }

    public abstract class CatalogSource
    {
        protected readonly IHttp Http;
        protected CatalogSource(IHttp http) { Http = http; }

        protected static string E(string s) { return Uri.EscapeDataString(s); }

        protected object Ask(string service, string url, IDictionary<string, string> headers, byte[] body, CancellationToken cancel)
        {
            for (int attempt = 1; ; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                try
                {
                    var reply = Http.Send(body == null ? "GET" : "POST", url, body, body == null ? null : "application/json", headers, 20);
                    if (reply.Status == 429) throw new RateLimitException(service, 1);
                    if (reply.Status == 401 || reply.Status == 403) throw new CatalogKeyException(service);
                    if (!reply.Ok) throw new NetworkException(service + ": HTTP " + reply.Status);
                    return Json.Parse(reply.Text);
                }
                catch (RateLimitException) { throw; }
                catch (CatalogKeyException) { throw; }
                catch (NetworkException) { if (attempt >= 2) throw; }
                catch (FormatException e) { throw new NetworkException(service + ": " + e.Message, e); }
                cancel.WaitHandle.WaitOne(400);
            }
        }

        protected static DateTime Date(string text)
        {
            DateTime d;
            return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out d) ? d : DateTime.MinValue;
        }

        /// <summary>HTML або Markdown опису - у звичайний текст.</summary>
        public static string Plain(string markup)
        {
            var s = Regex.Replace(markup ?? "", @"(?is)<(script|style)\b.*?</\1>", "");
            s = Regex.Replace(s, @"(?i)<(br|/p|/div|/li|/h\d|/tr)[^>]*>", "\n");
            s = Regex.Replace(s, @"<[^>]+>", "");
            s = Regex.Replace(s, @"!\[[^\]]*\]\([^)]*\)", "");
            s = Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
            s = Regex.Replace(s, @"(?m)^\s*#+\s*|\*\*|__|`", "");
            s = WebUtility.HtmlDecode(s);
            s = Regex.Replace(s, @"[ \t]+", " ");
            s = Regex.Replace(s, @"(\s*\n){3,}", "\n\n").Trim();
            return s.Length > 6000 ? s.Substring(0, 6000) + "…" : s;
        }

        protected static List<string> Strings(JObj o, string key) { return o.Arr(key).OfType<string>().ToList(); }
    }

    public class CatalogKeyException : NetworkException
    {
        public CatalogKeyException(string service) : base(service + ": ключ API не прийнято") { }
    }

    public class ModrinthSource : CatalogSource, ICatalogSource
    {
        const string Api = "https://api.modrinth.com/v2/";
        public const string Cdn = "https://cdn.modrinth.com/";
        public const int Page = 30;
        static readonly string[] LoaderNames = { "fabric", "forge", "neoforge", "quilt" };

        public ModrinthSource(IHttp http) : base(http) { }
        public string Key { get { return "modrinth"; } }

        public string SearchUrl(string term, CatalogFilter f)
        {
            var facets = new List<string> { "project_type:" + (f.Kind == ProjectKind.Mod ? "mod" : "resourcepack") };
            if (f.GameVersion.Length > 0) facets.Add("versions:" + f.GameVersion);
            if (f.Loader.Length > 0 && f.Kind == ProjectKind.Mod) facets.Add("categories:" + f.Loader);
            var category = Categories.Find(f.Kind == ProjectKind.Mod ? Categories.Mods : Categories.Packs, f.Category);
            if (category != null && category.Facet != null) facets.Add("categories:" + category.Facet);
            if (category != null && category.Facet == null && term.Length == 0) term = category.Keyword;
            var index = f.Sort == "downloads" ? "downloads" : f.Sort == "rating" || f.Sort == "popularity" ? "follows" : f.Sort == "date" ? "newest"
                : term.Length == 0 ? "downloads" : "relevance";
            var json = Json.Write(facets.Select(x => (object)new List<object> { x }).ToList());
            return Api + "search?limit=" + Page + "&offset=" + f.Offset + "&index=" + index + "&facets=" + E(json) + (term.Length > 0 ? "&query=" + E(term) : "");
        }

        public List<CatalogItem> Search(string term, CatalogFilter f, CancellationToken cancel)
        {
            var reply = (JObj)Ask("Modrinth", SearchUrl(term, f), null, null, cancel);
            return reply.Objs("hits").Select((h, i) =>
            {
                var tags = Strings(h, "categories");
                return new CatalogItem
                {
                    Source = Key, Id = h.Str("project_id"), Slug = h.Str("slug"), Title = h.Str("title"), Author = h.Str("author"),
                    Summary = h.Str("description"), IconUrl = h.Str("icon_url"), Downloads = h.Long("downloads"), Likes = h.Long("follows"),
                    Released = Date(h.Str("date_created")), GameVersions = Strings(h, "versions"), Position = f.Offset + i,
                    Loaders = tags.Where(LoaderNames.Contains).ToList(), Tags = tags.Where(t => !LoaderNames.Contains(t)).ToList(),
                    PageUrl = "https://modrinth.com/" + (f.Kind == ProjectKind.Mod ? "mod/" : "resourcepack/") + h.Str("slug"),
                };
            }).ToList();
        }

        public CatalogDetails Details(CatalogItem item, CancellationToken cancel)
        {
            var p = (JObj)Ask("Modrinth", Api + "project/" + E(item.Id), null, null, cancel);
            return new CatalogDetails { Description = Plain(p.Str("body")), Screenshots = p.Objs("gallery").Select(g => g.Str("url")).Where(u => u.StartsWith(Cdn, StringComparison.Ordinal)).Take(8).ToList() };
        }

        public CatalogFile Latest(string projectId, ProjectKind kind, string gameVersion, string loader, CancellationToken cancel)
        {
            var url = Api + "project/" + E(projectId) + "/version?game_versions=" + E("[\"" + gameVersion + "\"]");
            if (kind == ProjectKind.Mod) url += "&loaders=" + E("[\"" + loader + "\"]");
            var versions = ((List<object>)Ask("Modrinth", url, null, null, cancel)).OfType<JObj>().ToList();
            var v = versions.FirstOrDefault(x => x.Str("version_type") == "release") ?? versions.FirstOrDefault();
            if (v == null) return null;
            var files = v.Objs("files").ToList();
            var file = files.FirstOrDefault(x => x.Bool("primary")) ?? files.FirstOrDefault();
            if (file == null) return null;
            var hashes = file.Obj("hashes");
            var link = file.Str("url");
            var deps = v.Objs("dependencies").Where(d => d.Str("project_id").Length > 0).ToList();
            return new CatalogFile
            {
                Source = Key, ProjectId = projectId, FileName = file.Str("filename"), VersionName = v.Str("version_number"), Url = link,
                Hash = hashes == null ? "" : hashes.Str("sha512"), HashKind = "sha512", CanDownload = link.StartsWith(Cdn, StringComparison.Ordinal),
                Requires = deps.Where(d => d.Str("dependency_type") == "required").Select(d => d.Str("project_id")).ToList(),
                Incompatible = deps.Where(d => d.Str("dependency_type") == "incompatible").Select(d => d.Str("project_id")).ToList(),
            };
        }

        public Dictionary<string, string> Titles(IList<string> ids, CancellationToken cancel)
        {
            if (ids.Count == 0) return new Dictionary<string, string>();
            var json = Json.Write(ids.Cast<object>().ToList());
            return ((List<object>)Ask("Modrinth", Api + "projects?ids=" + E(json), null, null, cancel)).OfType<JObj>().ToDictionary(p => p.Str("id"), p => p.Str("title"));
        }
    }

    /// <summary>Офіційний CurseForge Core API з ключем користувача.</summary>
    public class CurseForgeSource : CatalogSource, ICatalogSource
    {
        const string Api = "https://api.curseforge.com/v1/";
        const int Game = 432, ModClass = 6, PackClass = 12;
        public const int Page = 30;
        readonly Dictionary<string, string> headers;

        public CurseForgeSource(IHttp http, string apiKey) : base(http)
        {
            headers = new Dictionary<string, string> { { "x-api-key", apiKey }, { "Accept", "application/json" } };
        }
        public string Key { get { return "curseforge"; } }

        public static int LoaderType(string loader)
        {
            return loader == "forge" ? 1 : loader == "fabric" ? 4 : loader == "quilt" ? 5 : loader == "neoforge" ? 6 : 0;
        }

        public string SearchUrl(string term, CatalogFilter f)
        {
            var category = Categories.Find(f.Kind == ProjectKind.Mod ? Categories.Mods : Categories.Packs, f.Category);
            if (category != null && term.Length == 0) term = category.Keyword;
            var field = f.Sort == "downloads" ? 6 : f.Sort == "rating" ? 12 : f.Sort == "date" ? 11 : f.Sort == "name" ? 4 : 2;
            var url = Api + "mods/search?gameId=" + Game + "&classId=" + (f.Kind == ProjectKind.Mod ? ModClass : PackClass) +
                "&pageSize=" + Page + "&index=" + f.Offset + "&sortField=" + field + "&sortOrder=" + (f.Sort == "name" ? "asc" : "desc");
            if (term.Length > 0) url += "&searchFilter=" + E(term);
            if (f.GameVersion.Length > 0)
            {
                url += "&gameVersion=" + E(f.GameVersion);
                if (f.Kind == ProjectKind.Mod && LoaderType(f.Loader) > 0) url += "&modLoaderType=" + LoaderType(f.Loader);
            }
            return url;
        }

        public List<CatalogItem> Search(string term, CatalogFilter f, CancellationToken cancel)
        {
            var reply = (JObj)Ask("CurseForge", SearchUrl(term, f), headers, null, cancel);
            return reply.Objs("data").Select((m, i) =>
            {
                var indexes = m.Objs("latestFilesIndexes").ToList();
                var logo = m.Obj("logo");
                var links = m.Obj("links");
                return new CatalogItem
                {
                    Source = Key, Id = m.Long("id").ToString(CultureInfo.InvariantCulture), Slug = m.Str("slug"), Title = m.Str("name"),
                    Author = m.Objs("authors").Select(a => a.Str("name")).FirstOrDefault() ?? "", Summary = m.Str("summary"),
                    IconUrl = logo == null ? "" : logo.Str("thumbnailUrl"), Downloads = m.Long("downloadCount"), Likes = m.Long("thumbsUpCount"),
                    Released = Date(m.Str("dateReleased")), PageUrl = links == null ? "" : links.Str("websiteUrl"), Position = f.Offset + i,
                    GameVersions = indexes.Select(x => x.Str("gameVersion")).Where(v => v.Length > 0).Distinct().ToList(),
                    Loaders = indexes.Select(x => new[] { "", "forge", "", "", "fabric", "quilt", "neoforge" }.ElementAtOrDefault((int)x.Long("modLoader"))).Where(l => !string.IsNullOrEmpty(l)).Distinct().ToList(),
                    Tags = m.Objs("categories").Select(c => c.Str("name")).ToList(),
                };
            }).ToList();
        }

        public CatalogDetails Details(CatalogItem item, CancellationToken cancel)
        {
            var mod = ((JObj)Ask("CurseForge", Api + "mods/" + E(item.Id), headers, null, cancel)).Obj("data") ?? new JObj();
            var text = ((JObj)Ask("CurseForge", Api + "mods/" + E(item.Id) + "/description", headers, null, cancel)).Str("data");
            return new CatalogDetails { Description = Plain(text), Screenshots = mod.Objs("screenshots").Select(s => s.Str("url")).Where(Trusted).Take(8).ToList() };
        }

        /// <summary>Лише HTTPS із доменів CurseForge.</summary>
        public static bool Trusted(string url)
        {
            Uri u;
            return Uri.TryCreate(url, UriKind.Absolute, out u) && u.Scheme == Uri.UriSchemeHttps && u.Host.EndsWith(".forgecdn.net", StringComparison.OrdinalIgnoreCase);
        }

        public CatalogFile Latest(string projectId, ProjectKind kind, string gameVersion, string loader, CancellationToken cancel)
        {
            var url = Api + "mods/" + E(projectId) + "/files?pageSize=50&gameVersion=" + E(gameVersion);
            if (kind == ProjectKind.Mod) url += "&modLoaderType=" + LoaderType(loader);
            var files = ((JObj)Ask("CurseForge", url, headers, null, cancel)).Objs("data")
                .Where(x => x.Get("isAvailable") == null || x.Bool("isAvailable"))
                .OrderByDescending(x => Date(x.Str("fileDate"))).ToList();
            var file = files.FirstOrDefault(x => x.Long("releaseType") == 1) ?? files.FirstOrDefault();
            if (file == null) return null;
            var hash = file.Objs("hashes").FirstOrDefault(h => h.Long("algo") == 1);
            var link = file.Str("downloadUrl");
            var deps = file.Objs("dependencies").ToList();
            Func<long, List<string>> related = type => deps.Where(d => d.Long("relationType") == type).Select(d => d.Long("modId").ToString(CultureInfo.InvariantCulture)).ToList();
            return new CatalogFile
            {
                Source = Key, ProjectId = projectId, FileName = file.Str("fileName"), VersionName = file.Str("displayName"), Url = link,
                Hash = hash == null ? "" : hash.Str("value"), HashKind = "sha1", CanDownload = Trusted(link),
                Requires = related(3), Incompatible = related(5),
            };
        }

        public Dictionary<string, string> Titles(IList<string> ids, CancellationToken cancel)
        {
            if (ids.Count == 0) return new Dictionary<string, string>();
            var body = System.Text.Encoding.UTF8.GetBytes(Json.Write(JObj.Of("modIds", ids.Select(i => (object)long.Parse(i, CultureInfo.InvariantCulture)).ToList())));
            return ((JObj)Ask("CurseForge", Api + "mods", headers, body, cancel)).Objs("data")
                .ToDictionary(m => m.Long("id").ToString(CultureInfo.InvariantCulture), m => m.Str("name"));
        }
    }
}
