using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Java;
using MyLauncher.Launch;
using MyLauncher.Presentation;
using MyLauncher.Settings;

/// <summary>Тести 2.7: FPS Boost, режими графіки, JVM, оновлення. Modrinth і GitHub тут підроблені.</summary>
static class ReleaseTests
{
    static void Check(bool value, string what) { if (!value) throw new Exception(what); }

    static byte[] Jar(string entry, string text)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write(text);
        return memory.ToArray();
    }

    static byte[] FabricJar(string id, string extra = "") { return Jar("fabric.mod.json", "{\"id\":\"" + id + "\",\"x\":\"" + extra + "\"}"); }
    static byte[] ForgeJar(string id) { return Jar("META-INF/mods.toml", "modLoader=\"javafml\"\n[[mods]]\nmodId = \"" + id + "\"\n[[dependencies." + id + "]]\nmodId=\"forge\"\n"); }

    static string Sha512(byte[] data)
    {
        using (var sha = SHA512.Create()) return BitConverter.ToString(sha.ComputeHash(data)).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>Одна версія проєкту в підробленому Modrinth.</summary>
    static void Publish(FakeHttp http, string project, string loader, string mc, byte[] jar, string number = "1.0",
        string dependencies = "", string file = null)
    {
        file = file ?? project + "-" + loader + "-" + number + ".jar";
        var link = "https://cdn.modrinth.com/data/" + file;
        http.Pages[link] = jar;
        http.Add(BoostMods.VersionsUrl(project, loader, mc), "[{\"id\":\"v-" + project + number + "\",\"project_id\":\"id-" + project +
            "\",\"version_number\":\"" + number + "\",\"version_type\":\"release\",\"loaders\":[\"" + loader + "\"],\"game_versions\":[\"" + mc + "\"]," +
            "\"dependencies\":[" + dependencies + "],\"files\":[{\"primary\":true,\"filename\":\"" + file + "\",\"url\":\"" + link +
            "\",\"hashes\":{\"sha512\":\"" + Sha512(jar) + "\"}}]}]");
    }

    static string Requires(string id) { return "{\"dependency_type\":\"required\",\"project_id\":\"" + id + "\"}"; }

    static BoostReport Install(FakeHttp http, string dir, string loader, string mc)
    {
        return BoostMods.Install(http, dir, loader, mc, new NullProgress(), CancellationToken.None);
    }

    static string[] Names(IEnumerable<BoostMod> mods) { return mods.Select(m => m.ModId).OrderBy(x => x).ToArray(); }

    static FakeHttp Fabric()
    {
        var http = new FakeHttp();
        Publish(http, "sodium", "fabric", "1.21.1", FabricJar("sodium"), "mc1.21.1-0.6.9-fabric");
        Publish(http, "lithium", "fabric", "1.21.1", FabricJar("lithium"));
        Publish(http, "ferrite-core", "fabric", "1.21.1", FabricJar("ferritecore"));
        Publish(http, "ebe", "fabric", "1.21.1", FabricJar("enhancedblockentities"), "0.11.0+1.21", Requires("fapi"));
        Publish(http, "fapi", "fabric", "1.21.1", FabricJar("fabric-api"));
        return http;
    }

    public static void Run(Action<string, Action<string>> test)
    {
        test("boost: mod ids for every loader", d =>
        {
            var path = Path.Combine(d, "a.jar");
            File.WriteAllBytes(path, ForgeJar("embeddium"));
            Check(BoostMods.ModId(path) == "embeddium", "forge toml: " + BoostMods.ModId(path));
            File.WriteAllBytes(path, Jar("META-INF/neoforge.mods.toml", "[[mods]]\nmodId='modernfix'\n"));
            Check(BoostMods.ModId(path) == "modernfix", "neoforge toml");
            File.WriteAllBytes(path, Jar("quilt.mod.json", "{\"quilt_loader\":{\"id\":\"q\"}}"));
            Check(BoostMods.ModId(path) == "q", "quilt json");
        });

        test("boost: resolves compatible set with dependencies, skips the rest", d =>
        {
            var http = Fabric();
            var report = Install(http, d, "fabric", "1.21.1");
            var installed = Names(BoostMods.Installed(d, "fabric", "1.21.1"));
            Check(string.Join(",", installed) == "enhancedblockentities,fabric-api,ferritecore,lithium,sodium", string.Join(",", installed));
            Check(report.Skipped.Count == 3 && report.Installed.Count == 5, "skipped: " + string.Join(",", report.Skipped.Select(s => s.Key)));
            var args = BoostMods.Prepare(d, "fabric-loader-0.16.0-1.21.1", true);
            Check(args.Count == 1 && args[0].StartsWith("-Dfabric.addMods=") && args[0].Contains("sodium"), "args");
            Check(BoostMods.Prepare(d, "1.21.1", true).Count == 0, "vanilla untouched");
            Check(BoostMods.Prepare(d, "fabric-loader-0.16.0-1.20.1", true).Count == 0, "other version untouched");
            // повторне встановлення нічого не завантажує
            var calls = http.Calls.Count(c => c.StartsWith("https://cdn."));
            var again = Install(http, d, "fabric", "1.21.1");
            Check(again.Kept.Count == 5 && again.Installed.Count == 0 && http.Calls.Count(c => c.StartsWith("https://cdn.")) == calls, "re-download");
        });

        test("boost: missing dependency and user's own mods", d =>
        {
            var http = Fabric();
            Publish(http, "ebe", "fabric", "1.21.1", FabricJar("enhancedblockentities"), "0.11.0", Requires("nowhere"));
            Directory.CreateDirectory(Path.Combine(d, "mods"));
            File.WriteAllBytes(Path.Combine(d, "mods", "my-sodium.jar"), FabricJar("sodium", "mine"));
            var report = Install(http, d, "fabric", "1.21.1");
            var installed = string.Join(",", Names(BoostMods.Installed(d, "fabric", "1.21.1")));
            Check(installed == "ferritecore,lithium", installed);
            Check(report.Skipped.Any(s => s.Key == "sodium") && report.Skipped.Any(s => s.Key == "ebe"), "reasons");
            BoostMods.Remove(d, "fabric", "1.21.1");
            Check(File.Exists(Path.Combine(d, "mods", "my-sodium.jar")), "user mod removed");
            Check(BoostMods.Installed(d, "fabric", "1.21.1").Count == 0, "removed");
        });

        test("boost: update, bad checksum keeps old set, cancel and offline", d =>
        {
            var http = Fabric();
            Install(http, d, "fabric", "1.21.1");
            Publish(http, "lithium", "fabric", "1.21.1", FabricJar("lithium", "2"), "2.0");
            http.Pages["https://cdn.modrinth.com/data/lithium-fabric-2.0.jar"] = Encoding.UTF8.GetBytes("tampered");
            try { Install(http, d, "fabric", "1.21.1"); throw new Exception("bad hash accepted"); }
            catch (IOException) { }
            Check(BoostMods.Installed(d, "fabric", "1.21.1").Any(m => m.File == "lithium-fabric-1.0.jar"), "old set kept");
            Check(!Directory.Exists(BoostMods.Folder(d, "fabric", "1.21.1") + ".new"), "staging left");
            Publish(http, "lithium", "fabric", "1.21.1", FabricJar("lithium", "2"), "2.0");
            var report = Install(http, d, "fabric", "1.21.1");
            Check(report.Updated.Single() == "lithium-fabric-2.0.jar" && report.Removed.Single() == "lithium-fabric-1.0.jar", "update");
            var cancel = new CancellationTokenSource();
            cancel.Cancel();
            try { BoostMods.Install(http, d, "fabric", "1.21.1", new NullProgress(), cancel.Token); throw new Exception("not cancelled"); }
            catch (OperationCanceledException) { }
            http.Offline = true;
            try { Install(http, d, "fabric", "1.21.1"); throw new Exception("offline"); }
            catch (NetworkException) { }
            Check(BoostMods.Installed(d, "fabric", "1.21.1").Count == 5, "set survives errors");
        });

        test("boost: forge copies only for that version and cleans only its copies", d =>
        {
            var http = new FakeHttp();
            Publish(http, "embeddium", "forge", "1.20.1", ForgeJar("embeddium"));
            Publish(http, "ferrite-core", "forge", "1.20.1", ForgeJar("ferritecore"));
            Publish(http, "modernfix", "forge", "1.20.1", ForgeJar("modernfix"));
            Install(http, d, "forge", "1.20.1");
            var mods = Path.Combine(d, "mods");
            Directory.CreateDirectory(mods);
            File.WriteAllBytes(Path.Combine(mods, "user.jar"), ForgeJar("user"));
            Check(BoostMods.Prepare(d, "1.20.1-forge-47.2.0", true).Count == 0, "no jvm args");
            Check(Directory.GetFiles(mods).Length == 4 && BoostMods.UserMods(d).Single() == "user.jar", "copied");
            BoostMods.Prepare(d, "1.12.2", true);
            Check(Directory.GetFiles(mods).Single().EndsWith("user.jar"), "cleanup on other version");
            BoostMods.Prepare(d, "1.20.1-forge-47.2.0", true);
            var changed = Path.Combine(mods, "embeddium-forge-1.0.jar");
            File.WriteAllText(changed, "edited by player");
            BoostMods.Prepare(d, "1.20.1-forge-47.2.0", false);
            Check(File.Exists(changed) && Directory.GetFiles(mods).Length == 2, "keeps edited file, removes own copies");
            // копія вже не вважається нашою
            Check(BoostMods.UserMods(d).Count == 2, "ownership released");
        });

        test("boost: neoforge falls back to embeddium, quilt to fabric builds", d =>
        {
            var http = new FakeHttp();
            Publish(http, "embeddium", "neoforge", "1.21.1", ForgeJar("embeddium"));
            Install(http, d, "neoforge", "1.21.1");
            Check(Names(BoostMods.Installed(d, "neoforge", "1.21.1")).Single() == "embeddium", "renderer fallback");
            var quilt = Fabric();
            Publish(quilt, "qsl", "quilt", "1.21.1", Jar("quilt.mod.json", "{\"quilt_loader\":{\"id\":\"qsl\"}}"));
            Publish(quilt, "ebe", "fabric", "1.21.1", FabricJar("enhancedblockentities"), "0.11.0", Requires("P7dR8mSH"));
            Install(quilt, d, "quilt", "1.21.1");
            var ids = Names(BoostMods.Installed(d, "quilt", "1.21.1"));
            Check(ids.Contains("sodium") && ids.Contains("qsl") && !ids.Contains("fabric-api"), string.Join(",", ids));
        });

        test("boost: old sodium needs indium for block entities", d =>
        {
            var http = new FakeHttp();
            Publish(http, "sodium", "fabric", "1.20.1", FabricJar("sodium"), "mc1.20.1-0.5.13-fabric");
            Publish(http, "ebe", "fabric", "1.20.1", FabricJar("enhancedblockentities"), "0.9+1.20.1");
            var report = Install(http, d, "fabric", "1.20.1");
            Check(report.Skipped.Any(s => s.Key == "ebe") && Names(BoostMods.Installed(d, "fabric", "1.20.1")).Single() == "sodium", "ebe without indium");
            Publish(http, "indium", "fabric", "1.20.1", FabricJar("indium"));
            Install(http, d, "fabric", "1.20.1");
            Check(BoostMods.Installed(d, "fabric", "1.20.1").Count == 3, "indium added");
        });

        test("boost: declared incompatibility and 2.6 folder", d =>
        {
            var http = Fabric();
            Publish(http, "lithium", "fabric", "1.21.1", FabricJar("lithium"), "1.0", "{\"dependency_type\":\"incompatible\",\"project_id\":\"id-sodium\"}");
            var legacy = Path.Combine(d, "boost-mods", "1.21.1");
            Directory.CreateDirectory(legacy);
            File.WriteAllBytes(Path.Combine(legacy, "old-sodium.jar"), FabricJar("sodium"));
            Check(BoostMods.Prepare(d, "fabric-loader-1-1.21.1", true).Single().Contains("old-sodium.jar"), "2.6 set still loads");
            Install(http, d, "fabric", "1.21.1");
            Check(!BoostMods.Installed(d, "fabric", "1.21.1").Any(m => m.ModId == "lithium"), "incompatible installed");
            Check(!Directory.Exists(legacy), "legacy replaced");
        });

        test("modes: only lower settings, restore keeps player's later edits", d =>
        {
            var options = Path.Combine(d, "options.txt");
            File.WriteAllText(options, "renderDistance:4\nparticles:2\nkey_jump:space\n");
            var cfg = Config.Load(Path.Combine(d, "c.json"));
            cfg.RamGb = 3; cfg.AutoRam = false; cfg.CloseOnLaunch = false;
            foreach (var level in Optimizer.BoostLevels)
            {
                Optimizer.Apply(d, cfg, "1.21.1", level);
                Check(File.ReadAllText(options).Contains("renderDistance:4\n"), level + " raised render distance");
                Check(File.ReadAllText(options).Contains("particles:2\n"), level + " raised particles");
                Check(!cfg.CloseOnLaunch && !cfg.HighPriority && cfg.JvmProfile == "auto", "launcher settings changed");
            }
            var text = File.ReadAllText(options);
            Check(text.Contains("entityShadows:false") && text.Contains("renderClouds:false") && text.Contains("graphicsMode:0"), text);
            File.WriteAllText(options, text.Replace("key_jump:space", "key_jump:ctrl"));
            Check(Optimizer.Restore(d, cfg), "restore");
            var after = File.ReadAllText(options);
            Check(after == "renderDistance:4\nparticles:2\nkey_jump:ctrl\n", after);
            Check(!cfg.AutoRam && cfg.RamGb == 3, "ram restored");
            var low = Optimizer.Options("1.21.1", "low").Select(o => o.Key).ToList();
            Check(!low.Contains("entityShadows") && !low.Contains("particles") && !low.Contains("graphicsMode"), "low keeps quality");
        });

        test("config: removed theme becomes autumn, new install defaults", d =>
        {
            var path = Path.Combine(d, "c.json");
            var fresh = Config.Load(path);
            Check(fresh.Theme == "autumn" && fresh.JvmProfile == "auto" && fresh.AutoRam, "defaults");
            File.WriteAllText(path, "{\"theme\":\"minecraft\",\"ui_v2\":true,\"ram_gb\":4,\"jvm_profile\":\"low\"}");
            var old = Config.Load(path);
            Check(old.Theme == "autumn" && !old.AutoRam && old.RamGb == 4 && old.JvmProfile == "low", "migration");
            Check(!Config.Themes.Contains("minecraft") && Config.Themes.Length == 5, "themes");
        });

        test("jvm: detection, obsolete flags, limits", d =>
        {
            var x86 = JavaInfo.Parse("sun.arch.data.model = 32\nopenjdk version \"1.8.0_402\"", true);
            Check(x86.Major == 8 && !x86.Is64Bit, "32-bit");
            var plan = JvmOptimizer.Build(6, "auto", "", x86, 8, 8);
            Check(plan.HeapMb == 1024 && plan.Args.Contains("-Xmx1G") && plan.Args.Contains("-XX:+UseSerialGC"), string.Join(" ", plan.Args));
            var java21 = new JavaInfo { Major = 21 };
            plan = JvmOptimizer.Build(6, "auto", "-XX:MaxPermSize=256m -XX:+UseConcMarkSweepGC -Xmx64G -Dkeep=1", java21, 8, 8);
            var line = string.Join(" ", plan.Args);
            Check(!line.Contains("PermSize") && !line.Contains("ConcMarkSweep") && !line.Contains("-Xmx64G") && line.Contains("-Xmx8G") && line.Contains("-Dkeep=1"), line);
            Check(line.IndexOf("UnlockExperimental") < line.IndexOf("G1NewSizePercent") && plan.Notes.Count == 3, "notes: " + plan.Notes.Count);
            Check(JvmOptimizer.Build(4, "auto", "", java21, 2, 8).Args.Contains("-XX:+UseSerialGC"), "weak cpu");
            var j9 = JvmOptimizer.Build(4, "auto", "", new JavaInfo { Major = 17, OpenJ9 = true }, 8, 8);
            Check(!j9.Args.Any(a => a.StartsWith("-XX:")), "openj9");
        });

        test("update: states, retries, rate limit, digest", d =>
        {
            const string api = "https://api.github.com/repos/o/r/releases/latest";
            var setup = Encoding.UTF8.GetBytes("setup-2.7.0");
            var http = new FakeHttp();
            var updater = new Updater(http, "o/r") { Wait = ms => { } };
            Check(updater.Check("2.6.0", "s.exe").State == UpdateState.RepoNotFound, "404 repository");
            http.Add(api, "{\"tag_name\":\"v2.7.0\",\"assets\":[{\"name\":\"s.exe\",\"digest\":\"sha256:" + Files.Sha256(setup) + "\",\"browser_download_url\":\"https://x/s\"}]}");
            var result = updater.Check("2.6.0", "s.exe");
            Check(result.State == UpdateState.Available && result.Info.Version == "2.7.0", "digest is enough");
            Check(updater.Check("2.7.0", "s.exe").State == UpdateState.UpToDate, "same version");
            var tries = 0;
            http.Hook = url => url == "https://x/s" ? new HttpReply { Status = 200, Body = ++tries < 3 ? new byte[] { 1 } : setup } : null;
            var percent = 0.0;
            var file = updater.Download(result.Info, d, p => percent = p);
            Check(tries == 3 && percent == 100 && File.ReadAllBytes(file).SequenceEqual(setup) && !File.Exists(file + ".part"), "retry");
            updater.Download(result.Info, d);
            Check(tries == 3, "verified file reused");
            File.Delete(file);
            http.Hook = url => new HttpReply { Status = 200, Body = new byte[] { 1 } };
            try { updater.Download(result.Info, d); throw new Exception("bad file accepted"); }
            catch (IOException) { }
            Check(!File.Exists(file) && !File.Exists(file + ".part"), "partial left");
            var limited = new HttpReply { Status = 403 };
            limited.Headers["X-RateLimit-Remaining"] = "0";
            http.Hook = url => limited;
            try { updater.Check("2.6.0", "s.exe"); throw new Exception("no rate limit"); }
            catch (RateLimitException) { }
        });

        test("update helper: success, rollback, portable data, loop guard", d =>
        {
            var app = Path.Combine(d, "app");
            Directory.CreateDirectory(Path.Combine(app, "data"));
            File.WriteAllText(Path.Combine(app, "MyLauncher.exe"), "2.6.0");
            File.WriteAllText(Path.Combine(app, "lib.dll"), "old");
            File.WriteAllText(Path.Combine(app, "data", "world.dat"), "world");
            var setup = Path.Combine(d, "setup.exe");
            File.WriteAllText(setup, "setup");
            var plan = new UpdatePlan { Installer = setup, Sha256 = Files.Sha256(setup), InstallDir = app, Exe = "MyLauncher.exe", Version = "2.7.0" };
            plan.Save(Path.Combine(d, "plan.json"));
            Check(UpdatePlan.Load(Path.Combine(d, "plan.json")).Sha256 == plan.Sha256, "plan round trip");
            Func<int, string, Func<UpdatePlan, int>> installer = (code, version) => p =>
            {
                File.WriteAllText(Path.Combine(app, "MyLauncher.exe"), version);
                File.WriteAllText(Path.Combine(app, "lib.dll"), "new");
                File.WriteAllText(Path.Combine(app, "data", "world.dat"), "played");
                return code;
            };
            Func<string, string> version0 = File.ReadAllText;
            foreach (var bad in new[] { installer(5, "half"), installer(0, "2.6.0"), p => { installer(0, "x")(p); throw new IOException("boom"); } })
            {
                var error = UpdateHelper.Apply(plan, bad, version0, Path.Combine(d, "backup" + Guid.NewGuid().ToString("N")));
                Check(error != null, "failure not reported");
                Check(File.ReadAllText(Path.Combine(app, "MyLauncher.exe")) == "2.6.0" && File.ReadAllText(Path.Combine(app, "lib.dll")) == "old", "not restored: " + error);
                Check(File.ReadAllText(Path.Combine(app, "data", "world.dat")) != "world", "game data must never be rolled back");
                File.WriteAllText(Path.Combine(app, "data", "world.dat"), "world");
            }
            Check(UpdateHelper.Apply(plan, installer(0, "2.7.0"), version0, Path.Combine(d, "ok")) == null, "success");
            Check(!File.Exists(Path.Combine(d, "ok", "data", "world.dat")), "data copied to backup");
            File.WriteAllText(setup, "other");
            Check(UpdateHelper.Apply(plan, installer(0, "2.7.0"), version0, Path.Combine(d, "b2")) == "SHA-256 mismatch", "installer re-checked");

            var state = Path.Combine(d, "state.json");
            UpdateHistory.Record(state, "2.7.0", false, "installer exit code 5");
            Check(UpdateHistory.Blocked(state, "2.7.0", "2.6.0") && !UpdateHistory.Blocked(state, "2.7.1", "2.6.0"), "loop guard");
            Check(UpdateHistory.TakeFailure(state, "2.6.0").Contains("exit code 5") && UpdateHistory.TakeFailure(state, "2.6.0") == null, "reported once");
            UpdateHistory.Record(state, "2.7.0", true, null);
            Check(UpdateHistory.TakeFailure(state, "2.7.0") == null && !UpdateHistory.Blocked(state, "2.7.0", "2.7.0"), "success is quiet");
        });

        test("update: no release, bad tag, unreachable server, 3.0 equals 3.0.0", d =>
        {
            const string repo = "https://api.github.com/repos/o/r", api = repo + "/releases/latest";
            var http = new FakeHttp();
            var updater = new Updater(http, "o/r") { Wait = ms => { } };
            http.Add(repo, "{}");
            Check(updater.Check("2.9.0", "s.exe").State == UpdateState.NoRelease, "no release yet");
            http.Add(api, "{\"tag_name\":\"MyLauncher-3.0\",\"assets\":[]}");
            Check(updater.Check("2.9.0", "s.exe").State == UpdateState.BadTag, "bad tag is not 'up to date'");
            http.Add(api, "{\"tag_name\":\"v3.0\",\"assets\":[]}");
            Check(updater.Check("3.0.0", "s.exe").State == UpdateState.UpToDate, "3.0 == 3.0.0");
            Check(Versioning.Compare("3.0", "3.0.0") == 0 && Versioning.Compare("3.0.0", "3.0") == 0 && Versioning.Compare("3.0.1", "3.0") > 0
                && Versioning.Compare("1.0", "1.0-beta") > 0 && Versioning.Compare("1.0.0", "1.0-beta") > 0 && Versioning.Compare("47.2.0", "47.10.0") < 0, "compare");
            http.Offline = true;
            try { updater.Check("2.9.0", "s.exe"); throw new Exception("offline looked like an answer"); }
            catch (NetworkException) { }
        });

        test("ui: offline update check is not reported as up to date", d =>
        {
            var ui = new FakeUi();
            var http = new FakeHttp { Offline = true };
            var main = PresentationTests.Create(d, ui, http);
            main.UpdateRepo = "o/r";
            main.CheckUpdates(false);
            Check(main.UpdateStatus.StartsWith("Не вдалося перевірити оновлення") && ui.Dialogs.Count == 0, main.UpdateStatus);
        });

        test("ui: update is downloaded, verified and handed to the helper", d =>
        {
            var ui = new FakeUi();
            var http = new FakeHttp();
            var setup = Encoding.UTF8.GetBytes("setup " + Guid.NewGuid());
            var name = "test-" + Guid.NewGuid().ToString("N") + ".exe";
            http.Add("https://api.github.com/repos/o/r/releases/latest", "{\"tag_name\":\"v99.0.0\",\"assets\":[{\"name\":\"" + name +
                "\",\"browser_download_url\":\"https://x/s\"},{\"name\":\"" + name + ".sha256\",\"browser_download_url\":\"https://x/h\"}]}");
            http.Pages["https://x/s"] = setup;
            http.Add("https://x/h", Files.Sha256(setup) + "  " + name);
            var main = PresentationTests.Create(d, ui, http);
            main.UpdateRepo = "o/r";
            main.UpdateAsset = name;
            UpdatePlan plan = null;
            main.StartHelper = p => plan = p;
            ui.Answer = 0;
            main.CheckUpdates(true);
            Check(plan != null && ui.Closed && plan.Version == "99.0.0" && Files.Sha256(plan.Installer) == plan.Sha256, "plan: " + string.Join("|", ui.Dialogs));
            File.Delete(plan.Installer);
            // та сама версія після невдачі сама не пропонується
            UpdateHistory.Record(main.App.UpdateStateFile, "99.0.0", false, "x");
            ui.Dialogs.Clear();
            plan = null;
            main.CheckUpdates(false);
            Check(plan == null && ui.Dialogs.Count == 0, "auto offer repeated");
        });

        test("ui: fps page installs, optimizes, removes and restores", d =>
        {
            var ui = new FakeUi();
            var http = Fabric();
            var main = PresentationTests.Create(d, ui, http);
            var game = main.App.GameDir;
            PresentationTests.InstalledVersion(game, "fabric-loader-0.16.0-1.21.1");
            main.Home.Version = "fabric-loader-0.16.0-1.21.1";
            main.Navigate("fps");
            var page = main.Fps;
            Check(main.Page == page && page.McText == "1.21.1" && page.LoaderText == "Fabric" && !page.UpdateCommand.CanExecute(null), "info");
            ui.Answer = -1;
            page.SelectModeCommand.Execute("extreme");
            page.OptimizeCommand.Execute(null);
            page.InstallCommand.Execute(null);
            Check(!File.Exists(Path.Combine(game, "options.txt")) && page.Mods.Count == 0, "changed without permission");
            ui.Answer = 0;
            page.OptimizeCommand.Execute(null);
            Check(File.ReadAllText(Path.Combine(game, "options.txt")).Contains("renderDistance:5"), "extreme");
            page.InstallCommand.Execute(null);
            Check(page.Mods.Count == 5 && main.App.Config.FpsBoostMods && page.Journal.Count > 5, "installed: " + page.Mods.Count);
            Check(page.UpdateCommand.CanExecute(null) && page.RemoveCommand.CanExecute(null) && !main.App.IsBusy, "commands");
            page.UpdateCommand.Execute(null);
            Check(page.Mods.Count == 5, "update");
            page.RestoreCommand.Execute(null);
            Check(!File.Exists(Path.Combine(game, "options.txt")) && !main.App.Config.FpsBoostMods, "restored");
            page.RemoveCommand.Execute(null);
            Check(page.Mods.Count == 0 && page.NoMods, "removed");
            http.Offline = true;
            page.InstallCommand.Execute(null);
            Check(!main.App.IsBusy && page.Journal.Last().Length > 0 && main.App.StatusLevel == "err", "offline handled");
        });
    }
}
