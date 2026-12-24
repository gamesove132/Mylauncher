using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
            new[] { "winter", "Зима", "Сніг і крижаний блиск" },
            new[] { "glass", "Рідке скло", "Прозорі панелі, розмиття" },
            new[] { "classic", "Класичний", "Зелений, коричневий, простий" },
            new[] { "aero", "Аеро", "Скляні панелі, як у Windows 7" },
            new[] { "autumn", "Осінь", "Теплий вечір і падаюче листя" },
            new[] { "minecraft", "Майнкрафт", "Фон із меню вибраної версії гри" },
        };

        public readonly LauncherApp App;
        /// <summary>Репозиторій GitHub для перевірки оновлень; порожньо - перевірка вимкнена.</summary>
        public string UpdateRepo = "";
        public string UpdateAsset = "";

        object page;
        string pageKey;
        string ram = "";

        public HomePage Home { get; private set; }
        public FriendsPage Friends { get; private set; }
        public ModsPage Mods { get; private set; }
        public PacksPage Packs { get; private set; }
        public SkinsPage Skins { get; private set; }
        public ServersPage Servers { get; private set; }
        public AccountsPage Accounts { get; private set; }
        public SettingsPage Settings { get; private set; }
        public StoragePage Storage { get; private set; }
        public AboutPage About { get; private set; }
        public BedrockPage Bedrock { get; private set; }
        public BedrockPacksPage BedrockPacks { get; private set; }

        public ObservableCollection<NavItem> Navigation { get; private set; }
        public List<ThemeItem> Themes { get; private set; }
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
            ThemeCommand = new Command(p => Theme = (string)p);
            EditionCommand = new Command(p => SetEdition((string)p));
            Build();
            app.Reloaded += () => { Friends.Shutdown(); Build(); Friends.Start(); Navigate("storage"); Raised(); };
        }

        void Build()
        {
            if (Home != null) Home.Detach();
            Themes = ThemeNames.Select(t => new ThemeItem { Key = t[0], Title = I18n.T(t[1]), Subtitle = I18n.T(t[2]), Selected = t[0] == App.Config.Theme }).ToList();
            Home = new HomePage(App);
            Mods = new ModsPage(App, Home);
            Packs = new PacksPage(App);
            Skins = new SkinsPage(App);
            Servers = new ServersPage(App, Home);
            Accounts = new AccountsPage(App, Home);
            Friends = new FriendsPage(App, Home);
            Settings = new SettingsPage(App, Home, this);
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
            Navigate(IsBedrock ? "bhome" : "home");
            Home.RefreshVersions();
            Friends.Start();
            RefreshRam();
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
                : new[] { "home|Головна", "mods|Моди", "packs|Ресурспаки", "skins|Скіни", "servers|Сервери", "accounts|Акаунти", "friends|Друзі", "settings|Налаштування", "storage|Сховище", "about|Про програму" };
            Navigation.Clear();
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
            pageKey = key;
            foreach (var n in Navigation) n.Selected = n.Key == key;
            switch (key)
            {
                case "mods": Mods.Refresh(); Mods.Raise("SelectedText"); Page = Mods; break;
                case "packs": Packs.Refresh(); Page = Packs; break;
                case "skins": Skins.Refresh(); Skins.RaiseAll(); Page = Skins; break;
                case "servers": Servers.Edition = App.Config.Edition; Servers.Refresh(); Page = Servers; break;
                case "accounts": Accounts.Refresh(); Page = Accounts; break;
                case "friends": Page = Friends; break;
                case "settings": Settings.RaiseAll(); Page = Settings; break;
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

        public bool Animations
        {
            get { return App.Config.Animations; }
            set { App.Config.Animations = value; App.Config.Save(); Raise(); Appearance(); }
        }

        public string CustomBackground
        {
            get { return App.Config.CustomBackground; }
            set { App.Config.CustomBackground = value; App.Config.Save(); Raise(); Appearance(); }
        }

        void Appearance()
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

        public void CheckUpdates(bool manual)
        {
            var updater = new Updater(App.Http, UpdateRepo);
            var title = I18n.T("Оновлення лаунчера");
            if (!updater.Configured)
            {
                if (manual) App.Info(title, I18n.T("Для цієї збірки не налаштовано репозиторій оновлень."));
                return;
            }
            App.Spawn(() =>
            {
                UpdateInfo info;
                try { info = updater.Check(App.AppVersion, UpdateAsset); }
                catch (Exception e)
                {
                    App.Log(e.Message);
                    if (manual) App.Ui.Post(() => App.Error(App.Explain(e)));
                    return;
                }
                App.Ui.Post(() => Offer(updater, info, title, manual));
            });
        }

        void Offer(Updater updater, UpdateInfo info, string title, bool manual)
        {
            if (info == null)
            {
                if (manual) App.Info(title, I18n.T("Встановлено найновішу версію."));
                return;
            }
            var canDownload = !App.Storage.Portable && !string.IsNullOrEmpty(info.AssetUrl) && !string.IsNullOrEmpty(info.ShaUrl);
            var buttons = canDownload
                ? new[] { I18n.T("Завантажити й встановити"), I18n.T("Відкрити сторінку"), I18n.T("Пізніше") }
                : new[] { I18n.T("Відкрити сторінку"), I18n.T("Пізніше") };
            var answer = App.Ui.Dialog(title, I18n.T("Доступна нова версія {version}.", "version", info.Version), buttons, null);
            if (answer < 0 || answer == buttons.Length - 1) return;
            if (!canDownload || answer == 1) { App.Ui.Open(info.PageUrl); return; }
            if (!App.CanChange) { App.Info(title, I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            string file = null;
            App.RunExclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Завантажую оновлення..."));
                file = updater.Download(info, Path.Combine(Path.GetTempPath(), "MyLauncher-update"));
            }, () =>
            {
                // інсталятор запускається видимо, після перевірки SHA-256 і згоди користувача
                App.Ui.Open(file);
                App.Ui.Close();
            });
        }
    }
}
