using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Friends;
using MyLauncher.Java;
using MyLauncher.Launch;
using MyLauncher.Settings;
using MyLauncher.Versions;

class FakeHttp : IHttp
{
    public readonly Dictionary<string, byte[]> Pages = new Dictionary<string, byte[]>();
    public readonly List<string> Calls = new List<string>();
    public bool Offline;
    /// <summary>Довільна відповідь (коди, заголовки, збої); null - звичайна сторінка.</summary>
    public Func<string, HttpReply> Hook;
    public void Add(string url, string text) { Pages[url] = Encoding.UTF8.GetBytes(text); }
    public HttpReply Send(string method, string url, byte[] body, string contentType, IDictionary<string, string> headers, int timeoutSeconds)
    {
        lock (Calls) Calls.Add(url);
        if (Offline) throw new NetworkException("offline");
        if (Hook != null) { var reply = Hook(url); if (reply != null) return reply; }
        byte[] data;
        return Pages.TryGetValue(url, out data) ? new HttpReply { Status = 200, Body = data } : new HttpReply { Status = 404 };
    }
}

class PlainProtector : ISecretProtector
{
    public string Seal(JObj secret) { return Convert.ToBase64String(Encoding.UTF8.GetBytes("sealed:" + Json.Write(secret))); }
    public JObj Unseal(string blob)
    {
        return string.IsNullOrEmpty(blob) ? new JObj() : Json.ParseObject(Encoding.UTF8.GetString(Convert.FromBase64String(blob)).Substring(7));
    }
}

static class Program
{
    static int passed, failed;
    static string root;

    static void Test(string name, Action<string> body)
    {
        var dir = Path.Combine(root, "t" + (passed + failed));
        Directory.CreateDirectory(dir);
        try { body(dir); passed++; }
        catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + ": " + e); }
    }

    static void Eq<T>(T actual, T expected)
    {
        if (!Equals(actual, expected)) throw new Exception("expected <" + expected + "> got <" + actual + ">");
    }

    static void True(bool value, string what = "condition") { if (!value) throw new Exception(what); }

    static E Throws<E>(Action action) where E : Exception
    {
        try { action(); }
        catch (E e) { return e; }
        throw new Exception("expected " + typeof(E).Name);
    }

    static int Main(string[] args)
    {
        // Режим для порівняння з Python-версією: друкує команду запуску для готової папки гри.
        if (args.Length > 0 && args[0] == "command")
        {
            var options = new LaunchOptions
            {
                JavaPath = "java",
                Identity = new LaunchIdentity { Username = "Steve_1", Uuid = AccountStore.OfflineUuid("Steve_1") },
                Server = args.Length > 3 ? Servers.ParseAddress(args[3], "java") : null,
            };
            foreach (var a in GameCommand.Build(args[1], args[2], new VersionCatalog(new FakeHttp { Offline = true }), options)) Console.WriteLine(a);
            return 0;
        }
        if (args.Length > 0 && args[0] == "nbt")
        {
            Console.WriteLine(GameServerList.Add(args[1], args[2], args[3], int.Parse(args[4])));
            foreach (var s in GameServerList.Addresses(args[1])) Console.WriteLine(s);
            return 0;
        }
        if (args.Length > 0 && args[0] == "friends") return FriendsLive(args[1], args[2]);

        root = Path.Combine(Path.GetTempPath(), "ml-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        RunAll();
        Directory.Delete(root, true);
        Console.WriteLine("passed " + passed + ", failed " + failed);
        return failed == 0 ? 0 : 1;
    }

    static int FriendsLive(string dir, string url)
    {
        var protector = new PlainProtector();
        var a = new FriendsClient(Path.Combine(dir, "a"), new Http(), protector);
        var b = new FriendsClient(Path.Combine(dir, "b"), new Http(), protector);
        a.SetServer(url);
        b.SetServer(url);
        a.Register("Олена");
        b.Register("Bob");
        Eq(a.SendRequest(b.Code).Str("result"), "pending");
        var incoming = b.Overview().Objs("incoming").Single();
        b.Accept(incoming.Str("id"));
        var state = new GameState();
        state.Start("1.21.1", null);
        state.Feed("[Render thread/INFO]: Connecting to play.example.net, 25565");
        a.Heartbeat(state.Payload(true));
        var data = b.Overview();
        var friend = data.Objs("friends").Single();
        string level;
        var text = FriendLogic.Describe(friend, data.Long("now"), out level);
        Eq(level, "playing");
        True(text.Contains("play.example.net:25565"), text);
        var reloaded = new FriendsClient(Path.Combine(dir, "a"), new Http(), protector);
        True(reloaded.Enabled, "token survives restart");
        Eq(Throws<FriendsException>(() => reloaded.SendRequest("ZZZZ-ZZZZ")).Code, "not_found");
        Eq(Throws<FriendsException>(() => reloaded.SendRequest(reloaded.Code)).Code, "self");
        b.Remove(friend.Str("id"));
        b.DeleteAccount();
        a.Offline();
        Console.WriteLine("friends live OK");
        return 0;
    }

    static void RunAll()
    {
        PresentationTests.Run(Test);
        ReleaseTests.Run(Test);
        ImportTests.Run(Test);
        V29Tests.Run(Test);
        CatalogTests.Register(Test);
        XamlTests.Run(Test);
        Test("json", d =>
        {
            var o = Json.ParseObject("{\"a\": [1, 2.5, true, null, \"x\\u0041\\n\"], \"б\": {\"c\": -7}}");
            Eq(o.Arr("a").Count, 5);
            Eq((string)o.Arr("a")[4], "xA\n");
            Eq(o.Obj("б").Long("c"), -7L);
            Eq(Json.ParseObject(Json.Write(o)).Obj("б").Long("c"), -7L);
            Throws<FormatException>(() => Json.Parse("{\"a\":}"));
        });
        Test("command line quoting", d =>
        {
            Eq(CommandLine.Quote("a b"), "\"a b\"");
            Eq(CommandLine.Quote("C:\\x y\\"), "\"C:\\x y\\\\\"");
            Eq(CommandLine.Quote("say \"hi\""), "\"say \\\"hi\\\"\"");
            Eq(CommandLine.Split("-Da=1  \"-Db=x y\" -c").Count, 3);
        });
        Test("offline uuid like 2.3", d =>
        {
            Eq(AccountStore.OfflineUuid("Notch"), "b50ad385-829d-3141-a216-7e7d7539ba7f");
            True(AccountStore.ValidNick("abc_1") && !AccountStore.ValidNick("ab") && !AccountStore.ValidNick("імя1"));
        });
        Test("accounts: secrets sealed, no duplicates, logout", d =>
        {
            var store = new AccountStore(d, new PlainProtector());
            True(store.AddOffline("Steve", "", true));
            True(!store.AddOffline("steve", "", true));
            store.Put("ely", "Alex", "u1", JObj.Of("access", "TOKEN123"));
            True(!File.ReadAllText(Path.Combine(d, "accounts.json")).Contains("TOKEN123"), "plain token");
            var again = new AccountStore(d, new PlainProtector());
            Eq(again.Active, "ely:u1");
            Eq(again.Secret(again.Get()).Str("access"), "TOKEN123");
            again.Remove("ely:u1");
            Eq(again.Active, "");
            Eq(new AccountStore(d, new PlainProtector()).Accounts.Count, 1);
        });
        Test("ely 2fa and injector checksum", d =>
        {
            var http = new FakeHttp();
            var jar = Encoding.UTF8.GetBytes("jar");
            http.Add("https://authlib-injector.yushi.moe/artifact/latest.json",
                "{\"download_url\":\"https://x/a.jar\",\"checksums\":{\"sha256\":\"" + Files.Sha256(jar) + "\"}}");
            http.Add("https://x/a.jar", "tampered");
            var ely = new ElyBy(http, new AccountStore(d, new PlainProtector()));
            Throws<AuthException>(() => ely.EnsureInjector(d));
            http.Pages["https://x/a.jar"] = jar;
            True(File.Exists(ely.EnsureInjector(d)));
        });
        Test("microsoft login url uses PKCE", d =>
        {
            var url = MicrosoftAuth.LoginUrl("cid", "st", "verifier");
            True(url.Contains("code_challenge_method=S256") && url.Contains("state=st") && !url.Contains("client_secret"));
            Eq(Throws<AuthException>(() => new MicrosoftAuth(new FakeHttp(), new AccountStore(d, new PlainProtector())).Login("", CancellationToken.None)).Code, "no_client_id");
        });
        Test("config keeps 2.3 keys and migrates", d =>
        {
            var path = Path.Combine(d, "launcher_config.json");
            File.WriteAllText(path, "{\"username\":\"Old\",\"theme\":\"summer\",\"low_end\":false,\"future\":5}");
            var cfg = Config.Load(path);
            Eq(cfg.Theme, "classic");
            Eq(cfg.JvmProfile, "standard");
            cfg.Save();
            Eq(Json.ReadFile(path).Long("future"), 5L);
            File.WriteAllText(path, "{broken");
            Eq(Config.Load(path).Username, "Player");
            True(File.Exists(Path.Combine(d, "launcher_config.broken.json")));
        });
        Test("storage: move, verify, rollback, delete old", d =>
        {
            var old = Path.Combine(d, "old");
            Directory.CreateDirectory(Path.Combine(old, "saves"));
            File.WriteAllText(Path.Combine(old, "saves", "w.dat"), "world");
            File.WriteAllText(Path.Combine(old, "accounts.json"), "{}");
            var storage = new Storage(Path.Combine(d, "settings"), old);
            Eq(storage.Init(), old);
            var target = Path.Combine(d, "new");
            var cancel = new CancellationTokenSource();
            cancel.Cancel();
            Eq(Throws<StorageException>(() => storage.Transfer(old, target, true, null, cancel.Token)).Code, "cancelled");
            True(!Directory.Exists(target), "rollback");
            Eq(storage.GameDir, old);
            Eq(Throws<StorageException>(() => storage.CheckTarget(Path.Combine(old, "in"), old, 0)).Code, "nested");
            var result = storage.Transfer(old, target, true, null, CancellationToken.None);
            Eq(new Storage(Path.Combine(d, "settings"), old).Init(), target);
            Eq(File.ReadAllText(Path.Combine(target, "saves", "w.dat")), "world");
            Eq(storage.DeleteOld(old, result.Files, target), 2);
            Eq(Storage.Rebase(Path.Combine(old, "skins", "a.png"), old, target), Path.Combine(target, "skins", "a.png"));
        });
        Test("storage: clean mode carries accounts only", d =>
        {
            var old = Path.Combine(d, "old");
            Directory.CreateDirectory(Path.Combine(old, "saves"));
            File.WriteAllText(Path.Combine(old, "accounts.json"), "{}");
            var storage = new Storage(Path.Combine(d, "s"), old);
            var target = Path.Combine(d, "clean");
            Eq(storage.Transfer(old, target, false, null, CancellationToken.None).Files.Count, 1);
            True(!Directory.Exists(Path.Combine(target, "saves")));
        });
        Test("portable pointer is relative", d =>
        {
            File.WriteAllText(Path.Combine(d, "portable.flag"), "");
            var storage = Storage.Default(d);
            True(storage.Portable);
            Eq(storage.Init(), Path.Combine(d, "data", "game"));
            storage.SetGameDir(storage.DefaultGameDir);
            True(!File.ReadAllText(storage.PointerPath).Contains(Path.GetFileName(d)), "absolute path stored");
        });
        Test("path traversal blocked", d =>
        {
            Throws<IOException>(() => Files.SafeCombine(d, "../evil"));
            Throws<VersionNotFoundException>(() => VersionCatalog.JsonPath(d, "../evil"));
        });
        Test("versions: kinds, base, heavy, pack format", d =>
        {
            Eq(VersionCatalog.Kind("1.20.1-forge-47.2.0"), "forge");
            Eq(VersionCatalog.Kind("neoforge-21.1.77"), "neoforge");
            Eq(VersionCatalog.Kind("b1.7.3", new Dictionary<string, string> { { "b1.7.3", "old_beta" } }), "old");
            Eq(VersionCatalog.BaseVersion("fabric-loader-0.16.0-1.21.1", d), "1.21.1");
            Eq(VersionCatalog.BaseVersion("neoforge-21.1.77", d), "1.21.1");
            Eq(VersionCatalog.BaseVersion("neoforge-26.1.0.5", d), "26.1");
            True(VersionCatalog.IsHeavy("1.21.11") && VersionCatalog.IsHeavy("26.4.2") && !VersionCatalog.IsHeavy("26.5") && !VersionCatalog.IsHeavy("1.21.1"));
            Eq(VersionCatalog.PackFormat("1.12.2", d), 3);
            Eq(LoaderInstaller.LatestForge(new[] { "1.20.1-47.2.0", "1.20.1-47.10.0", "1.20-46.0.1" }, "1.20.1"), "1.20.1-47.10.0");
            Eq(LoaderInstaller.LatestNeoForge(new[] { "21.1.9", "21.1.10", "21.1.11-beta", "21.11.1" }, "1.21.1"), "21.1.10");
        });
        Test("install, repair damaged file, offline", d =>
        {
            var http = new FakeHttp();
            var client = Encoding.UTF8.GetBytes("client-jar");
            var lib = Encoding.UTF8.GetBytes("library");
            var asset = Encoding.UTF8.GetBytes("asset");
            var hash = Files.Sha1(asset);
            var index = "{\"objects\":{\"a.txt\":{\"hash\":\"" + hash + "\",\"size\":5}},\"virtual\":true}";
            var json = "{\"id\":\"1.0\",\"type\":\"release\",\"mainClass\":\"M\",\"assets\":\"legacy\"," +
                "\"downloads\":{\"client\":{\"url\":\"https://x/c.jar\",\"sha1\":\"" + Files.Sha1(client) + "\",\"size\":10}}," +
                "\"assetIndex\":{\"id\":\"legacy\",\"url\":\"https://x/i.json\",\"sha1\":\"" + Files.Sha1(Encoding.UTF8.GetBytes(index)) + "\"}," +
                "\"libraries\":[{\"name\":\"a.b:c:1\",\"downloads\":{\"artifact\":{\"url\":\"https://x/l.jar\",\"path\":\"a/b/c/1/c-1.jar\",\"sha1\":\"" + Files.Sha1(lib) + "\",\"size\":7}}}]}";
            http.Add(VersionCatalog.ManifestUrl, "{\"versions\":[{\"id\":\"1.0\",\"type\":\"release\",\"url\":\"https://x/v.json\"}]}");
            http.Add("https://x/v.json", json);
            http.Add("https://x/i.json", index);
            http.Pages["https://x/c.jar"] = client;
            http.Pages["https://x/l.jar"] = lib;
            http.Pages["https://resources.download.minecraft.net/" + hash.Substring(0, 2) + "/" + hash] = asset;
            var installer = new GameInstaller(http, new VersionCatalog(http));
            True(installer.Install(d, "1.0", false, true, new NullProgress(), CancellationToken.None) >= 3);
            True(File.Exists(Path.Combine(d, "assets", "virtual", "legacy", "a.txt")), "virtual assets");
            Eq(installer.Install(d, "1.0", true, true, new NullProgress(), CancellationToken.None), 0);
            var jar = Path.Combine(d, "libraries", "a", "b", "c", "1", "c-1.jar");
            File.WriteAllText(jar, "damaged"); // той самий розмір
            Eq(installer.Install(d, "1.0", true, true, new NullProgress(), CancellationToken.None), 1);
            Eq(File.ReadAllText(jar), "library");
            http.Pages["https://x/c.jar"] = Encoding.UTF8.GetBytes("evil-bytes");
            File.Delete(GameInstaller.JarPath(d, "1.0"));
            Throws<NetworkException>(() => installer.Install(d, "1.0", false, true, new NullProgress(), CancellationToken.None));
            True(!File.Exists(GameInstaller.JarPath(d, "1.0")), "bad file must not be written");
            http.Offline = true;
            Eq(new VersionCatalog(http).Fetch(d, false).Single(), "1.0");
        });
        Test("fabric profile install and launch command", d =>
        {
            var http = new FakeHttp();
            var client = Encoding.UTF8.GetBytes("jar");
            Files.WriteText(VersionCatalog.JsonPath(d, "1.21.1"), "{\"id\":\"1.21.1\",\"type\":\"release\",\"mainClass\":\"Vanilla\",\"libraries\":[]," +
                "\"arguments\":{\"jvm\":[\"-cp\",\"${classpath}\"],\"game\":[\"--username\",\"${auth_player_name}\"]}}");
            File.WriteAllBytes(GameInstaller.JarPath(d, "1.21.1"), client);
            http.Add("https://meta.fabricmc.net/v2/versions/loader/1.21.1", "[{\"loader\":{\"version\":\"0.16.0\",\"stable\":true}}]");
            http.Add("https://meta.fabricmc.net/v2/versions/loader/1.21.1/0.16.0/profile/json",
                "{\"inheritsFrom\":\"1.21.1\",\"mainClass\":\"Knot\",\"arguments\":{\"game\":[],\"jvm\":[\"-DFabric\"]},\"libraries\":[{\"name\":\"net.fabricmc:loader:0.16.0\",\"url\":\"https://maven.fabricmc.net/\"}]}");
            http.Add("https://maven.fabricmc.net/net/fabricmc/loader/0.16.0/loader-0.16.0.jar", "loader");
            var installer = new LoaderInstaller(new GameInstaller(http, new VersionCatalog(http)));
            var id = installer.Install(d, "fabric", "1.21.1", "", new NullProgress(), CancellationToken.None);
            Eq(id, "fabric-loader-0.16.0-1.21.1");
            var cmd = GameCommand.Build(d, id, new VersionCatalog(http), new LaunchOptions
            {
                JavaPath = "java", Identity = new LaunchIdentity { Username = "N", Uuid = "u" },
                Server = new ServerTarget { Host = "h", Port = 1 }, Jvm = GameCommand.JvmArguments(2, "low", "")
            });
            True(cmd.Contains("Knot") && cmd.Contains("-DFabric") && cmd.Contains("--quickPlayMultiplayer") && cmd.Contains("h:1"), string.Join(" ", cmd));
            True(cmd.Any(a => a.Contains("loader-0.16.0.jar") && a.Contains(id + ".jar")), "classpath");
        });
        Test("jvm arguments", d =>
        {
            Eq(string.Join(" ", GameCommand.JvmArguments(4, "max", "-XX:+UseG1GC -Xms2G")), "-Xmx4G -XX:-UsePerfData -XX:+DisableExplicitGC -XX:+UseG1GC -Xms2G");
            Eq(string.Join(" ", GameCommand.JvmArguments(2, "low", "")), "-Xmx2G -Xms512M -XX:-UsePerfData -XX:+UseSerialGC");
        });
        Test("java compatibility", d =>
        {
            Eq(JavaLocator.ParseMajor("openjdk version \"1.8.0_412\""), 8);
            Eq(JavaLocator.ParseMajor("openjdk version \"21.0.3\" 2024-04-16"), 21);
            True(JavaLocator.Compatible(21, 17, new JObj()) && !JavaLocator.Compatible(17, 21, new JObj()) && !JavaLocator.Compatible(17, 8, new JObj()));
        });
        Test("optimizer apply and restore", d =>
        {
            File.WriteAllText(Path.Combine(d, "options.txt"), "renderDistance:12\nkey:keep\n");
            var cfg = Config.Load(Path.Combine(d, "c.json"));
            cfg.JvmProfile = "standard";
            Optimizer.Apply(d, cfg, "1.12.2", "max");
            Optimizer.Apply(d, cfg, "1.12.2", "balanced");
            True(File.ReadAllText(Path.Combine(d, "options.txt")).Contains("renderDistance:6"));
            True(Optimizer.Restore(d, cfg));
            Eq(File.ReadAllText(Path.Combine(d, "options.txt")), "renderDistance:12\nkey:keep\n");
            Eq(cfg.JvmProfile, "standard");
            Eq(Optimizer.MaxAllowedRam(8, true), 6);
            Eq(Optimizer.RecommendedRam(16, 14, true), 5);
        });
        Test("backup excludes accounts", d =>
        {
            File.WriteAllText(Path.Combine(d, "options.txt"), "a:1");
            File.WriteAllText(Path.Combine(d, "accounts.json"), "secret");
            var config = Path.Combine(d, "launcher_config.json");
            File.WriteAllText(config, "{}");
            var zip = Backup.Create(d, config);
            using (var z = ZipFile.OpenRead(zip)) Eq(z.GetEntry("accounts.json"), null);
            File.WriteAllText(Path.Combine(d, "options.txt"), "a:2");
            Eq(Backup.Restore(d, config, zip), 2);
            Eq(File.ReadAllText(Path.Combine(d, "options.txt")), "a:1");
        });
        Test("skin pack", d =>
        {
            var png = Path.Combine(d, "s.png");
            var head = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 64, 0, 0, 0, 32 };
            File.WriteAllBytes(png, head);
            Eq(SkinPack.Validate(png), null);
            SkinPack.Build(png, "1.21.1", d);
            SkinPack.SetEnabled("1.21.1", d, true);
            True(File.ReadAllText(Path.Combine(d, "options.txt")).Contains("resourcePacks:[\"vanilla\",\"file/launcher_skin.zip\"]"));
            SkinPack.SetEnabled("1.21.1", d, false);
            True(!File.ReadAllText(Path.Combine(d, "options.txt")).Contains("launcher_skin"));
            var quads = SkinModel.Quads(SkinModel.DefaultSkin(), 25, false, 320);
            True(quads.Count > 500 && quads.All(q => q.X.All(x => x > -20 && x < 250)));
        });
        Test("servers: addresses and game list", d =>
        {
            Eq(Servers.ParseAddress("a.net:123", "java").Port, 123);
            Eq(Servers.ParseAddress("a.net", "bedrock").Port, 19132);
            Throws<FormatException>(() => Servers.ParseAddress("a b", "java"));
            Eq(GameServerList.Add(d, "Мій", "a.net", 25565), "added");
            Eq(GameServerList.Add(d, "x", "A.NET", 25565), "exists");
            True(!GameServerList.Remove(d, "інша назва", "a.net", 25565));
            True(GameServerList.Remove(d, "Мій", "a.net", 25565));
            File.WriteAllText(Path.Combine(d, "servers.dat"), "garbage");
            Eq(GameServerList.Add(d, "n", "b.net", 25565), "unreadable");
            Eq(File.ReadAllText(Path.Combine(d, "servers.dat")), "garbage");
        });
        Test("bedrock, tlauncher, join version", d =>
        {
            Eq(Bedrock.ParseAppx("{\"Name\":\"Microsoft.MinecraftUWP\",\"Version\":\"1.2\"}")["release"], "1.2");
            var p = Path.Combine(d, "t.properties");
            File.WriteAllText(p, "account.username=Steve\npassword=hunter22\nusername=ab\n");
            Eq(string.Join(",", TLauncherImport.ParseFile(p)), "Steve");
            var join = FriendLogic.ResolveVersion("fabric-loader-0.16.0-1.21.1", new[] { "1.21.1" }, new string[0]);
            True(join.Version == "1.21.1" && !join.Exact);
        });
        Test("updater verifies checksum", d =>
        {
            var http = new FakeHttp();
            http.Add("https://api.github.com/repos/o/r/releases/latest", "{\"tag_name\":\"v9.0.0\",\"assets\":[{\"name\":\"s.exe\",\"browser_download_url\":\"https://x/s\"},{\"name\":\"s.exe.sha256\",\"browser_download_url\":\"https://x/h\"}]}");
            http.Add("https://x/s", "setup");
            http.Add("https://x/h", new string('0', 64));
            var updater = new Updater(http, "o/r");
            updater.Wait = ms => { };
            var info = updater.Check("3.0.0", "s.exe").Info;
            Throws<IOException>(() => updater.Download(info, d));
            http.Add("https://x/h", Files.Sha256(Encoding.UTF8.GetBytes("setup")) + "  s.exe");
            True(File.Exists(updater.Download(info, d)));
            Eq(updater.Check("9.0.0", "s.exe").State, UpdateState.UpToDate);
            Eq(updater.Check("3.0.0", "other.exe").State, UpdateState.MissingFiles); // файлів у релізі ще нема
            True(System.Text.RegularExpressions.Regex.IsMatch(MyLauncher.Launch.GameCommand.LauncherVersion, @"^\d+\.\d+\.\d+$"), "version");
        });
        Test("translations", d =>
        {
            I18n.Loader = code => "{\"Версія {v}\": \"Version {v}\"}";
            I18n.SetLanguage("en");
            Eq(I18n.T("Версія {v}", "v", "1.0"), "Version 1.0");
            I18n.SetLanguage("uk");
            Eq(I18n.T("Версія {v}", "v", "1.0"), "Версія 1.0");
        });
    }
}
