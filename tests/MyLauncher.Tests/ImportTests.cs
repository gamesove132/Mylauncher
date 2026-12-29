using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Import;
using MyLauncher.Presentation;

/// <summary>Тести 2.8: імпорт із TLauncher. Після кожного сценарію джерело має лишитися байт у байт.</summary>
static class ImportTests
{
    static void Check(bool value, string what) { if (!value) throw new Exception(what); }

    static string P(string root, string relative) { return Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)); }

    static void Put(string root, string relative, string text) { Files.WriteText(P(root, relative), text); }

    static byte[] Level(DateTime played)
    {
        var ms = (long)(played.ToUniversalTime() - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        var data = new List<byte> { 10, 0, 0, 4, 0, 10 };
        data.AddRange(Encoding.ASCII.GetBytes("LastPlayed"));
        for (int i = 7; i >= 0; i--) data.Add((byte)(ms >> (8 * i)));
        data.Add(0);
        var memory = new MemoryStream();
        using (var zip = new GZipStream(memory, CompressionMode.Compress, true)) zip.Write(data.ToArray(), 0, data.Count);
        return memory.ToArray();
    }

    static void World(string root, string name, DateTime played, string region = "region-data")
    {
        Files.WriteAtomic(P(root, "saves/" + name + "/level.dat"), Level(played));
        Put(root, "saves/" + name + "/region/r.0.0.mca", region);
        Put(root, "saves/" + name + "/session.lock", "lock");
    }

    static byte[] Mod(string id, string extra)
    {
        var memory = new MemoryStream();
        using (var zip = new ZipArchive(memory, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("fabric.mod.json").Open())) writer.Write("{\"id\":\"" + id + "\",\"x\":\"" + extra + "\"}");
        return memory.ToArray();
    }

    /// <summary>Повний знімок дерева: назви, розміри, час зміни, SHA-256.</summary>
    static string Snapshot(string root)
    {
        var lines = Directory.GetDirectories(root, "*", SearchOption.AllDirectories).Select(d => "D " + d.Substring(root.Length)).ToList();
        lines.AddRange(Directory.GetFiles(root, "*", SearchOption.AllDirectories).Select(f =>
            "F " + f.Substring(root.Length) + " " + new FileInfo(f).Length + " " + File.GetLastWriteTimeUtc(f).Ticks + " " + Files.Sha256(f)));
        return string.Join("\n", lines.OrderBy(x => x, StringComparer.Ordinal));
    }

    static string Source(string dir)
    {
        var game = Path.Combine(dir, "tl", ".minecraft");
        World(game, "Survival", new DateTime(2026, 3, 5, 12, 0, 0));
        World(game, "Світ 2", new DateTime(2026, 1, 2, 12, 0, 0));
        Put(game, "screenshots/a.png", "png-a");
        Files.WriteAtomic(P(game, "mods/sodium.jar"), Mod("sodium", "1"));
        Put(game, "resourcepacks/pack.zip", "zip");
        Put(game, "resourcepacks/Folder Pack/pack.mcmeta", "{}");
        Put(game, "shaderpacks/shader.zip", "shader");
        Put(game, "config/sodium-options.json", "{}");
        Put(game, "options.txt", "renderDistance:8\n");
        Put(game, "servers.dat", "servers");
        // цього копіювати не можна
        Put(game, "TlauncherProfiles.json", "{\"accessToken\":\"secret\"}");
        Put(game, "launcher_profiles.json", "{}");
        Put(game, "config/discord.json", "{\"accessToken\":\"secret\"}");
        Put(game, "config/account.json", "{}");
        Put(game, "resourcepacks/evil.exe", "MZ-evil");
        Put(game, "shaderpacks/tool.jar", "jar");
        Put(game, "screenshots/renamed.png", "MZ\u0001\u0002 program");
        return game;
    }

    static ImportPreview Preview(string source, string target, params string[] categories)
    {
        return Importer.Preview(source, target, categories.Length == 0 ? Importer.Categories : categories, null, CancellationToken.None);
    }

    static ImportReport Copy(ImportPreview preview) { return Importer.Run(preview, null, CancellationToken.None); }

    static List<string> TargetFiles(string target)
    {
        return Directory.GetFiles(target, "*", SearchOption.AllDirectories).Select(f => f.Substring(target.Length + 1).Replace('\\', '/'))
            .Where(f => !f.StartsWith("logs/")).OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    static TLauncherFinder Finder(string dir)
    {
        return new TLauncherFinder { AppData = Path.Combine(dir, "appdata"), UserProfile = Path.Combine(dir, "user") };
    }

    static List<GameProfile> Find(TLauncherFinder finder) { return finder.Find(CancellationToken.None); }

    static bool Shell(string file, string arguments)
    {
        if (Platform.IsWindows) return false;
        using (var p = Process.Start(new ProcessStartInfo(file, arguments) { UseShellExecute = false })) { p.WaitForExit(); return p.ExitCode == 0; }
    }

    public static void Run(Action<string, Action<string>> test)
    {
        test("import: standard TLauncher folder, version and date", d =>
        {
            var game = Path.Combine(d, "appdata", ".minecraft");
            World(game, "A", new DateTime(2026, 5, 6, 7, 8, 0));
            Put(game, "TlauncherProfiles.json", "{}");
            Put(game, "logs/latest.log", "[main/INFO]: Loading Minecraft 1.21.1 with Fabric Loader 0.16.0\n");
            File.SetLastWriteTime(P(game, "logs/latest.log"), new DateTime(2026, 4, 1));
            var p = Find(Finder(d)).Single();
            Check(p.Folder == game && p.FromTLauncher, "standard folder");
            Check(p.Version == "1.21.1" && p.Loader == "fabric", p.Version + " " + p.Loader);
            Check(p.LastPlayed == new DateTime(2026, 5, 6, 7, 8, 0), "LastPlayed from level.dat: " + p.LastPlayed);
        });

        test("import: custom folder from settings, drives, many profiles sorted", d =>
        {
            // нестандартна папка з tlauncher-2.0.properties (з екрануванням)
            var custom = Path.Combine(d, "Мої ігри", "mc");
            World(custom, "B", new DateTime(2025, 1, 1));
            Put(Path.Combine(d, "appdata"), ".tlauncher/tlauncher-2.0.properties",
                "#x\nminecraft.gamedir=" + custom.Replace("\\", "\\\\").Replace(":", "\\:").Replace("і", "\\u0456") + "\n");
            // на іншому "диску", плюс окрема папка версії та системна папка
            var drive = Path.Combine(d, "drive");
            var portable = Path.Combine(drive, "Games", ".minecraft");
            World(portable, "C", new DateTime(2024, 1, 1));
            var version = Path.Combine(portable, "versions", "Forge 1.20.1");
            Put(version, "Forge 1.20.1.json", "{\"libraries\":[{\"name\":\"net.minecraftforge:fmlloader:1.20.1-47\"}]}");
            World(version, "D", new DateTime(2026, 6, 1));
            var empty = Path.Combine(portable, "versions", "1.8.9");
            Put(empty, "1.8.9.json", "{}");
            World(Path.Combine(drive, "Windows", ".minecraft"), "no", new DateTime(2026, 7, 1));
            var options = Path.Combine(drive, "tlauncher-old");
            Put(options, "options.txt", "x:1\n");

            var finder = Finder(d);
            finder.Drives.Add(drive);
            var found = Find(finder);
            Check(found.Count == 4, "profiles: " + string.Join(", ", found.Select(x => x.Folder)));
            Check(found[0].Name == "Forge 1.20.1" && found[0].Version == "1.20.1" && found[0].Loader == "forge" && found[0].Root == portable, "newest first");
            Check(found[1].Folder == custom && found[1].FromTLauncher && found[2].Folder == portable, "order by activity");
            Check(found[3].LastPlayed == null && found[3].Version == "", "unknown date and version");

            finder.Exclude = portable;
            Check(Find(finder).All(x => !x.Folder.StartsWith(portable)), "own folder excluded");
        });

        test("import: empty and manual folders", d =>
        {
            var finder = Finder(d);
            Check(Find(finder).Count == 0, "nothing");
            var empty = Path.Combine(d, "empty");
            Directory.CreateDirectory(empty);
            Check(finder.FindIn(empty, CancellationToken.None).Count == 0, "empty folder");
            World(Path.Combine(d, "usb", "a", "b", ".minecraft"), "W", new DateTime(2026, 1, 1));
            Check(finder.FindIn(Path.Combine(d, "usb"), CancellationToken.None).Single().Folder.EndsWith(".minecraft"), "manual parent");
            var source = new CancellationTokenSource();
            source.Cancel();
            try { finder.FindIn(Path.Combine(d, "usb"), source.Token); Check(false, "not cancelled"); }
            catch (OperationCanceledException) { }
        });

        test("import: copies categories, excludes secrets and programs, originals untouched", d =>
        {
            var source = Source(d);
            var target = Path.Combine(d, "game");
            var before = Snapshot(source);
            var preview = Preview(source, target);
            var report = Copy(preview);
            Check(report.Failed.Count == 0 && !report.Cancelled, string.Join(";", report.Failed.Select(f => f.Path + f.Reason)));
            var expected = new[]
            {
                "config/sodium-options.json", "mods/sodium.jar", "options.txt", "resourcepacks/Folder Pack/pack.mcmeta", "resourcepacks/pack.zip",
                "saves/Survival/level.dat", "saves/Survival/region/r.0.0.mca", "saves/Світ 2/level.dat", "saves/Світ 2/region/r.0.0.mca",
                "screenshots/a.png", "servers.dat", "shaderpacks/shader.zip",
            };
            Check(TargetFiles(target).SequenceEqual(expected.OrderBy(x => x, StringComparer.Ordinal)), "copied: " + string.Join(", ", TargetFiles(target)));
            Check(expected.All(f => Files.Sha256(P(source, f)) == Files.Sha256(P(target, f))), "content");
            var reasons = report.Excluded.Select(n => n.Path + ":" + n.Reason).ToList();
            foreach (var want in new[] { "config/discord.json:credentials", "config/account.json:credentials", "resourcepacks/evil.exe:executable",
                "shaderpacks/tool.jar:executable", "screenshots/renamed.png:executable" })
                Check(reasons.Contains(want), "not excluded: " + want + " / " + string.Join(", ", reasons));
            Check(File.Exists(report.LogFile) && File.ReadAllText(report.LogFile).Contains("saves/Survival"), "log");
            Check(Snapshot(source) == before, "source changed");
        });

        test("import: only selected categories", d =>
        {
            var source = Source(d);
            var target = Path.Combine(d, "game");
            Copy(Preview(source, target, "shaderpacks"));
            Check(TargetFiles(target).SequenceEqual(new[] { "shaderpacks/shader.zip" }), "only shaders");
        });

        test("import: duplicates, conflicts and repeated import", d =>
        {
            var source = Source(d);
            var target = Path.Combine(d, "game");
            World(target, "Survival", new DateTime(2026, 3, 5, 12, 0, 0), "MY OWN");
            Put(target, "screenshots/a.png", "mine");
            Put(target, "screenshots/other.png", "x");
            Put(target, "options.txt", "renderDistance:32\n");
            Put(target, "config/sodium-options.json", "{\"mine\":1}");
            Files.WriteAtomic(P(target, "mods/sodium-newer.jar"), Mod("sodium", "2"));
            var mine = new[] { "saves/Survival/region/r.0.0.mca", "screenshots/a.png", "options.txt", "config/sodium-options.json", "mods/sodium-newer.jar" }
                .ToDictionary(f => f, f => Files.Sha256(P(target, f)));
            var before = Snapshot(source);

            var preview = Preview(source, target);
            Func<string, ImportItem> item = name => preview.Items.Single(i => i.Relative == name);
            Check(item("saves/Survival").State == ImportState.Conflict && item("saves/Survival").Action == ImportAction.Rename, "world");
            Check(item("mods/sodium.jar").Reason == "same_mod" && !item("mods/sodium.jar").CanRename, "same mod");
            Check(item("options.txt").Action == ImportAction.Skip && item("options.txt").CanReplace, "options");
            var report = Copy(preview);
            Check(report.SkippedConflicts == 3 && report.Renamed == 2, "skipped " + report.SkippedConflicts + " renamed " + report.Renamed);
            Check(mine.All(f => Files.Sha256(P(target, f.Key)) == f.Value), "own files changed");
            Check(File.ReadAllText(P(target, "saves/Survival (TLauncher)/region/r.0.0.mca")) == "region-data", "renamed world");
            Check(File.ReadAllText(P(target, "screenshots/a (TLauncher).png")) == "png-a", "renamed screenshot");
            Check(!File.Exists(P(target, "mods/sodium.jar")), "two sodiums");

            var after = TargetFiles(target);
            var again = Preview(source, target);
            Check(again.Items.Where(i => i.Category == "saves" || i.Category == "screenshots").All(i => i.State == ImportState.Duplicate), "repeat");
            var second = Copy(again);
            Check(second.Copied == 0 && TargetFiles(target).SequenceEqual(after), "repeat import added files");

            // явна заміна options.txt лишає старий файл
            var replace = Preview(source, target, "options");
            replace.Items.Single().Action = ImportAction.Replace;
            Copy(replace);
            Check(File.ReadAllText(P(target, "options.txt")) == "renderDistance:8\n", "replaced");
            Check(Files.Sha256(P(target, "options.txt.before-import")) == mine["options.txt"], "old options kept");
            Check(Snapshot(source) == before, "source changed");
        });

        test("import: large world with progress, then cancel and retry", d =>
        {
            var source = Path.Combine(d, "tl");
            World(source, "Big", new DateTime(2026, 1, 1));
            var random = new Random(1);
            var block = new byte[4 * 1024 * 1024];
            for (int i = 0; i < 16; i++) { random.NextBytes(block); Files.WriteAtomic(P(source, "saves/Big/region/r." + i + ".mca"), block); }
            for (int i = 0; i < 500; i++) Put(source, "saves/Big/playerdata/" + i + ".dat", "p" + i);
            World(source, "Small", new DateTime(2025, 1, 1));
            var before = Snapshot(source);
            var total = 64L * 1024 * 1024;

            var target = Path.Combine(d, "game");
            var seen = new List<ImportProgress>();
            var full = Importer.Run(Preview(source, target, "saves"), seen.Add, CancellationToken.None);
            var last = seen.Last();
            Check(full.Bytes > total && last.DoneFiles == last.TotalFiles && last.DoneBytes == last.TotalBytes && full.Failed.Count == 0, "large copy");

            var other = Path.Combine(d, "game2");
            var cancel = new CancellationTokenSource();
            // без паузи між повідомленнями: на швидкому диску копія встигала закінчитися раніше, ніж спрацює скасування
            var interval = Importer.ProgressIntervalMs;
            Importer.ProgressIntervalMs = 0;
            ImportReport stopped;
            try { stopped = Importer.Run(Preview(source, other, "saves"), p => { if (p.DoneBytes > total / 4) cancel.Cancel(); }, cancel.Token); }
            finally { Importer.ProgressIntervalMs = interval; }
            Check(stopped.Cancelled && stopped.Incomplete.Count == 1 && stopped.Copied > 0, "cancel: " + stopped.Copied);
            Check(!Directory.Exists(P(other, "saves/Big")), "half a world must not look complete");
            Check(Directory.GetFiles(P(other, "saves/" + stopped.Incomplete[0]), "*", SearchOption.AllDirectories).Length == stopped.Copied, "copied files kept");
            Check(!TargetFiles(other).Any(f => f.EndsWith(".mlimport")), "temporary files left");

            var retry = Copy(Preview(source, other, "saves"));
            Check(!retry.Cancelled && retry.Failed.Count == 0 && File.Exists(P(other, "saves/Big/region/r.15.mca")), "retry");
            Check(Snapshot(source) == before, "source changed");
        });

        test("import: unreadable file is reported and world marked incomplete", d =>
        {
            var source = Path.Combine(d, "tl");
            World(source, "W", new DateTime(2026, 1, 1));
            Put(source, "screenshots/ok.png", "ok");
            var before = Snapshot(source);
            var target = Path.Combine(d, "game");
            var preview = Preview(source, target, "saves", "screenshots");
            ImportReport report;
            // виняткове блокування: те саме, що файл, який тримає інша програма
            using (new FileStream(P(source, "saves/W/region/r.0.0.mca"), FileMode.Open, FileAccess.Read, FileShare.None))
                report = Copy(preview);
            Check(report.Failed.Single().Path == "saves/W/region/r.0.0.mca", "failed list");
            Check(report.Incomplete.Count == 1 && !Directory.Exists(P(target, "saves/W")), "incomplete mark");
            Check(File.Exists(P(target, "screenshots/ok.png")), "others still copied");
            Check(Snapshot(source) == before, "source changed");
        });

        test("import: links are not followed, same folders refused", d =>
        {
            var source = Path.Combine(d, "tl");
            World(source, "W", new DateTime(2026, 1, 1));
            var outside = Path.Combine(d, "outside");
            Put(outside, "private.txt", "private");
            var target = Path.Combine(d, "game");
            foreach (var bad in new[] { source, Path.Combine(source, "inner"), d })
                try { Preview(source, bad); Check(false, "accepted " + bad); }
                catch (ImportException e) { Check(e.Code == "same", e.Code); }
            if (!Shell("ln", "-s \"" + outside + "\" \"" + P(source, "saves/W/link") + "\"")) return;
            var report = Copy(Preview(source, target, "saves"));
            Check(report.Excluded.Any(n => n.Reason == "link") && !TargetFiles(target).Any(f => f.EndsWith("private.txt")), "followed a link");
            // папка призначення, яка є посиланням, не приймає файли
            var trap = Path.Combine(d, "game2");
            Directory.CreateDirectory(trap);
            Check(Shell("ln", "-s \"" + outside + "\" \"" + Path.Combine(trap, "screenshots") + "\""), "ln");
            Put(source, "screenshots/s.png", "s");
            var blocked = Copy(Preview(source, trap, "screenshots"));
            Check(blocked.Failed.Single().Reason == "link" && !File.Exists(Path.Combine(outside, "s.png")), "wrote through a link");
        });

        test("import: window self-test never starts a scan", d =>
        {
            var main = PresentationTests.Create(d, new FakeUi(), new FakeHttp { Offline = true });
            main.AutoImportSearch = false;
            main.Import.CreateFinder = () => { throw new Exception("scan started"); };
            main.Navigate("import");
            for (int step = 1; step <= 6; step++) main.Import.ShowSample(step);
            Check(main.Import.IsCompletedStep && main.App.CanChange, "sample steps");
        });

        test("import: page walks six steps offline and never selects by itself", d =>
        {
            var source = Source(d);
            var before = Snapshot(source);
            var ui = new FakeUi { Folder = source };
            var main = PresentationTests.Create(d, ui, new FakeHttp { Offline = true });
            var page = main.Import;
            page.CreateFinder = () => Finder(d);
            main.Navigate("import");
            Check(page.IsSearchStep && page.SearchNote.Length > 0, "nothing found automatically");
            page.BrowseCommand.Execute(null);
            Check(page.IsDetectedStep && page.Profiles.Count == 1, "detected");
            Check(!page.Profiles[0].Selected && !page.ContinueCommand.CanExecute(null), "auto selected");
            page.SelectCommand.Execute(page.Profiles[0]);
            page.ContinueCommand.Execute(null);
            Check(page.IsSelectStep && !page.Categories.Single(c => c.Key == "mods").Checked, "select");
            page.AllCommand.Execute(null);
            page.PreviewCommand.Execute(null);
            Check(page.IsPreviewStep && page.Summary.Count == 8 && page.ImportCommand.CanExecute(null), "preview");
            Check(!Directory.Exists(Path.Combine(main.App.GameDir, "saves")), "preview must not copy");
            page.ImportCommand.Execute(null);
            Check(page.IsCompletedStep && File.Exists(P(main.App.GameDir, "saves/Survival/level.dat")), "completed: " + page.Step);
            Check(page.ResultText.Length > 0 && page.HasProblems && !page.ImportCommand.CanExecute(null), "report");
            page.OpenLogCommand.Execute(null);
            Check(ui.Opened.Single().EndsWith(".log"), "open log");
            Check(Snapshot(source) == before, "source changed");
        });
    }
}
