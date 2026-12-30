using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Launch;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class FileRow
    {
        public string Name { get; set; }
        public string Note { get; set; }
    }

    /// <summary>Вміст однієї з папок гри (моди або ресурспаки).</summary>
    public class FolderPage : Observable
    {
        protected readonly LauncherApp app;
        readonly string folder;
        public ObservableCollection<FileRow> Files { get; private set; }
        public Command OpenCommand { get; private set; }
        public Command RefreshCommand { get; private set; }

        public FolderPage(LauncherApp app, string folder)
        {
            this.app = app;
            this.folder = folder;
            Files = new ObservableCollection<FileRow>();
            OpenCommand = new Command(() => { Directory.CreateDirectory(FolderPath); app.Ui.Open(FolderPath); });
            RefreshCommand = new Command(Refresh);
        }

        public string FolderPath { get { return Path.Combine(app.GameDir, folder); } }
        public bool IsEmpty { get { return Files.Count == 0; } }
        public string EmptyText { get { return I18n.T("Поки порожньо. Покладіть файли в папку: {path}", "path", FolderPath); } }

        public virtual void Refresh()
        {
            Files.Clear();
            if (Directory.Exists(FolderPath))
            {
                if (folder == "mods")
                    foreach (var f in Directory.GetFiles(FolderPath).Where(f => f.EndsWith(".jar", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f))
                        Files.Add(new FileRow { Name = Path.GetFileName(f), Note = Core.Files.Human(new FileInfo(f).Length) });
                else
                {
                    foreach (var d in Directory.GetDirectories(FolderPath).OrderBy(d => d))
                        Files.Add(new FileRow { Name = Path.GetFileName(d), Note = I18n.T("(папка)") });
                    foreach (var f in Directory.GetFiles(FolderPath).Where(f => f.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f))
                        Files.Add(new FileRow { Name = Path.GetFileName(f), Note = Path.GetFileName(f) == SkinPack.Name ? I18n.T("(скін з лаунчера)") : "" });
                }
            }
            Raise("IsEmpty");
        }
    }

    public class PacksPage : FolderPage
    {
        public PacksPage(LauncherApp app) : base(app, "resourcepacks") { }
    }

    public class ModsPage : FolderPage
    {
        readonly HomePage home;
        public Command InstallCommand { get; private set; }

        public ModsPage(LauncherApp app, HomePage home) : base(app, "mods")
        {
            this.home = home;
            InstallCommand = new Command(p => Install((string)p));
        }

        public string SelectedText
        {
            get { return I18n.T("Обрана версія гри: {version}", "version", app.Config.Version.Length > 0 ? app.Config.Version : "—"); }
        }

        public void Install(string loader)
        {
            var mc = app.BaseVersion;
            if (mc.Length == 0) { app.Error(I18n.T("Спершу оберіть версію гри на вкладці «Головна».")); return; }
            var name = LoaderInstaller.Name(loader);
            var gameDir = app.GameDir;
            var java = app.Config.JavaPath;
            string id = null;
            app.RunExclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Встановлюю {name} для {version}... (може зайняти кілька хвилин)", "name", name, "version", mc));
                try { id = app.Loaders.Install(gameDir, loader, mc, java, sink, cancel); }
                catch (LoaderException e) { throw new InvalidOperationException(I18n.T("Не вдалося встановити {name}", "name", name) + "\n" + e.Message, e); }
            }, () =>
            {
                home.Version = id;
                home.Filter();
                app.SetStatus(I18n.T("Готово"));
                app.Info(name, I18n.T("Готово") + ": " + id);
                Raise("SelectedText");
            });
        }
    }

    public class SkinRow
    {
        public string FilePath { get; set; }
        public string Name { get; set; }
        public string Model { get; set; }
        public bool Active { get; set; }
    }

    /// <summary>Гардероб скінів: вибрати, назвати, натиснути «Готово».</summary>
    public class SkinsPage : Observable
    {
        readonly LauncherApp app;
        public ObservableCollection<SkinRow> Items { get; private set; }
        public Command ChooseCommand { get; private set; }
        public Command ApplyCommand { get; private set; }
        public Command RemoveCommand { get; private set; }
        public Command DeleteCommand { get; private set; }
        public Command ElyDownloadCommand { get; private set; }
        public Command ElyChangeCommand { get; private set; }
        public Command MicrosoftUploadCommand { get; private set; }
        public List<Choice> Models { get; private set; }
        public Command ViewCommand { get; private set; }
        double yaw = 25;
        SkinRow selected;
        string steve = "";
        string editName = "", model, message = "";

        public SkinsPage(LauncherApp app)
        {
            this.app = app;
            model = app.Config.SkinModel;
            Items = new ObservableCollection<SkinRow>();
            Models = new List<Choice> { new Choice("classic", "Classic (Steve)"), new Choice("slim", "Slim (Alex)") };
            ChooseCommand = new Command(Choose);
            ApplyCommand = new Command(Apply);
            RemoveCommand = new Command(TakeOff);
            DeleteCommand = new Command(Delete);
            ElyDownloadCommand = new Command(DownloadEly);
            ElyChangeCommand = new Command(() => app.Ui.Open(ElyBy.SkinPage));
            MicrosoftUploadCommand = new Command(Upload);
            ViewCommand = new Command(p => Yaw = double.Parse((string)p, System.Globalization.CultureInfo.InvariantCulture));
        }

        public double Yaw { get { return yaw; } set { Set(ref yaw, value); } }
        /// <summary>Скін, який зараз надіто.</summary>
        public string SkinPath { get { return app.Config.SkinPath; } }
        /// <summary>Скін у великому перегляді: вибраний у списку або надітий.</summary>
        public string PreviewPath { get { return ShowsSteve ? steve : selected != null ? selected.FilePath : SkinPath; } }
        /// <summary>Нічого не вибрано й не надіто: показуємо Стіва.</summary>
        bool ShowsSteve { get { return selected == null && SkinPath.Length == 0; } }
        public string PreviewModel { get { return ShowsSteve ? "classic" : Model; } }
        public bool SteveMissing { get { return ShowsSteve && steve.Length == 0; } }
        public bool IsEmpty { get { return Items.Count == 0; } }
        public string Message { get { return message; } set { Set(ref message, value); } }
        public string EditName { get { return editName; } set { Set(ref editName, value ?? ""); } }
        public string Model { get { return model; } set { if (value != null && Set(ref model, value)) Raise("PreviewModel"); } }

        public string ActiveName
        {
            get
            {
                var row = Items.FirstOrDefault(r => r.Active);
                return row != null ? row.Name : I18n.T("Стандартний (скін не обрано)");
            }
        }

        public SkinRow Selected
        {
            get { return selected; }
            set
            {
                if (!Set(ref selected, value)) return;
                if (value != null)
                {
                    EditName = value.Name;
                    Model = value.Model;
                }
                Raise("PreviewPath");
                Raise("PreviewModel");
                Raise("SteveMissing");
            }
        }

        public void Refresh()
        {
            steve = GameSteve.Find(app.GameDir, Path.Combine(Path.GetDirectoryName(app.Storage.ConfigPath), "steve.png"));
            var keep = selected == null ? SkinPath : selected.FilePath;
            // скін, обраний старішою версією, міг лежати поза папкою skins
            var active = SkinPath;
            var folder = Wardrobe.Folder(app.GameDir);
            if (active.Length > 0 && File.Exists(active) && SkinPack.Validate(active) == null
                && !Settings.Storage.Same(Path.GetDirectoryName(active), folder))
                Try(() => SaveSkinPath(Wardrobe.Add(app.GameDir, File.ReadAllBytes(active), Path.GetFileName(active), app.Config.SkinModel)));

            Items.Clear();
            Try(() =>
            {
                foreach (var entry in Wardrobe.List(app.GameDir))
                {
                    bool on = SkinPath.Length > 0 && Settings.Storage.Same(entry.FilePath, SkinPath);
                    Items.Add(new SkinRow { FilePath = entry.FilePath, Name = entry.Name, Model = on ? app.Config.SkinModel : entry.Model, Active = on });
                }
            });
            selected = null;
            Selected = Find(keep) ?? Items.FirstOrDefault(r => r.Active);
            Raise("Selected");
            Raise("SkinPath");
            Raise("PreviewPath");
            Raise("PreviewModel");
            Raise("SteveMissing");
            Raise("ActiveName");
            Raise("IsEmpty");
        }

        SkinRow Find(string path)
        {
            return string.IsNullOrEmpty(path) ? null : Items.FirstOrDefault(r => Settings.Storage.Same(r.FilePath, path));
        }

        bool Try(Action action)
        {
            try { action(); return true; }
            catch (IOException e) { app.Error(e.Message); }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); }
            return false;
        }

        void SaveSkinPath(string path)
        {
            app.Config.SkinPath = path;
            app.Config.Save();
        }

        /// <summary>Кладе скін у гардероб і вибирає його; надівається кнопкою «Готово».</summary>
        void Put(byte[] png, string fileName, string handModel)
        {
            string target = null;
            if (!Try(() => target = Wardrobe.Add(app.GameDir, png, fileName, handModel))) return;
            selected = null;
            Refresh();
            Selected = Find(target);
            Message = I18n.T("Скін у гардеробі. Дайте назву й натисніть «Готово».");
        }

        void Choose()
        {
            var file = app.Ui.PickFile(I18n.T("Обрати PNG"), "PNG|*.png");
            if (file == null) return;
            var problem = SkinPack.Validate(file);
            if (problem != null) { app.Error(problem); return; }
            byte[] png = null;
            if (!Try(() => png = File.ReadAllBytes(file))) return;
            Put(png, Path.GetFileName(file), Model);
        }

        void Apply()
        {
            var row = Selected;
            if (row == null) { app.Info(I18n.T("Скіни"), I18n.T("Оберіть скін у списку.")); return; }
            if (!Try(() => Wardrobe.Update(app.GameDir, row.FilePath, EditName, Model))) return;
            app.Config.SkinPath = row.FilePath;
            app.Config.SkinModel = Model;
            app.Config.Save();
            Refresh();
            Message = I18n.T("Готово! Скін «{name}» буде в грі з наступного запуску.", "name", ActiveName);
        }

        void TakeOff()
        {
            SaveSkinPath("");
            selected = null;
            Refresh();
            Message = "";
        }

        void Delete()
        {
            var row = Selected;
            if (row == null) { app.Info(I18n.T("Скіни"), I18n.T("Оберіть скін у списку.")); return; }
            if (!app.Confirm(I18n.T("Скіни"), I18n.T("Видалити скін «{name}» з гардероба?", "name", row.Name))) return;
            if (!Try(() => Wardrobe.Delete(app.GameDir, row.FilePath))) return;
            if (row.Active) SaveSkinPath("");
            selected = null;
            EditName = "";
            Refresh();
            Message = "";
        }

        string AccountType { get { var a = app.Accounts.Get(); return a == null ? "offline" : a.Type; } }
        public bool IsEly { get { return AccountType == "ely"; } }
        public bool IsMicrosoft { get { return AccountType == "microsoft"; } }

        void DownloadEly()
        {
            var account = app.Accounts.Get();
            if (account == null) return;
            app.Run(() => new ElyBy(app.Http, app.Accounts).Skin(account.Name), skin =>
            {
                if (skin == null || skin.Png == null) { app.Info("Ely.by", I18n.T("На Ely.by для цього ніку нема скіна.")); return; }
                var safe = AccountStore.ValidNick(account.Name) ? account.Name : "skin";
                Put(skin.Png, "ely-" + safe + ".png", skin.Model == "slim" ? "slim" : "classic");
            });
        }

        void Upload()
        {
            var account = app.Accounts.Get();
            if (account == null || account.Type != "microsoft") return;
            var png = PreviewPath;
            if (png.Length == 0 || SkinPack.Validate(png) != null) { app.Error(I18n.T("Спершу оберіть PNG-файл скіна.")); return; }
            if (!app.Confirm("Microsoft", I18n.T("Замінити скін акаунта {name}?", "name", account.Name))) return;
            var handModel = Model;
            var clientId = app.Config.MsClientId;
            app.Run(() =>
            {
                var auth = new MicrosoftAuth(app.Http, app.Accounts);
                auth.UploadSkin(auth.Session(account, clientId), png, handModel);
                return true;
            }, _ => app.Info("Microsoft", I18n.T("Скін змінено.")));
        }
    }

    public class ServerRow
    {
        public SavedServer Server { get; set; }
        public string Text
        {
            get { return Server.Name + " · " + Server.Host + ":" + Server.Port + " · " + (Server.Edition == "bedrock" ? "Bedrock" : "Java"); }
        }
    }

    public class ServersPage : Observable
    {
        readonly LauncherApp app;
        readonly HomePage home;
        string name = "", address = "", edition, message = "";
        ServerRow selected;

        public ObservableCollection<ServerRow> Items { get; private set; }
        public List<Choice> Editions { get; private set; }
        public Command AddCommand { get; private set; }
        public Command ConnectCommand { get; private set; }
        public Command PingCommand { get; private set; }
        public Command DeleteCommand { get; private set; }

        public ServersPage(LauncherApp app, HomePage home)
        {
            this.app = app;
            this.home = home;
            edition = app.Config.Edition;
            Editions = new List<Choice> { new Choice("java", "Java"), new Choice("bedrock", "Bedrock") };
            Items = new ObservableCollection<ServerRow>();
            AddCommand = new Command(Add);
            ConnectCommand = new Command(() => With(Connect));
            PingCommand = new Command(() => With(Ping));
            DeleteCommand = new Command(() => With(Delete));
            Refresh();
        }

        public string Name { get { return name; } set { Set(ref name, value ?? ""); } }
        public string Address { get { return address; } set { Set(ref address, value ?? ""); } }
        public string Edition { get { return edition; } set { if (value != null) Set(ref edition, value); } }
        public string Message { get { return message; } set { Set(ref message, value); } }
        public ServerRow Selected { get { return selected; } set { Set(ref selected, value); } }

        public void Refresh()
        {
            Items.Clear();
            foreach (var s in Servers.Load(app.GameDir)) Items.Add(new ServerRow { Server = s });
        }

        void With(Action<SavedServer> action)
        {
            if (Selected == null) { app.Info(I18n.T("Сервери"), I18n.T("Оберіть сервер у списку.")); return; }
            action(Selected.Server);
        }

        void SaveList(IEnumerable<SavedServer> items)
        {
            Servers.Save(app.GameDir, items);
            Refresh();
        }

        void Add()
        {
            ServerTarget target;
            try { target = Servers.ParseAddress(Address, Edition); }
            catch (FormatException) { app.Error(I18n.T("Неправильна адреса. Приклад: play.example.net:25565")); return; }
            var server = new SavedServer
            {
                Name = Name.Trim().Length > 0 ? Name.Trim() : target.Host,
                Host = target.Host, Port = target.Port, Edition = Edition
            };
            var list = Servers.Load(app.GameDir);
            list.Add(server);
            SaveList(list);
            Message = "";
            if (server.Edition == "java")
            {
                var result = GameServerList.Add(app.GameDir, server.Name, server.Host, server.Port);
                Message = result == "added" ? I18n.T("Сервер додано і в список самої гри (Мультиплеєр).")
                    : result == "exists" ? I18n.T("Цей сервер уже є в списку гри.")
                    : I18n.T("Сервер збережено, але файл servers.dat гри не вдалося прочитати, тож у списку гри його не буде.");
            }
            Name = "";
            Address = "";
        }

        void Connect(SavedServer s)
        {
            if (s.Edition != "bedrock")
            {
                home.Play(new ServerTarget { Host = s.Host, Port = s.Port });
                return;
            }
            if (!Platform.IsWindows) { app.Error(I18n.T("Bedrock доступний лише у Windows.")); return; }
            try { app.Ui.Open(Servers.BedrockAddUri(s.Name, s.Host, s.Port, Bedrock.Scheme(app.Config.BedrockEdition))); }
            catch (Exception e) { app.Error(e.Message); }
        }

        void Ping(SavedServer s)
        {
            Message = "...";
            app.Run(() =>
            {
                try { return s.Edition == "bedrock" ? Servers.PingBedrock(s.Host, s.Port) : Servers.PingJava(s.Host, s.Port); }
                catch (Exception e)
                {
                    app.Log(s.Name + ": " + e.Message);
                    return null;
                }
            }, r => Message = r == null
                ? I18n.T("{name}: не відповідає (може бути вимкнений або блокує перевірку).", "name", s.Name)
                : I18n.T("{name}: онлайн {online}/{max}, версія {version}, {ms} мс", "name", s.Name, "online", r.Online, "max", r.Max, "version", r.Version, "ms", r.Ms));
        }

        void Delete(SavedServer s)
        {
            if (!app.Confirm(I18n.T("Сервери"), I18n.T("Видалити сервер {name}?", "name", s.Name))) return;
            var list = Servers.Load(app.GameDir);
            list.RemoveAll(x => x.Host == s.Host && x.Port == s.Port && x.Name == s.Name && x.Edition == s.Edition);
            SaveList(list);
            if (s.Edition == "java") GameServerList.Remove(app.GameDir, s.Name, s.Host, s.Port);
        }
    }
}
