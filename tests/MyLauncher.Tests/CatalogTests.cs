using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MyLauncher.Catalog;
using MyLauncher.Core;
using MyLauncher.Downloads;

static class CatalogTests
{
    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }

    static string Sha512(byte[] data)
    {
        using (var sha = SHA512.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    static string Version(string file, byte[] data, string deps)
    {
        return "[{\"version_type\":\"release\",\"version_number\":\"1.0\",\"dependencies\":[" + deps + "],\"files\":[{\"primary\":true,\"filename\":\"" + file +
            "\",\"url\":\"https://cdn.modrinth.com/" + file + "\",\"hashes\":{\"sha512\":\"" + Sha512(data) + "\"}}]}]";
    }

    public static void Register(Action<string, Action<string>> test)
    {
        test("catalog: Ukrainian queries", d =>
        {
            var cases = new[]
            {
                "Хочу мод на меблі|furniture|furniture", "Мод на машини|car|vehicles", "Хочу більше руд|ore|ores", "Мод на зброю|gun|weapons",
                "Мод на нових тварин|animals|animals", "Мод на магію|magic|magic", "Мод на нові виміри|dimension|dimensions", "Мод на фермерство|farming|farming",
            };
            foreach (var c in cases.Select(x => x.Split('|')))
            {
                var q = UkrainianQuery.Parse(c[0]);
                Check(q.Terms.Contains(c[1]) && q.Category == c[2] && q.Unknown.Count == 0, c[0] + " -> " + string.Join(",", q.Terms) + " " + q.Category);
            }
            Check(UkrainianQuery.Parse("sodium").Terms.Single() == "sodium", "latin passes");
            Check(UkrainianQuery.Parse("квазікристал").Terms.Count == 0 && UkrainianQuery.Parse("квазікристал").Unknown.Count == 1, "unknown");
        });

        test("catalog: merge, disabled source, one source failing", d =>
        {
            var http = new FakeHttp();
            http.Hook = url =>
            {
                var body = url.StartsWith("https://api.modrinth.com/v2/search")
                    ? "{\"hits\":[{\"project_id\":\"a\",\"slug\":\"sofa\",\"title\":\"Sofa (Fabric)\",\"author\":\"Ann\",\"downloads\":10,\"versions\":[\"1.20.1\"],\"categories\":[\"fabric\"]}]}"
                    : url.StartsWith("https://api.curseforge.com/") ? "{\"data\":[{\"id\":7,\"slug\":\"sofa\",\"name\":\"Sofa\",\"downloadCount\":99,\"authors\":[{\"name\":\"ann\"}]}]}" : null;
                return body == null ? null : new HttpReply { Status = 200, Body = Encoding.UTF8.GetBytes(body) };
            };
            var filter = new CatalogFilter { GameVersion = "1.20.1", Loader = "fabric" };
            var query = UkrainianQuery.Parse("sofa");
            var both = new CatalogService(http, new ICatalogSource[] { new ModrinthSource(http), new CurseForgeSource(http, "k") }).Search(query, filter, CancellationToken.None);
            Check(both.Items.Count == 1 && both.Items[0].Source == "curseforge" && both.Items[0].Also.Source == "modrinth", "duplicates merged");
            http.Calls.Clear();
            var one = new CatalogService(http, new ICatalogSource[] { new ModrinthSource(http) }).Search(query, filter, CancellationToken.None);
            Check(one.Items.Single().Source == "modrinth" && http.Calls.All(u => u.Contains("modrinth")), "disabled source not asked");
            Check(Uri.UnescapeDataString(http.Calls[0]).Replace(" ", "").Contains("[\"versions:1.20.1\"],[\"categories:fabric\"]"), "filters: " + http.Calls[0]);
            var ok = http.Hook;
            http.Hook = url => url.Contains("curseforge") ? new HttpReply { Status = 403 } : ok(url);
            var half = new CatalogService(http, new ICatalogSource[] { new ModrinthSource(http), new CurseForgeSource(http, "bad") }).Search(query, filter, CancellationToken.None);
            Check(half.Items.Count == 1 && half.Errors.ContainsKey("curseforge"), "bad key keeps other results");
        });

        test("catalog: install with dependency, bad checksum leaves nothing", d =>
        {
            var main = Encoding.UTF8.GetBytes("main");
            var lib = Encoding.UTF8.GetBytes("lib");
            var http = new FakeHttp();
            const string api = "https://api.modrinth.com/v2/project/";
            var suffix = "/version?game_versions=" + Uri.EscapeDataString("[\"1.20.1\"]") + "&loaders=" + Uri.EscapeDataString("[\"fabric\"]");
            http.Add(api + "a" + suffix, Version("main.jar", main, "{\"project_id\":\"b\",\"dependency_type\":\"required\"}"));
            http.Add(api + "b" + suffix, Version("lib.jar", lib, ""));
            http.Pages["https://cdn.modrinth.com/main.jar"] = main;
            http.Pages["https://cdn.modrinth.com/lib.jar"] = Encoding.UTF8.GetBytes("tampered");
            var service = new CatalogService(http, new ICatalogSource[] { new ModrinthSource(http) });
            var plan = service.Plan(new CatalogItem { Source = "modrinth", Id = "a" }, ProjectKind.Mod, "1.20.1", "fabric", CancellationToken.None);
            Check(plan.Files.Count == 2 && plan.Manual.Count == 0, "dependency planned");
            var mods = Path.Combine(d, "mods");
            try { service.Install(plan, ProjectKind.Mod, mods, new NullProgress(), CancellationToken.None); throw new Exception("bad hash accepted"); }
            catch (IOException) { }
            Check(Directory.GetFiles(mods).Length == 0, "partial install left");
            http.Pages["https://cdn.modrinth.com/lib.jar"] = lib;
            Check(service.Install(plan, ProjectKind.Mod, mods, new NullProgress(), CancellationToken.None).Installed.Count == 2, "installed");
            Check(service.Install(plan, ProjectKind.Mod, mods, new NullProgress(), CancellationToken.None).Kept.Count == 2, "existing kept");
            Check(!CatalogService.SafeName("../x.jar", ProjectKind.Mod) && !CatalogService.SafeName("x.exe", ProjectKind.Mod), "unsafe names");
        });

        test("ui: catalog search, sources and encrypted key", d =>
        {
            var http = new FakeHttp();
            http.Hook = url => url.StartsWith("https://api.modrinth.com/v2/search")
                ? new HttpReply { Status = 200, Body = Encoding.UTF8.GetBytes("{\"hits\":[{\"project_id\":\"a\",\"title\":\"Chairs\",\"author\":\"x\"}]}") } : null;
            var main = PresentationTests.Create(d, new FakeUi(), http);
            main.Navigate("catalog");
            Check(main.ModCatalog.Items.Count == 1 && main.ModCatalog.Message.Contains("CurseForge"), main.ModCatalog.Message);
            main.Settings.KeyInput = "secret-key";
            main.Settings.SaveKeyCommand.Execute(null);
            Check(!File.ReadAllText(main.App.Storage.ConfigPath).Contains("secret-key"), "key in plain text");
            main.Settings.ModsModrinth = false;
            main.Settings.RemoveKeyCommand.Execute(null);
            http.Calls.Clear();
            main.ModCatalog.SearchCommand.Execute(null);
            Check(main.ModCatalog.Items.Count == 0 && !http.Calls.Any(u => u.Contains("/search")), "disabled source");
        });
    }
}
