using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Launch;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class BoostModeItem : Observable
    {
        bool selected;
        public string Key { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class BoostModRow
    {
        public string Name { get; set; }
        public string Note { get; set; }
    }

    /// <summary>Сторінка FPS BOOST: режими графіки, набір модів і журнал дій.</summary>
    public class FpsPage : Observable
    {
        readonly LauncherApp app;
        readonly HomePage home;
        string mode;

        public List<BoostModeItem> Modes { get; private set; }
        public ObservableCollection<BoostModRow> Mods { get; private set; }
        public ObservableCollection<string> Journal { get; private set; }
        public Command SelectModeCommand { get; private set; }
        public Command OptimizeCommand { get; private set; }
        public Command InstallCommand { get; private set; }
        public Command UpdateCommand { get; private set; }
        public Command RemoveCommand { get; private set; }
        public Command RestoreCommand { get; private set; }
        public Command CancelCommand { get; private set; }

        public FpsPage(LauncherApp app, HomePage home)
        {
            this.app = app;
            this.home = home;
            Mods = new ObservableCollection<BoostModRow>();
            Journal = new ObservableCollection<string>();
            mode = Optimizer.IsBoost(app.Config.OptLevel) ? app.Config.OptLevel : "medium";
            Modes = new List<BoostModeItem>
            {
                Item("low", "LOW", "Помірна оптимізація, якість графіки зберігається."),
                Item("medium", "MEDIUM", "Менша дальність промальовування, менше частинок, без зайвих ефектів."),
                Item("extreme", "EXTREME", "Максимум безпечної оптимізації: без тіней і хмар, мінімум частинок."),
            };
            SelectModeCommand = new Command(p => Select((string)p));
            OptimizeCommand = new Command(Optimize, () => app.CanChange);
            InstallCommand = new Command(() => InstallMods(false), () => app.CanChange);
            UpdateCommand = new Command(() => InstallMods(true), () => app.CanChange && Installed().Count > 0);
            RemoveCommand = new Command(RemoveMods, () => app.CanChange && Installed().Count > 0);
            RestoreCommand = new Command(Restore, () => app.CanChange && Optimizer.HasBackup(app.GameDir));
            CancelCommand = new Command(app.Cancel);
            app.PropertyChanged += OnAppChanged;
        }

        public LauncherApp App { get { return app; } }

        public void Detach() { app.PropertyChanged -= OnAppChanged; }

        void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "CanChange") RefreshCommands();
        }

        BoostModeItem Item(string key, string title, string description)
        {
            return new BoostModeItem { Key = key, Title = title, Description = I18n.T(description), Selected = key == mode };
        }

        public string Mode { get { return mode; } }

        void Select(string key)
        {
            if (!Optimizer.IsBoost(key)) return;
            mode = key;
            foreach (var m in Modes) m.Selected = m.Key == key;
            Raise("Mode");
        }

        string Loader
        {
            get
            {
                var kind = app.Config.Version.Length == 0 ? "" : VersionCatalog.Kind(app.Config.Version);
                return BoostMods.Loaders.Contains(kind) ? kind : "";
            }
        }

        /// <summary>Для ванільної версії набір ставиться на Fabric.</summary>
        string ModLoader { get { return Loader.Length > 0 ? Loader : "fabric"; } }

        List<BoostMod> Installed()
        {
            var mc = app.BaseVersion;
            return mc.Length == 0 ? new List<BoostMod>() : BoostMods.Installed(app.GameDir, ModLoader, mc);
        }

        public string McText { get { return app.BaseVersion.Length == 0 ? I18n.T("не обрано") : app.BaseVersion; } }

        public string LoaderText
        {
            get { return Loader.Length > 0 ? LoaderInstaller.Name(Loader) : I18n.T("ванільна гра (без завантажувача)"); }
        }

        public string Note
        {
            get
            {
                if (app.Config.Version.Length == 0) return I18n.T("Спершу оберіть версію гри на вкладці «Головна».");
                if (Loader.Length == 0) return I18n.T("Під час встановлення модів лаунчер додасть Fabric для цієї версії.");
                if (Loader == "quilt") return I18n.T("Quilt: спершу шукаються збірки для Quilt, потім сумісні Fabric-збірки.");
                return I18n.T("Встановлюються лише моди, які автори позначили сумісними з цією версією та завантажувачем.");
            }
        }

        public string StateText
        {
            get
            {
                var level = app.Config.OptLevel;
                var graphics = Optimizer.HasBackup(app.GameDir) && level.Length > 0
                    ? I18n.T("Застосовано: {level} (відкат доступний)", "level", Optimizer.IsBoost(level) ? level.ToUpperInvariant() : SettingsPage.LevelName(level))
                    : I18n.T("Оптимізація не застосована");
                var count = Installed().Count;
                var mods = count == 0 ? I18n.T("Моди FPS Boost не встановлені")
                    : app.Config.FpsBoostMods ? I18n.T("Моди FPS Boost: {n}, увімкнені", "n", count)
                    : I18n.T("Моди FPS Boost: {n}, вимкнені", "n", count);
                return graphics + " · " + mods;
            }
        }

        public bool ModsEnabled
        {
            get { return app.Config.FpsBoostMods; }
            set
            {
                app.Config.FpsBoostMods = value;
                app.Config.Save();
                // вимкнення одразу прибирає копії з mods; увімкнені моди копіюються під час запуску
                if (!value && app.CanChange) BoostMods.Unsync(app.GameDir);
                Raise();
                Raise("StateText");
            }
        }

        public bool NoMods { get { return Mods.Count == 0; } }

        public void Refresh()
        {
            Mods.Clear();
            foreach (var m in Installed())
                Mods.Add(new BoostModRow { Name = m.File, Note = "FPS Boost" + (m.VersionNumber.Length > 0 ? " · " + m.VersionNumber : "") });
            foreach (var file in BoostMods.UserMods(app.GameDir))
                Mods.Add(new BoostModRow { Name = file, Note = I18n.T("ваш мод (не змінюється)") });
            RaiseAll();
            RefreshCommands();
        }

        void RefreshCommands()
        {
            OptimizeCommand.Refresh();
            InstallCommand.Refresh();
            UpdateCommand.Refresh();
            RemoveCommand.Refresh();
            RestoreCommand.Refresh();
        }

        void Write(string text)
        {
            Journal.Add("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + text);
            while (Journal.Count > 200) Journal.RemoveAt(0);
        }

        void Note_(string text)
        {
            app.Log(text);
            Write(text);
        }

        void Optimize()
        {
            var baseVersion = app.BaseVersion;
            if (baseVersion.Length == 0) { app.Error(I18n.T("Спершу оберіть версію гри на вкладці «Головна».")); return; }
            try
            {
                var lines = GameOptions.Read(app.GameDir);
                var changes = string.Join("\n", Optimizer.Options(baseVersion, mode, lines).Select(o => o.Key + " = " + o.Value));
                var ram = Optimizer.RecommendedRam(LauncherApp.Memory()[0], LauncherApp.MaxRam, Loader.Length > 0);
                if (!app.Confirm(mode.ToUpperInvariant(), I18n.T("Буде змінено в options.txt:\n{changes}\n\nJava: автоматичний профіль і пам'ять ({ram} ГБ). Оригінал options.txt зберігається, повернути все можна кнопкою «Відновити налаштування».",
                    "changes", changes, "ram", ram))) return;
                Optimizer.Apply(app.GameDir, app.Config, baseVersion, mode);
                app.Config.AutoRam = true;
                app.Config.AutoOptDone = true;
                app.Config.Save();
            }
            catch (IOException e) { app.Error(e.Message); return; }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); return; }
            catch (FormatException e) { app.Error(e.Message); return; }
            Note_(I18n.T("Застосовано режим {mode}. Зміни діють з наступного запуску гри.", "mode", mode.ToUpperInvariant()));
            home.RaiseAll();
            Refresh();
        }

        void Restore()
        {
            if (!app.Confirm(I18n.T("Відновити налаштування"), I18n.T("Повернути налаштування гри та лаунчера до стану до оптимізації? Моди FPS Boost буде вимкнено, але не видалено."))) return;
            try
            {
                if (!Optimizer.Restore(app.GameDir, app.Config)) return;
                app.Config.Save();
                BoostMods.Unsync(app.GameDir);
            }
            catch (IOException e) { app.Error(e.Message); return; }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); return; }
            catch (FormatException e) { app.Error(e.Message); return; }
            Note_(I18n.T("Налаштування гри та лаунчера повернуто до стану до оптимізації."));
            home.RaiseAll();
            Refresh();
        }

        void RemoveMods()
        {
            var mc = app.BaseVersion;
            var loader = ModLoader;
            if (!app.Confirm(I18n.T("Видалити моди FPS Boost"), I18n.T("Видалити моди, встановлені FPS Boost для {loader} {version}? Ваші власні моди не чіпаються.",
                "loader", LoaderInstaller.Name(loader), "version", mc))) return;
            try
            {
                var n = BoostMods.Remove(app.GameDir, loader, mc);
                app.Config.FpsBoostMods = false;
                app.Config.Save();
                Note_(I18n.T("Видалено модів: {n}", "n", n));
            }
            catch (IOException e) { app.Error(e.Message); }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); }
            Refresh();
        }

        class JournalSink : IProgressSink
        {
            readonly FpsPage page;
            readonly IProgressSink inner;
            public JournalSink(FpsPage page, IProgressSink inner) { this.page = page; this.inner = inner; }
            public void Status(string text) { inner.Status(text); page.app.Ui.Post(() => page.Write(text)); }
            public void Progress(double percent) { inner.Progress(percent); }
        }

        void InstallMods(bool update)
        {
            var mc = app.BaseVersion;
            if (mc.Length == 0) { app.Error(I18n.T("Спершу оберіть версію гри на вкладці «Головна».")); return; }
            var vanilla = Loader.Length == 0;
            var loader = ModLoader;
            var title = update ? I18n.T("Оновити моди") : I18n.T("Встановити моди");
            if (!update && !app.Confirm(title, vanilla
                    ? I18n.T("Лаунчер завантажить моди продуктивності з Modrinth і встановить Fabric для {version}.", "version", mc)
                    : I18n.T("Лаунчер завантажить моди продуктивності з Modrinth для {loader} {version}.", "loader", LoaderInstaller.Name(loader), "version", mc)))
                return;

            var gameDir = app.GameDir;
            var java = app.Config.JavaPath;
            BoostReport report = null;
            string installedLoader = null;
            app.RunExclusive((outer, cancel) =>
            {
                var sink = new JournalSink(this, outer);
                try
                {
                    report = BoostMods.Install(app.Http, gameDir, loader, mc, sink, cancel);
                    if (vanilla && report.Total > 0)
                        installedLoader = app.Loaders.Install(gameDir, loader, mc, java, sink, cancel);
                }
                catch (OperationCanceledException) { app.Ui.Post(() => Write(I18n.T("Операцію скасовано."))); throw; }
                catch (Exception e) { var text = app.Explain(e); app.Ui.Post(() => Write(I18n.T("Помилка") + ": " + text)); throw; }
            }, () =>
            {
                if (installedLoader != null) home.Version = installedLoader;
                if (report.Total > 0 && !update)
                {
                    app.Config.FpsBoostMods = true;
                    app.Config.Save();
                }
                foreach (var file in report.Installed) Note_(I18n.T("Встановлено: {file}", "file", file));
                foreach (var file in report.Updated) Note_(I18n.T("Оновлено: {file}", "file", file));
                foreach (var file in report.Removed) Note_(I18n.T("Прибрано зі складу набору: {file}", "file", file));
                foreach (var s in report.Skipped) Note_(I18n.T("Пропущено {mod}: {why}", "mod", s.Key, "why", s.Value));
                var summary = report.Total == 0
                    ? I18n.T("Для версії {version} не знайдено сумісних модів, нічого не змінено.", "version", mc)
                    : I18n.T("Готово: нових {a}, оновлених {b}, без змін {c}, пропущених {d}.",
                        "a", report.Installed.Count, "b", report.Updated.Count, "c", report.Kept.Count, "d", report.Skipped.Count);
                Note_(summary);
                app.SetStatus(summary, report.Total == 0 ? "warn" : "ok");
                home.Filter();
                home.RaiseAll();
                Refresh();
                app.Info(title, summary);
            }, Refresh);
        }
    }
}
