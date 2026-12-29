using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Friends;
using MyLauncher.Java;
using MyLauncher.Launch;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class VersionItem
    {
        public string Id { get; set; }
        public string Kind { get; set; }
        public bool Installed { get; set; }
    }

    public class HomePage : Observable
    {
        readonly LauncherApp app;
        List<string> all = new List<string>();
        string search = "", category = "all";
        bool heavyConfirmed, fetching;

        public ObservableCollection<VersionItem> Versions { get; private set; }
        public List<Choice> Categories { get; private set; }
        public List<Choice> Profiles { get; private set; }
        public Command PlayCommand { get; private set; }
        public Command VerifyCommand { get; private set; }
        public Command BrowseJavaCommand { get; private set; }
        public Command LogCommand { get; private set; }
        public Command CancelCommand { get; private set; }
        public Command HideImportCommand { get; private set; }

        /// <summary>Підміняється в тестах, щоб не запускати справжній процес.</summary>
        public Action<ProcessStartInfo, bool, Action<string>, Action<int>> Starter = StartProcess;

        public HomePage(LauncherApp app)
        {
            this.app = app;
            Versions = new ObservableCollection<VersionItem>();
            var names = new[] { "Всі", "Встановлені", "Релізи", "Снапшоти", "Forge", "Fabric", "NeoForge", "Quilt", "Старі" };
            Categories = VersionCatalog.Categories.Select((key, i) => new Choice(key, I18n.T(names[i]))).ToList();
            Profiles = new List<Choice>
            {
                new Choice("auto", I18n.T("Автоматичний")),
                new Choice("standard", I18n.T("Стандартний")),
                new Choice("low", I18n.T("Слабкий ПК")),
                new Choice("max", I18n.T("Максимум FPS")),
            };
            PlayCommand = new Command(() => Play(null), () => app.CanChange);
            VerifyCommand = new Command(Verify, () => app.CanChange);
            BrowseJavaCommand = new Command(() =>
            {
                var file = app.Ui.PickFile(I18n.T("Java"), "java.exe, javaw.exe|java.exe;javaw.exe|*.*|*.*");
                if (file != null) JavaPath = file;
            });
            LogCommand = new Command(app.Ui.ShowLog);
            CancelCommand = new Command(app.Cancel);
            HideImportCommand = new Command(() => { app.Config.HideImportBanner = true; app.Config.Save(); Raise("ShowImportBanner"); });
            app.PropertyChanged += OnAppChanged;
            UpdateStatus();
        }

        public LauncherApp App { get { return app; } }
        public bool ShowImportBanner { get { return !app.Config.HideImportBanner; } }

        void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != "CanChange") return;
            PlayCommand.Refresh();
            VerifyCommand.Refresh();
            Raise("PlayText");
        }

        public void Detach() { app.PropertyChanged -= OnAppChanged; }

        public string PlayText { get { return app.CanChange ? I18n.T("Запустити Minecraft") : I18n.T("Виконується..."); } }

        // ---------------- поля ----------------

        public string Username
        {
            get { return app.Config.Username; }
            set
            {
                app.Config.Username = (value ?? "").Trim();
                var account = app.Accounts.Get();
                if (account != null && account.Type == "offline" && account.Name != app.Config.Username)
                {
                    app.Accounts.Active = "";
                    app.Accounts.Save();
                }
                app.Config.Save();
                Raise();
                Raise("LoginText");
                UpdateStatus();
            }
        }

        public string LoginText
        {
            get
            {
                var account = app.Accounts.Get();
                return account == null || account.Type == "offline"
                    ? I18n.T("офлайн (за нікнеймом)")
                    : I18n.T("Вхід: {who}", "who", account.Name + " · " + (account.Type == "microsoft" ? "Microsoft" : "Ely.by"));
            }
        }

        public string Version
        {
            get { return app.Config.Version; }
            set
            {
                if (string.IsNullOrEmpty(value) || value == app.Config.Version) return;
                app.Config.Version = value;
                app.Config.Save();
                Raise();
                UpdateStatus();
            }
        }

        public bool ShowSnapshots
        {
            get { return app.Config.ShowSnapshots; }
            set { app.Config.ShowSnapshots = value; app.Config.Save(); Raise(); RefreshVersions(); }
        }

        public string Search { get { return search; } set { if (Set(ref search, value ?? "")) Filter(); } }
        public string Category { get { return category; } set { if (value != null && Set(ref category, value)) Filter(); } }

        public int MaxRam { get { return LauncherApp.MaxRam; } }

        public int Ram
        {
            get { return AutoRam ? RecommendedRam : Math.Max(1, Math.Min(app.Config.RamGb, MaxRam)); }
            set
            {
                if (AutoRam) return;
                app.Config.RamGb = value; app.Config.Save(); Raise(); Raise("RamText");
            }
        }

        public bool AutoRam
        {
            get { return app.Config.AutoRam; }
            set
            {
                if (!value) app.Config.RamGb = Ram; // ручний режим починається з поточного значення
                app.Config.AutoRam = value; app.Config.Save();
                Raise(); Raise("ManualRam"); Raise("Ram"); Raise("RamText");
            }
        }

        public bool ManualRam { get { return !AutoRam; } }

        int RecommendedRam
        {
            get
            {
                var modded = app.Config.Version.Length > 0 && VersionCatalog.Loaders.Contains(VersionCatalog.Kind(app.Config.Version));
                return Optimizer.RecommendedRam(LauncherApp.Memory()[0], MaxRam, modded);
            }
        }

        public string RamText { get { return I18n.T("{n} ГБ", "n", Ram); } }

        public string RamHint { get { return I18n.T("ОЗП · радимо {n} ГБ", "n", RecommendedRam); } }

        public string JavaPath
        {
            get { return app.Config.JavaPath; }
            set { app.Config.JavaPath = (value ?? "").Trim(); app.Config.Save(); Raise(); }
        }

        public string JvmExtra
        {
            get { return app.Config.JvmExtra; }
            set { app.Config.JvmExtra = value ?? ""; app.Config.Save(); Raise(); }
        }

        public string JvmProfile
        {
            get { return app.Config.JvmProfile; }
            set { if (value == null) return; app.Config.JvmProfile = value; app.Config.Save(); Raise(); }
        }

        public bool HighPriority
        {
            get { return app.Config.HighPriority; }
            set { app.Config.HighPriority = value; app.Config.Save(); Raise(); }
        }

        public bool CloseOnLaunch
        {
            get { return app.Config.CloseOnLaunch; }
            set { app.Config.CloseOnLaunch = value; app.Config.Save(); Raise(); }
        }

        // ---------------- список версій ----------------

        public void RefreshVersions()
        {
            if (fetching) return;
            fetching = true;
            var snapshots = ShowSnapshots;
            var gameDir = app.GameDir;
            app.Run(() => app.Catalog.Fetch(gameDir, snapshots), ids =>
            {
                fetching = false;
                all = ids;
                if (app.Config.Version.Length == 0 && ids.Count > 0)
                    Version = VersionCatalog.LightVersions.FirstOrDefault(ids.Contains) ?? ids[0];
                Filter();
                UpdateStatus();
            }, () => fetching = false);
        }

        public ICollection<string> AllVersions { get { return all; } }

        public void Filter()
        {
            var installed = new HashSet<string>(VersionCatalog.Installed(app.GameDir));
            Versions.Clear();
            foreach (var id in all.Union(installed))
            {
                var kind = VersionCatalog.Kind(id, app.Catalog.Types);
                if (category == "installed" ? !installed.Contains(id) : category != "all" && kind != category) continue;
                if (search.Length > 0 && id.IndexOf(search.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                Versions.Add(new VersionItem { Id = id, Kind = kind, Installed = installed.Contains(id) });
            }
        }

        // ---------------- стан ----------------

        public void UpdateStatus()
        {
            Raise("RamHint");
            if (AutoRam) { Raise("Ram"); Raise("RamText"); }
            if (app.IsBusy || app.GameRunning) return;
            var version = app.Config.Version;
            if (!AccountStore.ValidNick(app.Config.Username) && !UsesAccount)
                app.SetStatus(I18n.T("Введіть коректний нікнейм: 3-16 символів, латиниця, цифри або _"), "warn");
            else if (version.Length == 0) app.SetStatus(I18n.T("Оберіть версію Minecraft"), "warn");
            else if (VersionCatalog.IsHeavy(app.BaseVersion))
                app.SetStatus(I18n.T("Версія {v} вимоглива: на старих комп'ютерах може не потягнути.", "v", version), "warn");
            else if (!VersionCatalog.IsInstalled(app.GameDir, version))
                app.SetStatus(I18n.T("Версія {v} буде встановлена під час запуску", "v", version), "ok");
            else app.SetStatus(I18n.T("Готово до запуску: {v}, нік {name}", "v", version, "name", app.Config.Username), "ok");
        }

        bool UsesAccount
        {
            get { var a = app.Accounts.Get(); return a != null && a.Type != "offline"; }
        }

        // ---------------- перевірка файлів ----------------

        public void Verify()
        {
            var version = app.Config.Version;
            if (version.Length == 0) { app.Error(I18n.T("Оберіть версію Minecraft")); return; }
            var gameDir = app.GameDir;
            int changed = 0;
            app.RunExclusive((sink, cancel) => changed = app.Installer.Install(gameDir, version, true, true, sink, cancel), () =>
            {
                var text = changed == 0 ? I18n.T("Усі файли цілі.") : I18n.T("Виправлено або завантажено файлів: {n}", "n", changed);
                app.SetStatus(text);
                app.Info(I18n.T("Перевірити файли"), text);
                Filter();
            });
        }

        // ---------------- запуск ----------------

        public void Play(ServerTarget server)
        {
            if (!app.CanChange) return;
            var version = app.Config.Version;
            var nick = app.Config.Username;
            if (!UsesAccount && !AccountStore.ValidNick(nick))
            {
                app.Error(I18n.T("Введіть коректний нікнейм: 3-16 символів, латиниця, цифри або _"));
                return;
            }
            if (version.Length == 0) { app.Error(I18n.T("Оберіть версію Minecraft")); return; }
            var skin = app.Config.SkinPath;
            if (skin.Length > 0 && !UsesAccount)
            {
                var problem = SkinPack.Validate(skin);
                if (problem != null) { app.Error(problem); return; }
            }
            var gameDir = app.GameDir;
            var baseVersion = app.BaseVersion;
            if (VersionCatalog.IsHeavy(baseVersion) && !heavyConfirmed)
            {
                if (!app.Confirm(I18n.T("Вимоглива версія"),
                    I18n.T("Версія {v} вимоглива: на старих або слабких комп'ютерах гра може лагати чи не запуститися. Все одно продовжити?", "v", version)))
                    return;
                heavyConfirmed = true;
            }

            var cfg = app.Config;
            // options.txt змінюється лише з дозволу гравця
            if (!cfg.AutoOptDone)
            {
                if (!File.Exists(Path.Combine(gameDir, "options.txt"))
                    && app.Confirm(I18n.T("Перший запуск"), I18n.T("Увімкнути легку графіку (Баланс)? Повернути можна в налаштуваннях.")))
                {
                    try { Optimizer.Apply(gameDir, cfg, baseVersion, "balanced"); }
                    catch (IOException e) { app.Log(e.Message); }
                    catch (UnauthorizedAccessException e) { app.Log(e.Message); }
                }
                cfg.AutoOptDone = true;
                cfg.Save();
            }
            var custom = cfg.JavaPath;
            var ram = Ram;
            LaunchIdentity identity = null;
            string java = null;
            List<string> command = null;

            app.RunExclusive((sink, cancel) =>
            {
                SyncServers(gameDir);
                try { app.Installer.Install(gameDir, version, false, custom.Length == 0, sink, cancel); }
                catch (NetworkException) when (VersionCatalog.IsInstalled(gameDir, version))
                {
                    app.Log(I18n.T("Немає інтернету: запускаю вже встановлені файли."));
                }

                var data = app.Catalog.Load(gameDir, version, false);
                java = JavaLocator.ForVersion(gameDir, data, custom);
                var info = JavaInfo.Inspect(java);
                if (custom.Length > 0)
                {
                    var major = info.Major;
                    var required = JavaLocator.RequiredMajor(data);
                    if (!JavaLocator.Compatible(major, required, data))
                        throw new InvalidOperationException(major <= 0
                            ? I18n.T("Не вдалося запустити вказану Java. Перевірте шлях або залиште поле порожнім.")
                            : I18n.T("Ця Java ({have}) не підходить: версії {v} потрібна Java {need}.", "have", major, "v", version, "need", required));
                }
                else if (Platform.IsWindows && !Platform.IsWindows10OrNewer && JavaLocator.RequiredMajor(data) > 8)
                    app.Log(I18n.T("Увага: версії {v} потрібна Java {need}; на Windows 7/8 вона може не запуститися.", "v", version, "need", JavaLocator.RequiredMajor(data)));

                // помилка оптимізації чи скіна не повинна блокувати запуск (як у 2.3)
                try
                {
                    var account = app.Accounts.Get();
                    var offline = account == null || account.Type == "offline";
                    if (offline && skin.Length > 0)
                    {
                        SkinPack.Build(skin, baseVersion, gameDir);
                        SkinPack.SetEnabled(baseVersion, gameDir, true);
                        app.Log(I18n.T("Скін підключено."));
                    }
                    else SkinPack.SetEnabled(baseVersion, gameDir, false);
                }
                catch (Exception e) { app.Log(I18n.T("Не вдалося застосувати налаштування/скін: {e}", "e", e.Message)); }

                identity = Identity.Resolve(app.Http, app.Accounts, gameDir, nick, cfg.MsClientId);
                if (info.Major <= 0) info.Major = JavaLocator.RequiredMajor(data);
                var plan = JvmOptimizer.Build(ram, cfg.JvmProfile, cfg.JvmExtra, info, Environment.ProcessorCount,
                    Optimizer.MaxAllowedRam(LauncherApp.Memory()[0], info.Is64Bit));
                foreach (var note in plan.Notes) app.Log(note);
                var jvm = plan.Args;
                // помилка з модами FPS Boost не повинна блокувати запуск
                try { jvm.AddRange(BoostMods.Prepare(gameDir, version, cfg.FpsBoostMods)); }
                catch (IOException e) { app.Log(I18n.T("Моди FPS Boost не підключено: {e}", "e", e.Message)); }
                catch (UnauthorizedAccessException e) { app.Log(I18n.T("Моди FPS Boost не підключено: {e}", "e", e.Message)); }
                command = GameCommand.Build(gameDir, version, app.Catalog, new LaunchOptions
                {
                    Identity = identity,
                    JavaPath = java,
                    Jvm = jvm,
                    Server = server,
                });
            }, () => Start(command, gameDir, version, identity, server));
        }

        void SyncServers(string gameDir)
        {
            if (app.Config.ServersSynced) return;
            foreach (var s in Servers.Load(gameDir).Where(s => s.Edition == "java"))
                GameServerList.Add(gameDir, s.Name, s.Host, s.Port);
            app.Config.ServersSynced = true;
            app.Config.Save();
        }

        void Start(List<string> command, string gameDir, string version, LaunchIdentity identity, ServerTarget server)
        {
            RaiseAll(); // перший запуск міг змінити налаштування
            var closeAfter = CloseOnLaunch && !app.Friends.Enabled;
            app.Log(I18n.T("Старт гри як {name}", "name", identity.Username));
            app.GameRunning = true;
            app.SetStatus(I18n.T("Гра запущена"), "busy");
            app.Game.Start(version, server);
            if (app.Presence != null) app.Presence.Wake();
            var info = GameCommand.StartInfo(command, gameDir, !closeAfter);
            try
            {
                Starter(info, HighPriority, line =>
                {
                    app.Log(line);
                    if (app.Game.Feed(line) && app.Presence != null) app.Presence.Wake();
                }, closeAfter ? (Action<int>)null : code => app.Ui.Post(() => Exited(code)));
            }
            catch (Win32Exception e)
            {
                app.Log(e.Message);
                Exited(null);
                app.Error(I18n.T("Java не знайдено. Встановіть Java або вкажіть шлях до неї на вкладці «Головна»."));
                return;
            }
            if (closeAfter) app.Ui.Close();
        }

        void Exited(int? code)
        {
            app.GameRunning = false;
            app.Game.Stop();
            if (app.Presence != null) app.Presence.Wake();
            UpdateStatus();
            Filter();
            if (code == null) return;
            app.Log(I18n.T("Гру закрито (код {code}).", "code", code));
            if (code != 0) app.Error(I18n.T("Гра завершилась з кодом {code}. Деталі дивіться в журналі.", "code", code));
        }

        /// <summary>Звичайний видимий процес гри; exited == null - лаунчер закривається й вивід не читає.</summary>
        static void StartProcess(ProcessStartInfo info, bool highPriority, Action<string> line, Action<int> exited)
        {
            var process = new Process { StartInfo = info };
            DataReceivedEventHandler read = (s, e) => { if (e.Data != null) line(e.Data); };
            if (info.RedirectStandardOutput)
            {
                process.OutputDataReceived += read;
                process.ErrorDataReceived += read;
            }
            process.Start();
            if (highPriority)
            {
                try { process.PriorityClass = ProcessPriorityClass.High; }
                catch (Exception e) { line(e.Message); }
            }
            if (info.RedirectStandardOutput)
            {
                process.BeginOutputReadLine();
                process.BeginErrorReadLine();
            }
            if (exited != null)
                new Thread(() => { process.WaitForExit(); exited(process.ExitCode); }) { IsBackground = true }.Start();
        }
    }
}
