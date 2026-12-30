using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MyLauncher.Core;
using MyLauncher.Settings;

namespace MyLauncher.Presentation
{
    public class NavItem : Observable
    {
        bool selected;
        public string Key { get; set; }
        public string Title { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class ThemeItem : Observable
    {
        bool selected;
        public string Key { get; set; }
        public string Title { get; set; }
        public string Subtitle { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class MainViewModel : Observable
    {
        static readonly string[][] ThemeNames =
        {
            new[] { "autumn", "Осінь", "Теплий вечір і падаюче листя" },
            new[] { "winter", "Зима", "Рідке скло, Aero та легкий сніг" },
            new[] { "classic", "Класичний", "Зелений, коричневий, простий" },
            new[] { "glass", "Рідке скло", "Прозорі панелі, розмиття" },
            new[] { "aero", "Аеро", "Скляні панелі, як у Windows 7" },
        };
        const int MainThemeCount = 3;
        static readonly string[] DeveloperSequence = { "autumn", "winter", "classic" };
        readonly List<string> picked = new List<string>();

        public readonly LauncherApp App;
        /// <summary>Репозиторій GitHub для перевірки оновлень; порожньо - перевірка вимкнена.</summary>
        public string UpdateRepo = "";
        public string UpdateAsset = "";
        /// <summary>Папка програми та назва exe - для помічника оновлення.</summary>
        public string AppDir = AppDomain.CurrentDomain.BaseDirectory;
        public string AppExe = "MyLauncher.exe";
        /// <summary>Запуск UpdateHelper.exe; тести підміняють.</summary>
        public Action<UpdatePlan> StartHelper = UpdateHelper.Start;

        object page;
        string pageKey;
        string ram = "";

        public HomePage Home { get; private set; }
        public FriendsPage Friends { get; private set; }
        public ModsPage Mods { get; private set; }
        public PacksPage Packs { get; private set; }
        public ModCatalogPage ModCatalog { get; private set; }
        public PackCatalogPage PackCatalog { get; private set; }
        public SkinsPage Skins { get; private set; }
        public ServersPage Servers { get; private set; }
        public AccountsPage Accounts { get; private set; }
        public SettingsPage Settings { get; private set; }
        public StoragePage Storage { get; private set; }
        public AboutPage About { get; private set; }
        public BedrockPage Bedrock { get; private set; }
        public BedrockPacksPage BedrockPacks { get; private set; }
        public DeveloperPage Developer { get; private set; }
        public FpsPage Fps { get; private set; }
        public ImportPage Import { get; private set; }
        /// <summary>Пошук TLauncher одразу при відкритті сторінки; самоперевірка вікна вимикає.</summary>
        public bool AutoImportSearch = true;

        public ObservableCollection<NavItem> Navigation { get; private set; }
        public List<ThemeItem> Themes { get; private set; }
        public List<ThemeItem> MainThemes { get { return Themes.Take(MainThemeCount).ToList(); } }
        public List<ThemeItem> ExtraThemes { get { return Themes.Skip(MainThemeCount).ToList(); } }
        string returnKey;

        /// <summary>Відомості про залізо; вікно підставляє рівень відеоадаптера.</summary>
        public Func<HardwareInfo> Probe = () =>
        {
            var m = LauncherApp.Memory();
            return Performance.Probe(m[0], m[1], -1, false);
        };
        public HardwareInfo Hardware { get; private set; }
        /// <summary>Скільки тривав запуск до появи вікна (для режиму розробника).</summary>
        public long StartupMs;
        public Command NavigateCommand { get; private set; }
        public Command ThemeCommand { get; private set; }
        public Command EditionCommand { get; private set; }

        /// <summary>Мова або папка гри змінилися: вікно треба перемалювати.</summary>
        public event Action Rebuilt;
        public event Action AppearanceChanged;

        public MainViewModel(LauncherApp app)
        {
            App = app;
            Navigation = new ObservableCollection<NavItem>();
            NavigateCommand = new Command(p => Navigate((string)p));
            ThemeCommand = new Command(p => SelectTheme((string)p));
            EditionCommand = new Command(p => SetEdition((string)p));
            Build();
            app.Reloaded += () => { Friends.Shutdown(); Build(); Friends.Start(); Navigate("storage"); Raised(); };
        }

        void Build()
        {
            if (Home != null) Home.Detach();
            if (Fps != null) Fps.Detach();
            if (Import != null) Import.Detach();
            Themes = ThemeNames.Select(t => new ThemeItem { Key = t[0], Title = I18n.T(t[1]), Subtitle = I18n.T(t[2]), Selected = t[0] == App.Config.Theme }).ToList();
            Home = new HomePage(App);
            Fps = new FpsPage(App, Home);
            Import = new ImportPage(App, Home);
            Mods = new ModsPage(App, Home);
            Packs = new PacksPage(App);
            ModCatalog = new ModCatalogPage(App, this);
            PackCatalog = new PackCatalogPage(App, this);
            Skins = new SkinsPage(App);
            Servers = new ServersPage(App, Home);
            Accounts = new AccountsPage(App, Home);
            Friends = new FriendsPage(App, Home);
            Settings = new SettingsPage(App, Home, this);
            Developer = new DeveloperPage(App, this);
            Import.CloseRequested = CloseImport;
            Storage = new StoragePage(App);
            About = new AboutPage(App);
            Bedrock = new BedrockPage(App);
            BedrockPacks = new BedrockPacksPage(App);
            BuildNavigation();
        }

        void Raised()
        {
            RaiseAll();
            var handler = Rebuilt;
            if (handler != null) handler();
        }

        public void Start()
        {
            if (Hardware == null) DetectPerformance(false);
            Navigate(pageKey ?? (IsBedrock ? "bhome" : "home"));
            Home.RefreshVersions();
            Friends.Start();
            RefreshRam();
            var failure = UpdateHistory.TakeFailure(App.UpdateStateFile, App.AppVersion);
            if (failure != null)
                App.Error(I18n.T("Оновлення не вдалося, залишено попередню версію.\n{details}", "details", failure), I18n.T("Оновлення лаунчера"));
            if (App.Config.CheckUpdates) CheckUpdates(false);
        }

        public bool IsBedrock { get { return App.Config.Edition == "bedrock"; } }
        public bool IsJava { get { return !IsBedrock; } }
        /// <summary>Bedrock існує лише з Windows 10.</summary>
        public bool BedrockSupported { get { return !Platform.IsWindows || Platform.IsWindows10OrNewer; } }
        public string VersionText { get { return "v" + App.AppVersion; } }
        public string RamText { get { return ram; } }
        public string ThemeText { get { return I18n.T("Тема: {name}", "name", Themes.First(t => t.Key == Theme).Title); } }

        public void RefreshRam()
        {
            var m = LauncherApp.Memory();
            ram = I18n.T("ОЗП: вільно {free} з {total} ГБ", "free", m[1].ToString("0.0"), "total", m[0].ToString("0.0"));
            Raise("RamText");
        }

        void BuildNavigation()
        {
            var items = IsBedrock
                ? new[] { "bhome|Головна", "bpacks|Пакунки", "servers|Сервери", "accounts|Акаунти", "settings|Налаштування", "storage|Сховище", "about|Про програму" }
                : new[] { "home|Головна", "fps|FPS BOOST", "mods|Моди", "catalog|Каталог модів", "packs|Ресурспаки", "rpcatalog|Каталог ресурс-паків", "skins|Скіни", "servers|Сервери", "accounts|Акаунти", "friends|Друзі", "import|Імпорт", "settings|Налаштування", "storage|Сховище", "about|Про програму" };
            Navigation.Clear();
            if (App.Config.DeveloperMode) items = items.Concat(new[] { "developer|Розробник" }).ToArray();
            foreach (var item in items)
            {
                var parts = item.Split('|');
                Navigation.Add(new NavItem { Key = parts[0], Title = I18n.T(parts[1]), Selected = parts[0] == pageKey });
            }
        }

        public object Page { get { return page; } private set { Set(ref page, value); } }
        public string PageKey { get { return pageKey; } }

        public void Navigate(string key)
        {
            if (key == "developer" && !App.Config.DeveloperMode) key = "settings";
            if (key != "import") returnKey = key;
            pageKey = key;
            foreach (var n in Navigation) n.Selected = n.Key == key;
            switch (key)
            {
                case "fps": Fps.Refresh(); Page = Fps; break;
                case "import": Page = Import; if (AutoImportSearch) Import.Open(); break;
                case "mods": Mods.Refresh(); Mods.Raise("SelectedText"); Page = Mods; break;
                case "packs": Packs.Refresh(); Page = Packs; break;
                case "catalog": Page = ModCatalog; ModCatalog.Open(); break;
                case "rpcatalog": Page = PackCatalog; PackCatalog.Open(); break;
                case "skins": Skins.Refresh(); Skins.RaiseAll(); Page = Skins; break;
                case "servers": Servers.Edition = App.Config.Edition; Servers.Refresh(); Page = Servers; break;
                case "accounts": Accounts.Refresh(); Page = Accounts; break;
                case "friends": Page = Friends; break;
                case "settings": Settings.RaiseAll(); Page = Settings; break;
                case "developer": Developer.Refresh(); Page = Developer; break;
                case "storage": Storage.Refresh(); Page = Storage; break;
                case "about": Page = About; break;
                case "bhome": Page = Bedrock; Bedrock.Check(); break;
                case "bpacks": Page = BedrockPacks; break;
                default: Home.UpdateStatus(); Page = Home; break;
            }
            Raise("PageKey");
        }

        public void SetEdition(string edition)
        {
            if (edition == App.Config.Edition || (edition == "bedrock" && !BedrockSupported)) return;
            App.Config.Edition = edition == "bedrock" ? "bedrock" : "java";
            App.Config.Save();
            BuildNavigation();
            Raise("IsBedrock");
            Raise("IsJava");
            Navigate(IsBedrock ? "bhome" : "home");
        }

        public string Theme
        {
            get { return App.Config.Theme; }
            set
            {
                if (value == App.Config.Theme || !Config.Themes.Contains(value)) return;
                App.Config.Theme = value;
                App.Config.Save();
                foreach (var t in Themes) t.Selected = t.Key == value;
                Raise();
                Raise("ThemeText");
                Appearance();
            }
        }

        void CloseImport()
        {
            // назад туди, звідки відкрили; сторінка іншої редакції не підходить
            var key = returnKey != null && Navigation.Any(n => n.Key == returnKey) ? returnKey : IsBedrock ? "bhome" : "home";
            Navigate(key);
        }

        // ---------------- анімації та продуктивність ----------------

        /// <summary>Оцінює комп'ютер один раз; повторно - лише якщо змінилося залізо або на вимогу.</summary>
        public void DetectPerformance(bool force)
        {
            Hardware = Probe();
            var fingerprint = Hardware.Fingerprint;
            if (!force && App.Config.PerfLevel.Length > 0 && App.Config.PerfHardware == fingerprint) return;
            var rating = Performance.Rate(Hardware);
            App.Config.PerfLevel = rating.Level;
            App.Config.PerfReason = rating.Reason;
            App.Config.PerfHardware = fingerprint;
            App.Config.Save();
        }

        public string Motion
        {
            get { return App.Config.Motion; }
            set
            {
                if (value == null || value == App.Config.Motion || !Config.MotionModes.Contains(value)) return;
                App.Config.Motion = value;
                App.Config.Save();
                Raise();
                Raise("Animations");
                Appearance();
            }
        }

        /// <summary>Повні ефекти: увімкнено вручну або автоматика вважає комп'ютер достатньо потужним.</summary>
        public bool FullEffects
        {
            get { return App.Config.Motion == "on" || App.Config.Motion == "auto" && App.Config.PerfLevel == PerfRating.Full; }
        }

        public bool Animations { get { return FullEffects; } }
        public bool ShowParticles { get { return FullEffects && App.Config.DevParticles; } }
        public bool BlurEnabled { get { return App.Config.DevBlur; } }
        public int UiScale { get { return App.Config.UiScale; } }

        // ---------------- теми та режим розробника ----------------

        /// <summary>Вибір теми користувачем; послідовність Осінь - Зима - Класична відкриває режим розробника.</summary>
        public void SelectTheme(string key)
        {
            if (!Config.Themes.Contains(key)) return;
            Theme = key;
            picked.Add(key);
            while (picked.Count > DeveloperSequence.Length) picked.RemoveAt(0);
            if (App.Config.DeveloperMode || !picked.SequenceEqual(DeveloperSequence)) return;
            App.Config.DeveloperMode = true;
            App.Config.Save();
            BuildNavigation();
            App.Info(I18n.T("Режим розробника"), I18n.T("Режим розробника увімкнено. У меню з'явилася вкладка «Розробник»."));
        }

        public void DisableDeveloperMode()
        {
            App.Config.DeveloperMode = false;
            App.Config.DevParticles = true;
            App.Config.DevBlur = true;
            App.Config.UiScale = 100;
            App.Config.Save();
            picked.Clear();
            BuildNavigation();
            Navigate("settings");
            Appearance();
        }

        public string CustomBackground
        {
            get { return App.Config.CustomBackground; }
            set { App.Config.CustomBackground = value; App.Config.Save(); Raise(); Appearance(); }
        }

        public void Appearance()
        {
            var handler = AppearanceChanged;
            if (handler != null) handler();
        }

        public void SetLanguage(string code)
        {
            if (code == App.Config.Language) return;
            if (!App.CanChange)
            {
                App.Info(I18n.T("Мова"), I18n.T("Дочекайтесь завершення поточної операції."));
                return;
            }
            App.Config.Language = code;
            App.Config.Save();
            I18n.SetLanguage(code);
            var key = pageKey;
            Friends.Stop();
            Build();
            Home.RefreshVersions();
            Friends.Start();
            Navigate(key);
            RefreshRam();
            Raised();
        }

        string updateStatus;
        /// <summary>Підсумок останньої перевірки оновлень для сторінки налаштувань.</summary>
        public string UpdateStatus
        {
            get { return updateStatus ?? I18n.T("Ще не перевірялося."); }
            private set { updateStatus = value; Raise(); }
        }

        public void CheckUpdates(bool manual)
        {
            var updater = new Updater(App.Http, UpdateRepo);
            var title = I18n.T("Оновлення лаунчера");
            if (!updater.Configured)
            {
                UpdateStatus = I18n.T("Для цієї збірки не налаштовано репозиторій оновлень.");
                App.Log(UpdateStatus);
                if (manual) App.Info(title, UpdateStatus);
                return;
            }
            UpdateStatus = I18n.T("Перевіряю оновлення...");
            App.Spawn(() =>
            {
                UpdateResult result;
                try { result = updater.Check(App.AppVersion, UpdateAsset); }
                catch (Exception e)
                {
                    App.Log(e.Message);
                    App.Ui.Post(() =>
                    {
                        // недоступний сервер - це не «оновлень немає»
                        UpdateStatus = I18n.T("Не вдалося перевірити оновлення: {details}", "details", App.Explain(e));
                        if (manual) App.Error(UpdateStatus, title);
                    });
                    return;
                }
                App.Ui.Post(() => Offer(updater, result, title, manual));
            });
        }

        void Offer(Updater updater, UpdateResult result, string title, bool manual)
        {
            var info = result.Info;
            var problem = result.State == UpdateState.NoRelease ? I18n.T("У репозиторії ще немає жодного релізу.")
                : result.State == UpdateState.RepoNotFound ? I18n.T("Репозиторій оновлень не знайдено: перевірте адресу; він має бути публічним.")
                : result.State == UpdateState.BadTag ? I18n.T("Тег останнього релізу не є номером версії (потрібно, наприклад, v3.0.0).")
                : null;
            if (problem != null || result.State == UpdateState.UpToDate)
            {
                UpdateStatus = problem ?? I18n.T("Встановлено найновішу версію.");
                if (problem != null) App.Log(problem);
                if (manual) App.Info(title, UpdateStatus);
                return;
            }
            UpdateStatus = I18n.T("Доступна нова версія {version}.", "version", info.Version);
            if (result.State == UpdateState.MissingFiles)
            {
                App.Log(I18n.T("Реліз {version} ще не містить інсталятора з контрольною сумою.", "version", info.Version));
                if (manual && App.Ui.Dialog(title, I18n.T("Реліз {version} ще не містить інсталятора з контрольною сумою.", "version", info.Version),
                        new[] { I18n.T("Відкрити сторінку"), I18n.T("Пізніше") }, null) == 0)
                    App.Ui.Open(info.PageUrl);
                return;
            }
            // захист від циклу: цю версію вже пробували поставити, і це не вдалося
            if (!manual && UpdateHistory.Blocked(App.UpdateStateFile, info.Version, App.AppVersion))
            {
                App.Log(I18n.T("Оновлення {version} минулого разу не встановилося; повторіть вручну в налаштуваннях.", "version", info.Version));
                return;
            }
            var canDownload = !App.Storage.Portable;
            var buttons = canDownload
                ? new[] { I18n.T("Завантажити й встановити"), I18n.T("Відкрити сторінку"), I18n.T("Пізніше") }
                : new[] { I18n.T("Відкрити сторінку"), I18n.T("Пізніше") };
            var answer = App.Ui.Dialog(title, I18n.T("Доступна нова версія {version}.", "version", info.Version), buttons, null);
            if (answer < 0 || answer == buttons.Length - 1) return;
            if (!canDownload || answer == 1) { App.Ui.Open(info.PageUrl); return; }
            if (!App.CanChange) { App.Info(title, I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            UpdatePlan plan = null;
            App.RunExclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Завантажую оновлення..."));
                var file = updater.Download(info, Path.Combine(Path.GetTempPath(), "MyLauncher-update"), sink.Progress, cancel);
                plan = new UpdatePlan
                {
                    Installer = file, Sha256 = Files.Sha256(file), InstallDir = AppDir.TrimEnd(Path.DirectorySeparatorChar), Exe = AppExe,
                    Version = info.Version, FromVersion = App.AppVersion, StateFile = App.UpdateStateFile, WaitPid = Process.GetCurrentProcess().Id,
                };
            }, () =>
            {
                try { StartHelper(plan); }
                catch (Exception e) { App.Error(e.Message, title); return; }
                App.Ui.Close();
            });
        }
    }
}
