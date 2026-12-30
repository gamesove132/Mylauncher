using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MyLauncher.Versions;
using MyLauncher.Catalog;
using MyLauncher.Core;
using MyLauncher.Launch;
using MyLauncher.Settings;

namespace MyLauncher.Presentation
{
    public class SettingsPage : Observable
    {
        readonly LauncherApp app;
        readonly HomePage home;
        readonly MainViewModel main;

        public Command OptimizeCommand { get; private set; }
        public Command UndoCommand { get; private set; }
        public Command BoostCommand { get; private set; }
        public Command ChooseBackgroundCommand { get; private set; }
        public Command ResetBackgroundCommand { get; private set; }
        public Command StorageCommand { get; private set; }
        public Command ProcessesCommand { get; private set; }
        public Command BackupCommand { get; private set; }
        public Command RestoreCommand { get; private set; }
        public Command UpdateCommand { get; private set; }
        public Command DataFolderCommand { get; private set; }
        public Command CategoryCommand { get; private set; }
        public Command DetectCommand { get; private set; }
        public Command ImportCommand { get; private set; }
        public List<CategoryTab> Tabs { get; private set; }
        public List<Choice> MotionModes { get; private set; }
        string category = "look";
        public List<Choice> Languages { get; private set; }

        public SettingsPage(LauncherApp app, HomePage home, MainViewModel main)
        {
            this.app = app;
            this.home = home;
            this.main = main;
            var tabs = new[] { "look|Вигляд", "speed|Продуктивність", "data|Дані та TLauncher", "catalog|Каталоги", "updates|Оновлення" };
            Tabs = tabs.Select(t => t.Split('|')).Select(t => new CategoryTab { Key = t[0], Title = I18n.T(t[1]), Selected = t[0] == category }).ToList();
            MotionModes = new List<Choice> { new Choice("auto", I18n.T("Автоматично")), new Choice("on", I18n.T("Увімкнено")), new Choice("off", I18n.T("Вимкнено")) };
            CategoryCommand = new Command(p => Category = (string)p);
            DetectCommand = new Command(() => { main.DetectPerformance(true); Raise("MotionStatus"); main.Appearance(); });
            ImportCommand = new Command(() => main.Navigate("import"));
            Languages = I18n.Languages.Select(l => new Choice(l.Key, l.Value)).ToList();
            OptimizeCommand = new Command(p => Optimize((string)p));
            UndoCommand = new Command(Undo, () => Optimizer.HasBackup(app.GameDir));
            BoostCommand = new Command(() => main.Navigate("fps"));
            ChooseBackgroundCommand = new Command(ChooseBackground);
            ResetBackgroundCommand = new Command(() => main.CustomBackground = "");
            StorageCommand = new Command(() => main.Navigate("storage"));
            ProcessesCommand = new Command(ShowProcesses);
            BackupCommand = new Command(MakeBackup);
            RestoreCommand = new Command(RestoreBackup);
            UpdateCommand = new Command(() => main.CheckUpdates(true));
            SaveKeyCommand = new Command(() => SaveKey(KeyInput.Trim()));
            RemoveKeyCommand = new Command(() => SaveKey(""));
            main.PropertyChanged += (s, e) => { if (e.PropertyName == "UpdateStatus") Raise("UpdateStatus"); };
            DataFolderCommand = new Command(() =>
            {
                var dir = Bedrock.DataDir(app.Config.BedrockEdition);
                if (dir != null && Directory.Exists(dir)) app.Ui.Open(dir);
                else app.Info("Bedrock", I18n.T("Папку даних гри не знайдено. Запустіть гру хоча б один раз."));
            });
        }

        public bool IsJava { get { return app.Config.Edition == "java"; } }
        public bool IsBedrock { get { return !IsJava; } }
        public bool BedrockClose
        {
            get { return app.Config.BedrockClose; }
            set { app.Config.BedrockClose = value; app.Config.Save(); Raise(); }
        }
        public string CurrentVersionText { get { return I18n.T("Поточна версія: {version}", "version", app.AppVersion); } }
        public string UpdateStatus { get { return main.UpdateStatus; } }
        public bool CheckUpdatesOnStart
        {
            get { return app.Config.CheckUpdates; }
            set { app.Config.CheckUpdates = value; app.Config.Save(); Raise(); }
        }
        public string Category
        {
            get { return category; }
            set
            {
                if (value == null || !Tabs.Any(t => t.Key == value)) return;
                category = value;
                foreach (var t in Tabs) t.Selected = t.Key == value;
                RaiseAll();
            }
        }
        public bool IsLook { get { return category == "look"; } }
        public bool IsSpeed { get { return category == "speed"; } }
        public bool IsData { get { return category == "data"; } }
        public bool IsUpdates { get { return category == "updates"; } }

        // ---------------- джерела каталогів ----------------

        public bool IsCatalog { get { return category == "catalog"; } }
        public Command SaveKeyCommand { get; private set; }
        public Command RemoveKeyCommand { get; private set; }
        string keyInput = "";
        public string KeyInput { get { return keyInput; } set { Set(ref keyInput, value ?? ""); } }
        public string KeyStatus { get { return app.Config.CurseForgeKey.Length > 0 ? I18n.T("Ключ збережено (зашифрований).") : I18n.T("Ключ не задано: CurseForge не використовується."); } }
        public bool ModsModrinth { get { return Source(ProjectKind.Mod, "modrinth"); } set { Source(ProjectKind.Mod, "modrinth", value); } }
        public bool ModsCurseForge { get { return Source(ProjectKind.Mod, "curseforge"); } set { Source(ProjectKind.Mod, "curseforge", value); } }
        public bool PacksModrinth { get { return Source(ProjectKind.ResourcePack, "modrinth"); } set { Source(ProjectKind.ResourcePack, "modrinth", value); } }
        public bool PacksCurseForge { get { return Source(ProjectKind.ResourcePack, "curseforge"); } set { Source(ProjectKind.ResourcePack, "curseforge", value); } }

        bool Source(ProjectKind kind, string key) { return app.Config.SourceEnabled(kind, key); }
        void Source(ProjectKind kind, string key, bool value) { app.Config.EnableSource(kind, key, value); app.Config.Save(); }

        void SaveKey(string key)
        {
            var blob = key.Length == 0 ? "" : app.Protector.Seal(JObj.Of("key", key));
            if (key.Length > 0 && blob.Length == 0) { app.Error(I18n.T("Не вдалося зашифрувати ключ на цій системі.")); return; }
            app.Config.CurseForgeKey = blob;
            app.Config.Save();
            KeyInput = "";
            Raise("KeyStatus");
        }

        public string Motion
        {
            get { return main.Motion; }
            set { main.Motion = value; Raise(); Raise("MotionStatus"); }
        }

        public string MotionStatus
        {
            get
            {
                if (app.Config.Motion == "on") return I18n.T("Усі ефекти ввімкнено вручну.");
                if (app.Config.Motion == "off") return I18n.T("Переходи миттєві, декоративні ефекти вимкнено, розмиття полегшене.");
                var state = main.FullEffects ? I18n.T("Автоматично вибрано: повні ефекти.") : I18n.T("Автоматично вибрано: полегшений режим.");
                return state + " " + Reason(app.Config.PerfReason);
            }
        }

        static string Reason(string code)
        {
            switch (code)
            {
                case "software": return I18n.T("Причина: немає апаратного прискорення графіки.");
                case "remote": return I18n.T("Причина: віддалений робочий стіл.");
                case "cores": return I18n.T("Причина: мало ядер процесора.");
                case "ram": return I18n.T("Причина: мало оперативної пам'яті.");
                case "os32": return I18n.T("Причина: 32-бітна система.");
                case "weak": return I18n.T("Причина: скромні процесор, пам'ять або відеоадаптер.");
                case "strong": return I18n.T("Комп'ютер достатньо потужний.");
                default: return I18n.T("Причина: характеристики комп'ютера невідомі (безпечний режим).");
            }
        }

        public bool ShowImportBanner
        {
            get { return !app.Config.HideImportBanner; }
            set { app.Config.HideImportBanner = !value; app.Config.Save(); Raise(); home.Raise("ShowImportBanner"); }
        }
        public string Language { get { return app.Config.Language; } set { if (value != null && value != app.Config.Language) app.Ui.Post(() => main.SetLanguage(value)); } }

        public static string LevelName(string level)
        {
            if (Optimizer.IsBoost(level)) return level.ToUpperInvariant();
            return I18n.T(level == "boost" ? "Буст FPS" : level == "max" ? "Слабкий ПК" : level == "high" ? "Потужний ПК" : "Збалансований");
        }

        public string OptimizationState
        {
            get
            {
                return Optimizer.HasBackup(app.GameDir) && app.Config.OptLevel.Length > 0
                    ? I18n.T("Застосовано: {level} (відкат доступний)", "level", LevelName(app.Config.OptLevel))
                    : I18n.T("Оптимізація не застосована");
            }
        }

        public string MemoryText
        {
            get
            {
                var m = LauncherApp.Memory();
                return I18n.T("Вільно {free} з {total} ГБ", "free", m[1].ToString("0.0"), "total", m[0].ToString("0.0"));
            }
        }

        void OptimizationChanged()
        {
            Raise("OptimizationState");
            UndoCommand.Refresh();
            home.RaiseAll();
        }

        void Optimize(string level)
        {
            if (!app.CanChange) { app.Info(LevelName(level), I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            var baseVersion = app.BaseVersion;
            var changes = string.Join("\n", Optimizer.Options(baseVersion, level).Select(o => o.Key + " = " + o.Value));
            var profile = Optimizer.ProfileFor(level);
            var jvm = home.Profiles.First(p => p.Key == profile).Title;
            if (!app.Confirm(LevelName(level), I18n.T("Буде змінено в options.txt:\n{changes}\n\nПрофіль Java: {jvm}. Налаштування Windows не змінюються.",
                "changes", changes, "jvm", jvm))) return;
            try { Optimizer.Apply(app.GameDir, app.Config, baseVersion, level); }
            catch (IOException e) { app.Error(e.Message); return; }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); return; }
            app.Config.AutoOptDone = true;
            app.Config.Save();
            OptimizationChanged();
            app.Info(LevelName(level), I18n.T("Зміни діють з наступного запуску гри. Повернути як було можна кнопкою «Відкотити»."));
        }

        void Undo()
        {
            if (!app.CanChange) { app.Info(I18n.T("Відкотити"), I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            if (!Optimizer.Restore(app.GameDir, app.Config)) return;
            OptimizationChanged();
            app.Info(I18n.T("Відкотити"), I18n.T("Налаштування гри та лаунчера повернуто до стану до оптимізації."));
        }

        void ChooseBackground()
        {
            var file = app.Ui.PickFile(I18n.T("Обрати файл"), "PNG, JPG, BMP|*.png;*.jpg;*.jpeg;*.bmp");
            if (file == null) return;
            main.CustomBackground = file;
            app.Info(I18n.T("Вигляд і мова"), I18n.T("Фон збережено. Він використовується в темі «Рідке скло»."));
        }

        void ShowProcesses()
        {
            var list = new List<KeyValuePair<string, long>>();
            foreach (var p in Process.GetProcesses())
            {
                try { list.Add(new KeyValuePair<string, long>(p.ProcessName, p.WorkingSet64)); }
                catch (Exception e) { app.Log(e.Message); }
                finally { p.Dispose(); }
            }
            app.Info(I18n.T("Що займає пам'ять"), string.Join("\n", list.OrderByDescending(x => x.Value).Take(10)
                .Select(x => x.Key + " — " + Files.Human(x.Value))));
        }

        void MakeBackup()
        {
            try { app.Info(I18n.T("Пам'ять і копії"), I18n.T("Збережено: {path}", "path", Backup.Create(app.GameDir, app.Storage.ConfigPath))); }
            catch (IOException e) { app.Error(e.Message); }
            catch (UnauthorizedAccessException e) { app.Error(e.Message); }
        }

        void RestoreBackup()
        {
            if (!app.CanChange) { app.Info(I18n.T("Пам'ять і копії"), I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            var file = app.Ui.PickFile(I18n.T("Відновити з копії"), "ZIP|*.zip");
            if (file == null || !app.Confirm(I18n.T("Відновити з копії"), I18n.T("Замінити поточні налаштування? Лаунчер закриється."))) return;
            try { Backup.Restore(app.GameDir, app.Storage.ConfigPath, file); }
            catch (Exception e)
            {
                app.Log(e.ToString());
                app.Error(I18n.T("Не вдалося відновити: файл пошкоджений або це не копія MyLauncher."));
                return;
            }
            app.Info(I18n.T("Відновити з копії"), I18n.T("Відновлено. Відкрийте лаунчер знову."));
            app.Ui.Close();
        }
    }

    public class CategoryTab : Observable
    {
        bool selected;
        public string Key { get; set; }
        public string Title { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class FolderRow
    {
        public string Name { get; set; }
        public string Size { get; set; }
        public string Path { get; set; }
    }

    public class StoragePage : Observable
    {
        readonly LauncherApp app;
        string used = "", usage = "", progressText = "";
        double usageShare;
        bool moving;

        public ObservableCollection<FolderRow> Folders { get; private set; }
        public Command ChangeCommand { get; private set; }
        public Command CancelCommand { get; private set; }
        public Command OpenCommand { get; private set; }
        public Command OpenFolderCommand { get; private set; }

        public StoragePage(LauncherApp app)
        {
            this.app = app;
            Folders = new ObservableCollection<FolderRow>();
            ChangeCommand = new Command(Change);
            CancelCommand = new Command(app.Cancel);
            OpenCommand = new Command(() => app.Ui.Open(app.GameDir));
            OpenFolderCommand = new Command(p =>
            {
                var path = (string)p;
                if (path != null && Directory.Exists(path)) app.Ui.Open(path);
            });
        }

        public bool IsJava { get { return app.Config.Edition == "java"; } }
        public bool IsBedrock { get { return !IsJava; } }
        public string PathText { get { return IsJava ? app.GameDir : Bedrock.DataDir(app.Config.BedrockEdition) ?? "—"; } }
        public bool Unavailable { get { return IsJava && !app.Storage.IsAvailable(); } }
        public string Usage { get { return usage; } private set { Set(ref usage, value); } }
        public double UsageShare { get { return usageShare; } private set { Set(ref usageShare, value); } }
        public bool Moving { get { return moving; } private set { Set(ref moving, value); } }
        public string ProgressText { get { return progressText; } private set { Set(ref progressText, value); } }

        public void Refresh()
        {
            RaiseAll();
            if (IsBedrock) { RefreshBedrock(); return; }
            var root = app.GameDir;
            app.Run(() => Storage.FolderSizes(root), sizes =>
            {
                Folders.Clear();
                long total = sizes.Values.Sum();
                foreach (var key in Storage.KeyFolders)
                {
                    long size;
                    sizes.TryGetValue(key, out size);
                    Folders.Add(new FolderRow { Name = FolderName(key), Size = Files.Human(size), Path = Path.Combine(root, key) });
                }
                long other = total - Storage.KeyFolders.Sum(k => sizes.ContainsKey(k) ? sizes[k] : 0);
                Folders.Add(new FolderRow { Name = I18n.T("Інше (акаунти, налаштування)"), Size = Files.Human(other), Path = root });
                long free = 0, disk = 0;
                try
                {
                    var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root)));
                    free = drive.AvailableFreeSpace;
                    disk = drive.TotalSize;
                }
                catch (Exception e) { app.Log(e.Message); }
                used = Files.Human(total);
                Usage = I18n.T("Гра займає {used}. На диску вільно {free} з {total}.", "used", used, "free", Files.Human(free), "total", Files.Human(disk));
                UsageShare = disk > 0 ? Math.Min(100, total * 100.0 / disk) : 0;
            });
        }

        static string FolderName(string key)
        {
            var names = new Dictionary<string, string>
            {
                { "versions", "Версії" }, { "libraries", "Бібліотеки" }, { "assets", "Ресурси гри" }, { "mods", "Моди" },
                { "resourcepacks", "Ресурспаки" }, { "saves", "Світи" }, { "screenshots", "Скріншоти" }, { "logs", "Журнали" }, { "backups", "Копії" },
            };
            string name;
            return names.TryGetValue(key, out name) ? I18n.T(name) : key;
        }

        void RefreshBedrock()
        {
            Folders.Clear();
            var data = Bedrock.DataDir(app.Config.BedrockEdition);
            var names = new[] { "Світи", "Ресурспаки", "Behavior-паки", "Скіни" };
            for (int i = 0; i < Bedrock.SubFolders.Length; i++)
            {
                var path = data == null ? null : Path.Combine(data, Bedrock.SubFolders[i]);
                var exists = path != null && Directory.Exists(path);
                Folders.Add(new FolderRow { Name = I18n.T(names[i]), Size = exists ? "" : I18n.T("ще не створено"), Path = path });
            }
        }

        void Change()
        {
            var title = I18n.T("Сховище");
            if (!app.CanChange) { app.Info(title, I18n.T("Закрийте гру перед зміною розташування файлів.")); return; }
            var chosen = app.Ui.PickFolder(I18n.T("Змінити розташування"));
            if (chosen == null) return;
            var old = app.GameDir;
            string target;
            long need, free;
            try
            {
                target = Storage.SuggestTarget(chosen);
                need = Storage.ListFiles(old).Sum(f => f.Value);
                free = Storage.FreeSpace(target);
            }
            catch (Exception e) { app.Error(app.Explain(e)); return; }
            var answer = app.Ui.Dialog(title,
                I18n.T("Нова папка: {new}\n\nЗараз у папці гри {used}. На новому диску вільно {free}.\n\nМожна перенести всі дані (копіювання з перевіркою цілісності) або почати з чистої папки, забравши лише акаунти та налаштування.",
                    "new", target, "used", Files.Human(need), "free", Files.Human(free)),
                new[] { I18n.T("Перенести всі дані"), I18n.T("Почати з чистої папки"), I18n.T("Скасувати") }, null);
            if (answer == 0 || answer == 1) Move(old, target, answer == 0);
        }

        public void Move(string old, string target, bool all)
        {
            TransferResult result = null;
            Moving = true;
            var started = app.RunExclusive((sink, cancel) =>
            {
                result = app.Storage.Transfer(old, target, all, (stage, fraction) =>
                {
                    sink.Progress(fraction * 100);
                    var text = stage == "verify" ? I18n.T("Перевірка цілісності...") : I18n.T("Копіювання файлів...");
                    app.Ui.Post(() => ProgressText = text);
                }, cancel);
            }, () =>
            {
                Moving = false;
                ProgressText = "";
                var config = app.Config;
                config.SkinPath = Storage.Rebase(config.SkinPath, old, target);
                config.CustomBackground = Storage.Rebase(config.CustomBackground, old, target);
                config.JavaPath = Storage.Rebase(config.JavaPath, old, target);
                config.Save();
                app.Reload();
                Refresh();
                if (!all || result.Files.Count == 0) return;
                var choice = app.Ui.Dialog(I18n.T("Сховище"), I18n.T("Файли перенесено й перевірено. Залишити копію у старій папці?"),
                    new[] { I18n.T("Залишити старі файли"), I18n.T("Видалити старі файли") }, null);
                if (choice == 1)
                    app.Info(I18n.T("Сховище"), I18n.T("Видалено файлів зі старої папки: {n}", "n", app.Storage.DeleteOld(old, result.Files, target)));
            }, () =>
            {
                Moving = false;
                ProgressText = I18n.T("Старий шлях збережено, перенесені частини нової папки прибрано.");
            });
            if (!started) Moving = false;
        }
    }

    public class AboutPage
    {
        readonly LauncherApp app;
        public Command OpenCommand { get; private set; }
        public Command LogCommand { get; private set; }
        public AboutPage(LauncherApp app)
        {
            this.app = app;
            OpenCommand = new Command(() => app.Ui.Open(app.GameDir));
            LogCommand = new Command(app.Ui.ShowLog);
        }
        public string Title { get { return "MyLauncher " + app.AppVersion; } }
        public string GameDir { get { return app.GameDir; } }
        public string MemoryText
        {
            get
            {
                return I18n.T("{total} ГБ всього, грі можна віддати до {max} ГБ", "total", LauncherApp.Memory()[0].ToString("0.0"), "max", LauncherApp.MaxRam);
            }
        }
    }

    public class BedrockPage : Observable
    {
        readonly LauncherApp app;
        Dictionary<string, string> installed = new Dictionary<string, string>();
        string state = "";

        public List<Choice> Editions { get; private set; }
        public Command LaunchCommand { get; private set; }
        public Command StoreCommand { get; private set; }
        public Command XboxCommand { get; private set; }
        public Command CheckCommand { get; private set; }

        public BedrockPage(LauncherApp app)
        {
            this.app = app;
            Editions = new List<Choice> { new Choice("release", Bedrock.Title("release")), new Choice("preview", Bedrock.Title("preview")) };
            LaunchCommand = new Command(Launch, () => installed.ContainsKey(app.Config.BedrockEdition));
            StoreCommand = new Command(() => app.Ui.Open(Bedrock.StoreUrl));
            XboxCommand = new Command(() => app.Ui.Open(Bedrock.XboxUrl));
            CheckCommand = new Command(Check);
        }

        public string State { get { return state; } private set { Set(ref state, value); } }

        public string Edition
        {
            get { return app.Config.BedrockEdition; }
            set { if (value == null) return; app.Config.BedrockEdition = value; app.Config.Save(); Raise(); Update(); }
        }

        public void Check()
        {
            State = I18n.T("Перевіряю встановлення...");
            app.Run(() => Bedrock.Detect(), found =>
            {
                installed = found;
                Update();
            });
        }

        void Update()
        {
            string version;
            if (installed == null)
            {
                installed = new Dictionary<string, string>();
                State = I18n.T("Не вдалося перевірити встановлення (потрібні Windows і PowerShell).");
            }
            else if (installed.TryGetValue(app.Config.BedrockEdition, out version))
                State = I18n.T("Встановлено") + " · " + version;
            else State = I18n.T("Minecraft Bedrock не знайдено на цьому комп'ютері.");
            LaunchCommand.Refresh();
        }

        void Launch()
        {
            try { app.Ui.Open(Bedrock.Scheme(app.Config.BedrockEdition) + "://"); }
            catch (Exception e) { app.Error(e.Message); return; }
            if (app.Config.BedrockClose)
                app.Spawn(() =>
                {
                    System.Threading.Thread.Sleep(1500);
                    app.Ui.Post(app.Ui.Close);
                });
        }
    }

    public class BedrockPacksPage
    {
        readonly LauncherApp app;
        public Command ImportCommand { get; private set; }
        public Command DataCommand { get; private set; }

        public BedrockPacksPage(LauncherApp app)
        {
            this.app = app;
            ImportCommand = new Command(Import);
            DataCommand = new Command(() =>
            {
                var dir = Bedrock.DataDir(app.Config.BedrockEdition);
                if (dir != null && Directory.Exists(dir)) app.Ui.Open(dir);
                else app.Info("Bedrock", I18n.T("Папку даних гри не знайдено. Запустіть гру хоча б один раз."));
            });
        }

        void Import()
        {
            var file = app.Ui.PickFile(I18n.T("Пакунки"), ".mcpack, .mcaddon|*.mcpack;*.mcaddon");
            if (file == null) return;
            List<string> names;
            try { names = Bedrock.CheckPack(file); }
            catch (Exception e)
            {
                app.Log(e.Message);
                app.Error(I18n.T("Це не схоже на коректний .mcpack або .mcaddon."));
                return;
            }
            try { app.Ui.Open(file); }
            catch (Exception e) { app.Error(e.Message); return; }
            app.Info("Bedrock", I18n.T("Передано в Minecraft: {names}. Результат імпорту покаже гра.", "names", string.Join(", ", names)));
        }
    }
}
