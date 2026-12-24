using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using MyLauncher.Core;
using MyLauncher.Presentation;
using MyLauncher.Settings;
using MyLauncher.Versions;

class FakeUi : IUi
{
    public readonly List<string> Dialogs = new List<string>();
    public readonly List<string> Opened = new List<string>();
    /// <summary>Відповідь на запитання з кількома кнопками.</summary>
    public int Answer;
    public string File, Folder;
    public bool Closed;
    public int Dialog(string title, string text, string[] buttons, IList<Field> fields) { Dialogs.Add(text); return buttons.Length == 1 ? 0 : Answer; }
    public string PickFile(string title, string filter) { return File; }
    public string PickFolder(string title) { return Folder; }
    public void Open(string target) { Opened.Add(target); }
    public void CopyText(string text) { }
    public void Post(Action action) { action(); }
    public void Close() { Closed = true; }
    public void ShowLog() { }
}

static class PresentationTests
{
    static MainViewModel Create(string dir, FakeUi ui, FakeHttp http)
    {
        var game = Path.Combine(dir, "game");
        Directory.CreateDirectory(game);
        var app = new LauncherApp(ui, http, new PlainProtector(), new Storage(Path.Combine(dir, "settings"), game));
        app.Spawn = work => work();
        var main = new MainViewModel(app);
        return main;
    }

    static void InstalledVersion(string game, string id)
    {
        Files.WriteText(VersionCatalog.JsonPath(game, id), "{\"id\":\"" + id + "\",\"type\":\"release\",\"mainClass\":\"Main\",\"libraries\":[]," +
            "\"minecraftArguments\":\"--username ${auth_player_name}\"}");
        File.WriteAllText(Path.Combine(game, "versions", id, id + ".jar"), "x");
    }

    static void Check(bool value, string what) { if (!value) throw new Exception(what); }

    public static void Run(Action<string, Action<string>> test)
    {
        test("ui: play offline with installed version and no network", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, new FakeHttp { Offline = true });
            var game = main.App.GameDir;
            InstalledVersion(game, "1.12.2");
            var java = main.App.Config.JavaPath;
            main.Start();
            Check(main.Home.Version == "1.12.2", "installed version selected: " + main.Home.Version);
            main.Home.Username = "Steve_1";
            ProcessStartInfo started = null;
            Action<int> exit = null;
            main.App.Config.AutoOptDone = true;
            main.Home.CloseOnLaunch = false;
            main.Home.Starter = (info, high, line, exited) => { started = info; exit = exited; line("Connecting to a.net, 25565"); };
            main.Home.Play(null);
            Check(started != null, "not started: " + string.Join("|", ui.Dialogs));
            Check(started.Arguments.Contains("--username Steve_1") && started.Arguments.Contains("-Xmx"), started.Arguments);
            Check(main.App.GameRunning && !main.Home.PlayCommand.CanExecute(null), "running state");
            exit(1);
            Check(!main.App.GameRunning && ui.Dialogs.Last().Contains("1"), "exit code dialog");
            Check(File.Exists(main.App.LogPath), "log file");
        });
        test("ui: invalid nickname and missing java are reported", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, new FakeHttp { Offline = true });
            InstalledVersion(main.App.GameDir, "1.12.2");
            main.Start();
            main.Home.Username = "ab";
            main.Home.Play(null);
            Check(ui.Dialogs.Count == 1 && main.App.StatusLevel == "warn", "nick warning");
            main.Home.Username = "Steve_1";
            main.Home.JavaPath = Path.Combine(d, "nope", "java");
            main.Home.Play(null);
            Check(ui.Dialogs.Count == 2 && !main.App.GameRunning && !main.App.IsBusy, "java error: " + ui.Dialogs.Last());
        });
        test("ui: accounts, servers, themes, language, edition", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, new FakeHttp { Offline = true });
            main.Start();
            main.Accounts.NewNick = "Alex_2";
            main.Accounts.AddCommand.Execute(null);
            Check(main.Home.Username == "Alex_2" && main.Accounts.Items.Count == 2 && main.Accounts.Items[1].Active, "account added");
            main.Home.Username = "Other";
            Check(main.App.Accounts.Active == "", "typing a nick leaves the account");
            main.Accounts.Refresh();
            main.Accounts.Selected = main.Accounts.Items[1];
            main.Accounts.DeleteCommand.Execute(null);
            Check(main.Accounts.Items.Count == 1, "account removed");

            main.Servers.Name = "Мій";
            main.Servers.Address = "a.net:25570";
            main.Servers.AddCommand.Execute(null);
            Check(main.Servers.Items.Count == 1 && main.Servers.Message.Length > 0, "server added");
            main.Servers.Selected = main.Servers.Items[0];
            main.Servers.DeleteCommand.Execute(null);
            Check(main.Servers.Items.Count == 0 && GameServerCount(main.App.GameDir) == 0, "server deleted");

            main.Theme = "autumn";
            main.SetLanguage("en");
            main.SetEdition("bedrock");
            Check(main.Navigation.Count == 7 && main.PageKey == "bhome", "bedrock nav");
            var again = Create(d, ui, new FakeHttp { Offline = true });
            Check(again.Theme == "autumn" && again.App.Config.Language == "en" && again.IsBedrock, "persisted");
            I18n.SetLanguage("uk");
        });
        test("ui: move game folder", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, new FakeHttp { Offline = true });
            var old = main.App.GameDir;
            InstalledVersion(old, "1.8.9");
            main.Start();
            main.Home.JavaPath = Path.Combine(old, "runtime", "java");
            ui.Folder = Path.Combine(d, "moved");
            ui.Answer = 0; // перенести, залишити старі
            main.Navigate("storage");
            main.Storage.ChangeCommand.Execute(null);
            Check(main.App.GameDir != old && File.Exists(VersionCatalog.JsonPath(main.App.GameDir, "1.8.9")), "moved: " + string.Join("|", ui.Dialogs));
            Check(main.App.Config.JavaPath.StartsWith(main.App.GameDir), "rebased: " + main.App.Config.JavaPath);
            Check(main.PageKey == "storage" && main.Storage.Folders.Count == Storage.KeyFolders.Length + 1, "page rebuilt");
        });
        test("ui: skin wardrobe keeps old skins", d =>
        {
            var ui = new FakeUi();
            var main = Create(d, ui, new FakeHttp { Offline = true });
            main.Start();
            var first = Path.Combine(d, "skin.png");
            File.WriteAllBytes(first, FakeSkin(1));
            main.Navigate("skins");
            ui.File = first;
            main.Skins.ChooseCommand.Execute(null);
            Check(main.Skins.Items.Count == 1 && main.Skins.Selected != null && main.App.Config.SkinPath == "", "added, not yet worn");
            main.Skins.EditName = "Лицар";
            main.Skins.Model = "slim";
            main.Skins.ApplyCommand.Execute(null);
            var knight = main.App.Config.SkinPath;
            Check(main.Skins.ActiveName == "Лицар" && main.App.Config.SkinModel == "slim" && main.Skins.Items[0].Active, "worn");
            File.WriteAllBytes(first, FakeSkin(2)); // той самий шлях, інший скін
            main.Skins.ChooseCommand.Execute(null);
            main.Skins.ApplyCommand.Execute(null);
            Check(main.Skins.Items.Count == 2 && main.App.Config.SkinPath != knight, "old skin kept");
            main.Skins.Selected = main.Skins.Items.First(r => r.Name == "Лицар");
            Check(main.Skins.Model == "slim" && main.Skins.PreviewPath == knight, "preview old");
            main.Skins.ApplyCommand.Execute(null);
            Check(main.App.Config.SkinPath == knight, "old skin worn again");
            main.Skins.DeleteCommand.Execute(null);
            Check(main.Skins.Items.Count == 1 && main.App.Config.SkinPath == "" && !File.Exists(knight), "deleted");
        });
        test("ui: fps boost with verified mods, then undo", d =>
        {
            var ui = new FakeUi();
            var http = new FakeHttp();
            var jar = Encoding.UTF8.GetBytes("jar-content");
            string hash;
            using (var sha = System.Security.Cryptography.SHA512.Create())
                hash = BitConverter.ToString(sha.ComputeHash(jar)).Replace("-", "").ToLowerInvariant();
            Func<string, string> url = p => "https://api.modrinth.com/v2/project/" + p +
                "/version?loaders=%5B%22fabric%22%5D&game_versions=%5B%221.21.1%22%5D";
            Func<string, string, string> reply = (id, link) => "[{\"project_id\":\"" + id + "\",\"version_type\":\"release\",\"dependencies\":[]," +
                "\"files\":[{\"primary\":true,\"filename\":\"" + id + ".jar\",\"url\":\"" + link + "\",\"hashes\":{\"sha512\":\"" + hash + "\"}}]}]";
            http.Add(url("sodium"), reply("sodium", "https://cdn.modrinth.com/sodium.jar"));
            http.Add(url("lithium"), reply("lithium", "https://evil.example/lithium.jar"));
            http.Pages["https://cdn.modrinth.com/sodium.jar"] = jar;
            var main = Create(d, ui, http);
            var id2 = "fabric-loader-0.16.0-1.21.1";
            InstalledVersion(main.App.GameDir, id2);
            main.Home.Version = id2;
            main.App.Config.RamGb = 1;
            main.Navigate("settings");
            ui.Answer = 0;
            main.Settings.BoostCommand.Execute(null);
            var options = File.ReadAllText(Path.Combine(main.App.GameDir, "options.txt"));
            Check(options.Contains("enableVsync:false") && options.Contains("maxFps:260"), options);
            var args = MyLauncher.Launch.BoostMods.Arguments(main.App.GameDir, id2);
            Check(args.Count == 1 && args[0].Contains("sodium.jar") && !args[0].Contains("lithium"), "mods: " + string.Join("|", ui.Dialogs));
            Check(!http.Calls.Contains("https://evil.example/lithium.jar"), "foreign host");
            Check(MyLauncher.Launch.BoostMods.Arguments(main.App.GameDir, "1.21.1").Count == 0, "vanilla untouched");
            main.Settings.UndoCommand.Execute(null);
            Check(!main.App.Config.FpsBoostMods && main.App.Config.RamGb == 1, "undo");
        });
    }

    static byte[] FakeSkin(byte mark)
    {
        return new byte[] { 0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10, 0, 0, 0, 13, 73, 72, 68, 82, 0, 0, 0, 64, 0, 0, 0, 64, mark };
    }

    static int GameServerCount(string dir) { return MyLauncher.Launch.GameServerList.Addresses(dir).Count; }
}
