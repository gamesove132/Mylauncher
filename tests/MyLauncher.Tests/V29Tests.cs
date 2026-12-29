using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Java;
using MyLauncher.Launch;
using MyLauncher.Presentation;
using MyLauncher.Settings;
using MyLauncher.Versions;

/// <summary>Тести 2.9: режими анімацій, оцінка ПК, режим розробника, закриття імпорту, Стів, швидший запуск.</summary>
static class V29Tests
{
    static void Check(bool value, string what) { if (!value) throw new Exception(what); }

    static HardwareInfo Pc(int cores, int mhz, double ram, int gpu)
    {
        return new HardwareInfo { Cores = cores, CpuMhz = mhz, RamGb = ram, FreeRamGb = ram / 2, GpuTier = gpu };
    }

    static MainViewModel Create(string dir, FakeUi ui, HardwareInfo hardware)
    {
        var main = PresentationTests.Create(dir, ui, new FakeHttp { Offline = true });
        main.Probe = () => hardware;
        main.AutoImportSearch = false;
        return main;
    }

    public static void Run(Action<string, Action<string>> test)
    {
        test("2.9 performance: weak, strong and unknown computers", d =>
        {
            Func<HardwareInfo, string> level = h => Performance.Rate(h).Level;
            Check(level(Pc(8, 3600, 16, 2)) == "full", "strong");
            Check(level(Pc(4, 2400, 7.8, 2)) == "full", "middle");
            Check(level(Pc(2, 3600, 16, 2)) == "light", "two cores");
            Check(level(Pc(16, 3600, 3.8, 2)) == "light", "little RAM");
            Check(level(Pc(4, 1600, 64, 0)) == "light", "no GPU, much RAM is not enough");
            Check(level(Pc(8, 3600, 16, 1)) == "light", "partial acceleration");
            Check(level(Pc(4, 1600, 7.8, -1)) == "light", "modest, unknown GPU");
            Check(Performance.Rate(Pc(0, 0, 0, -1)).Reason == "unknown" && level(null) == "light", "safe mode");
        });

        test("2.9 motion: auto once, manual choice persists, old switch migrates", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, Pc(8, 3600, 16, 2));
            main.Start();
            Check(main.Motion == "auto" && main.Animations && main.App.Config.PerfLevel == "full", "auto full");
            main.Motion = "off";
            Check(!main.Animations && !main.ShowParticles, "off");
            var again = Create(d, ui, Pc(8, 3600, 16, 2));
            again.Start();
            Check(again.Motion == "off" && !again.Animations, "manual choice kept");
            again.Motion = "on";
            again.Probe = () => Pc(2, 1000, 4, 0);
            again.DetectPerformance(false);
            Check(again.App.Config.PerfLevel == "light" && again.Motion == "on" && again.Animations, "new hardware does not override a manual choice");

            var old = Path.Combine(d, "old.json");
            File.WriteAllText(old, "{\"animations\":false,\"ui_v2\":true}");
            Check(Config.Load(old).Motion == "off", "migrated off");
            File.WriteAllText(old, "{\"animations\":true,\"ui_v2\":true,\"theme\":\"aero\"}");
            var cfg = Config.Load(old);
            Check(cfg.Motion == "auto" && cfg.Theme == "aero", "migrated on, extra theme kept");
        });

        test("2.9 developer mode: autumn, winter, classic", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, Pc(4, 2400, 8, 2));
            main.Start();
            Check(main.MainThemes.Select(t => t.Key).SequenceEqual(new[] { "autumn", "winter", "classic" }), "three main themes");
            foreach (var theme in new[] { "winter", "autumn", "classic", "winter" }) main.SelectTheme(theme);
            Check(!main.App.Config.DeveloperMode && main.Navigation.All(n => n.Key != "developer"), "wrong order");
            main.Navigate("developer");
            Check(main.PageKey == "settings", "hidden page is closed");
            foreach (var theme in new[] { "autumn", "winter", "classic" }) main.ThemeCommand.Execute(theme);
            Check(main.App.Config.DeveloperMode && main.Navigation.Last().Key == "developer" && ui.Dialogs.Count == 1, "activated with a message");
            main.Navigate("developer");
            Check(main.Developer.TechText.Contains("MyLauncher: ") && main.Developer.MemoryText.Length > 0, "technical info");
            main.Developer.Scale = "110";
            main.Developer.Particles = false;
            Check(main.UiScale == 110 && !main.ShowParticles, "extra options");
            var again = Create(d, ui, Pc(4, 2400, 8, 2));
            again.Start();
            Check(again.Navigation.Any(n => n.Key == "developer"), "persisted");
            again.Developer.DisableCommand.Execute(null);
            Check(!again.App.Config.DeveloperMode && again.UiScale == 100 && again.App.Config.DevParticles, "disabled and reset");
        });

        test("2.9 developer: error lines from a log", d =>
        {
            var log = Path.Combine(d, "latest.log");
            File.WriteAllLines(log, new[] { "all fine", "[main/ERROR]: boom", "java.lang.NullPointerException", "bye" });
            Check(DeveloperPage.ErrorLines(log).Count == 2, "two lines");
            Check(DeveloperPage.ErrorLines(Path.Combine(d, "none.log")).Count == 0, "missing file");
        });

        test("2.9 import window closes and home suggestion can be hidden", d =>
        {
            var main = Create(d, new FakeUi(), Pc(4, 2400, 8, 2));
            main.Start();
            main.Navigate("accounts");
            main.Navigate("import");
            main.Import.CloseCommand.Execute(null);
            Check(main.PageKey == "accounts", "back to the previous page: " + main.PageKey);
            Check(main.Home.ShowImportBanner, "shown by default");
            main.Home.HideImportCommand.Execute(null);
            Check(!main.Home.ShowImportBanner && !main.Settings.ShowImportBanner, "hidden");
            main.Settings.ShowImportBanner = true;
            Check(main.Home.ShowImportBanner, "restored");
        });

        test("2.9 skins: Steve comes from the installed game", d =>
        {
            var main = Create(d, new FakeUi(), Pc(4, 2400, 8, 2));
            main.Start();
            main.Navigate("skins");
            Check(main.Skins.SteveMissing && main.Skins.PreviewPath == "", "no game yet");
            PresentationTests.InstalledVersion(main.App.GameDir, "1.21.1");
            var jar = GameInstaller.JarPath(main.App.GameDir, "1.21.1");
            File.Delete(jar);
            var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 64, 0, 0, 0, 64 };
            using (var zip = ZipFile.Open(jar, ZipArchiveMode.Create))
            using (var s = zip.CreateEntry("assets/minecraft/textures/entity/player/wide/steve.png").Open())
                s.Write(png, 0, png.Length);
            main.Navigate("skins");
            Check(!main.Skins.SteveMissing && File.ReadAllBytes(main.Skins.PreviewPath).SequenceEqual(png), "steve shown");
            Check(main.Skins.PreviewModel == "classic" && main.Skins.Items.Count == 0, "not added to the wardrobe");
        });

        test("2.9 launch: complete Java runtime needs no network", d =>
        {
            var http = new FakeHttp { Offline = true };
            var runtimes = new JavaRuntimes(http);
            var root = Path.Combine(d, "runtime", "jre", JavaRuntimes.PlatformKey, "jre");
            var exe = Path.Combine(root, "bin", Platform.IsWindows ? "javaw.exe" : "java");
            Files.WriteText(exe, "x");
            var marker = Path.Combine(root, ".mylauncher-complete");
            Files.WriteText(marker, "jre");
            Check(runtimes.Install(d, "jre", false, new NullProgress(), CancellationToken.None) == 0 && http.Calls.Count == 0, "no requests");
            File.SetLastWriteTimeUtc(marker, DateTime.UtcNow.AddDays(-30));
            Check(runtimes.Install(d, "jre", false, new NullProgress(), CancellationToken.None) == 0 && http.Calls.Count == 1, "stale and offline still launches");
            File.Delete(marker);
            try { runtimes.Install(d, "jre", false, new NullProgress(), CancellationToken.None); throw new Exception("incomplete runtime accepted"); }
            catch (NetworkException) { }
        });
    }
}
