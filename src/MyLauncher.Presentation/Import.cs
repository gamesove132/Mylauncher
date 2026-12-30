using MyLauncher.Downloads;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using MyLauncher.Core;
using MyLauncher.Import;
using MyLauncher.Launch;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class StepRow : Observable
    {
        bool active;
        public string Title { get; set; }
        public bool Active { get { return active; } set { Set(ref active, value); } }
    }

    public class ProfileRow : Observable
    {
        bool selected;
        public GameProfile Profile;
        public string Name { get; set; }
        public string Version { get; set; }
        public string Loader { get; set; }
        public string LastPlayed { get; set; }
        public string Folder { get; set; }
        public string Source { get; set; }
        public bool Selected { get { return selected; } set { Set(ref selected, value); } }
    }

    public class CategoryRow : Observable
    {
        bool check;
        public string Key { get; set; }
        public string Title { get; set; }
        public string Hint { get; set; }
        public bool Available { get; set; }
        public Action Changed;
        public bool Checked
        {
            get { return check; }
            set { if (Set(ref check, value && Available) && Changed != null) Changed(); }
        }
    }

    public class SummaryRow
    {
        public string Title { get; set; }
        public string Text { get; set; }
    }

    public class ConflictRow : Observable
    {
        public ImportItem Item;
        public string Title { get; set; }
        public string Note { get; set; }
        public List<Choice> Actions { get; set; }
        public string Action
        {
            get { return Item.Action.ToString(); }
            set
            {
                if (value == null) return;
                Item.Action = (ImportAction)Enum.Parse(typeof(ImportAction), value);
                Raise();
                if (Changed != null) Changed();
            }
        }
        public Action Changed;
    }

    /// <summary>Шість кроків імпорту з TLauncher. Усе копіювання робить Importer.</summary>
    public class ImportPage : Observable
    {
        const int ShownConflicts = 200;
        readonly LauncherApp app;
        readonly HomePage home;
        int step = 1;
        bool searched;
        ProfileRow selected;
        ImportPreview preview;
        ImportReport report;
        ImportProgress progress = new ImportProgress();
        string scanning = "", searchNote = "";

        /// <summary>Тести підставляють власні папки.</summary>
        public Func<TLauncherFinder> CreateFinder = TLauncherFinder.Default;

        public List<StepRow> Steps { get; private set; }
        public ObservableCollection<ProfileRow> Profiles { get; private set; }
        public List<CategoryRow> Categories { get; private set; }
        public ObservableCollection<SummaryRow> Summary { get; private set; }
        public ObservableCollection<ConflictRow> Conflicts { get; private set; }
        public ObservableCollection<string> Problems { get; private set; }

        public Command SearchCommand { get; private set; }
        public Command BrowseCommand { get; private set; }
        public Command CancelCommand { get; private set; }
        public Command SelectCommand { get; private set; }
        public Command ContinueCommand { get; private set; }
        public Command BackCommand { get; private set; }
        public Command AllCommand { get; private set; }
        public Command PreviewCommand { get; private set; }
        public Command SkipAllCommand { get; private set; }
        public Command RenameAllCommand { get; private set; }
        public Command ImportCommand { get; private set; }
        public Command OpenFolderCommand { get; private set; }
        public Command OpenLogCommand { get; private set; }
        public Command UseVersionCommand { get; private set; }
        public Command AgainCommand { get; private set; }
        public Command CloseCommand { get; private set; }
        public Action CloseRequested;
        /// <summary>Триває операція саме цієї сторінки (чужу закриття не скасовує).</summary>
        bool working;

        public ImportPage(LauncherApp app, HomePage home)
        {
            this.app = app;
            this.home = home;
            Steps = new[] { I18n.T("Пошук"), I18n.T("Знайдено"), I18n.T("Вибір"), I18n.T("Перегляд"), I18n.T("Копіювання"), I18n.T("Готово") }
                .Select((t, i) => new StepRow { Title = (i + 1) + ". " + t, Active = i == 0 }).ToList();
            Profiles = new ObservableCollection<ProfileRow>();
            Summary = new ObservableCollection<SummaryRow>();
            Conflicts = new ObservableCollection<ConflictRow>();
            Problems = new ObservableCollection<string>();
            Categories = new List<CategoryRow>
            {
                Category("saves", I18n.T("Світи"), "saves"),
                Category("screenshots", I18n.T("Знімки екрана"), "screenshots"),
                Category("mods", I18n.T("Моди"), "mods"),
                Category("resourcepacks", I18n.T("Ресурспаки"), "resourcepacks"),
                Category("shaderpacks", I18n.T("Шейдери"), "shaderpacks"),
                Category("config", I18n.T("Налаштування модів"), "config"),
                Category("options", I18n.T("Налаштування гри та графіки"), "options.txt"),
                Category("other", I18n.T("Інше"), "servers.dat, hotbar.nbt, schematics, XaeroWaypoints, journeymap"),
            };
            SearchCommand = new Command(Search, () => app.CanChange);
            BrowseCommand = new Command(Browse, () => app.CanChange);
            CancelCommand = new Command(app.Cancel);
            SelectCommand = new Command(p => Select(p as ProfileRow));
            ContinueCommand = new Command(Continue, () => selected != null && app.CanChange);
            BackCommand = new Command(() => GoTo(step == 4 ? 3 : 2), () => app.CanChange && (step == 3 || step == 4));
            AllCommand = new Command(() => { foreach (var c in Categories) c.Checked = true; });
            PreviewCommand = new Command(BuildPreview, () => app.CanChange && Categories.Any(c => c.Checked));
            SkipAllCommand = new Command(() => SetAll(false), () => app.CanChange);
            RenameAllCommand = new Command(() => SetAll(true), () => app.CanChange);
            ImportCommand = new Command(Start, () => app.CanChange && CopyCount > 0);
            OpenFolderCommand = new Command(() => app.Ui.Open(app.GameDir));
            OpenLogCommand = new Command(() => app.Ui.Open(report.LogFile), () => report != null && report.LogFile.Length > 0);
            UseVersionCommand = new Command(UseVersion, () => app.CanChange && MatchingVersion() != null);
            AgainCommand = new Command(() => GoTo(2), () => app.CanChange);
            CloseCommand = new Command(Close);
            app.PropertyChanged += OnAppChanged;
        }

        /// <summary>Закриває перенесення даних: пошук і перегляд скасовуються, про копіювання запитуємо.</summary>
        void Close()
        {
            if (working && app.IsBusy)
            {
                if (step == 5)
                {
                    var answer = app.Ui.Dialog(I18n.T("Імпорт"), I18n.T("Копіювання ще триває."),
                        new[] { I18n.T("Продовжити у фоні"), I18n.T("Скасувати копіювання") }, null);
                    if (answer < 0) return;
                    if (answer == 1) app.Cancel();
                }
                else
                {
                    if (step <= 1) searched = false; // наступне відкриття почне пошук заново
                    app.Cancel();
                }
            }
            if (CloseRequested != null) CloseRequested();
        }

        CategoryRow Category(string key, string title, string hint)
        {
            return new CategoryRow { Key = key, Title = title, Hint = hint, Changed = () => Refresh() };
        }

        public LauncherApp App { get { return app; } }
        public void Detach() { app.PropertyChanged -= OnAppChanged; }

        void OnAppChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "CanChange") { Raise("Searching"); Refresh(); }
        }

        void Refresh()
        {
            foreach (var c in new[] { SearchCommand, BrowseCommand, ContinueCommand, BackCommand, PreviewCommand, SkipAllCommand,
                RenameAllCommand, ImportCommand, OpenLogCommand, UseVersionCommand, AgainCommand }) c.Refresh();
        }

        public int Step { get { return step; } }
        public bool IsSearchStep { get { return step == 1; } }
        public bool IsDetectedStep { get { return step == 2; } }
        public bool IsSelectStep { get { return step == 3; } }
        public bool IsPreviewStep { get { return step == 4; } }
        public bool IsImportStep { get { return step == 5; } }
        public bool IsCompletedStep { get { return step == 6; } }

        void GoTo(int next)
        {
            step = next;
            for (int i = 0; i < Steps.Count; i++) Steps[i].Active = i == next - 1;
            RaiseAll();
            Refresh();
        }

        /// <summary>Для самоперевірки вікна: зразкові рядки та потрібний крок, без пошуку й копіювання.</summary>
        public void ShowSample(int sample)
        {
            if (Profiles.Count == 0)
            {
                Fill(new List<GameProfile> { new GameProfile { Name = ".minecraft", Folder = "C:\\.minecraft", Version = "1.21.1", Loader = "fabric" } });
                Summary.Add(new SummaryRow { Title = "saves", Text = "1" });
                Conflicts.Add(new ConflictRow
                {
                    Item = new ImportItem { Relative = "saves/World", State = ImportState.Conflict }, Title = "saves/World", Note = "-",
                    Actions = new List<Choice> { new Choice("Copy", "-") },
                });
                Problems.Add("sample.exe");
            }
            GoTo(sample);
        }

        // ---------------- кроки 1 та 2 ----------------

        /// <summary>Відкриття сторінки: перший раз одразу шукаємо.</summary>
        public void Open()
        {
            if (!searched && app.CanChange) Search();
            else Refresh();
        }

        public string Scanning { get { return scanning; } }
        public string SearchNote { get { return searchNote; } }
        public bool Searching { get { return step == 1 && app.IsBusy; } }
        public bool NoProfiles { get { return Profiles.Count == 0; } }

        TLauncherFinder Finder()
        {
            var finder = CreateFinder();
            finder.Exclude = app.GameDir;
            finder.Scanning = path => app.Ui.Post(() => { scanning = path; Raise("Scanning"); });
            return finder;
        }

        void Search()
        {
            searched = true;
            Scan(finder => finder.Find, null);
        }

        void Browse()
        {
            var folder = app.Ui.PickFolder(I18n.T("Оберіть папку TLauncher або .minecraft"));
            if (folder == null) return;
            searched = true;
            Scan(finder => (cancel => finder.FindIn(folder, cancel)), folder);
        }

        void Scan(Func<TLauncherFinder, Func<System.Threading.CancellationToken, List<GameProfile>>> search, string folder)
        {
            List<GameProfile> found = null;
            var truncated = false;
            var cancelled = false;
            searchNote = "";
            GoTo(1);
            Exclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Шукаю TLauncher..."));
                var finder = Finder();
                try { found = search(finder)(cancel); }
                catch (OperationCanceledException) { cancelled = true; }
                truncated = finder.Truncated;
            }, () =>
            {
                scanning = "";
                if (cancelled)
                {
                    searchNote = I18n.T("Пошук скасовано.");
                    app.SetStatus(searchNote, "warn");
                    GoTo(1);
                    return;
                }
                Fill(found);
                if (found.Count == 0)
                {
                    searchNote = folder == null
                        ? I18n.T("TLauncher не знайдено. Виберіть папку вручну.")
                        : I18n.T("У цій папці немає даних гри: {path}", "path", folder);
                    app.SetStatus(searchNote, "warn");
                    GoTo(1);
                    return;
                }
                searchNote = truncated ? I18n.T("Пошук на дисках зупинено за обмеженням часу. Якщо чогось бракує, виберіть папку вручну.") : "";
                app.SetStatus(I18n.T("Знайдено профілів: {n}", "n", found.Count));
                GoTo(2);
            });
            Raise("Searching");
        }

        void Fill(List<GameProfile> found)
        {
            Profiles.Clear();
            selected = null;
            foreach (var p in found)
                Profiles.Add(new ProfileRow
                {
                    Profile = p, Name = p.Name, Folder = p.Folder,
                    Version = p.Version.Length > 0 ? p.Version : I18n.T("Невідомо"),
                    Loader = LoaderName(p.Loader),
                    LastPlayed = p.LastPlayed == null ? I18n.T("Невідомо") : p.LastPlayed.Value.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture),
                    Source = p.FromTLauncher ? "TLauncher" : "Minecraft",
                });
        }

        static string LoaderName(string loader)
        {
            if (loader.Length == 0) return I18n.T("Невідомо");
            if (loader == "vanilla") return I18n.T("ванільна гра (без завантажувача)");
            return loader == "optifine" ? "OptiFine" : LoaderInstaller.Name(loader);
        }

        void Select(ProfileRow row)
        {
            if (row == null) return;
            selected = row;
            foreach (var p in Profiles) p.Selected = p == row;
            Refresh();
        }

        public string SelectedText
        {
            get { return selected == null ? I18n.T("Оберіть профіль, з якого копіювати.") : selected.Name + " · " + selected.Folder; }
        }

        void Continue()
        {
            if (selected == null) return;
            foreach (var category in Categories)
            {
                category.Available = HasData(selected.Profile.Folder, category.Key);
                category.Checked = false;
                category.Checked = category.Available && (category.Key == "saves" || category.Key == "screenshots");
                category.Raise("Available");
            }
            GoTo(3);
        }

        static bool HasData(string folder, string category)
        {
            try
            {
                if (category == "options") return File.Exists(Path.Combine(folder, "options.txt"));
                var names = category == "other" ? new[] { "schematics", "XaeroWaypoints", "XaeroWorldMap", "journeymap" } : new[] { category };
                if (category == "other" && (File.Exists(Path.Combine(folder, "servers.dat")) || File.Exists(Path.Combine(folder, "hotbar.nbt")))) return true;
                return names.Any(n => Directory.Exists(Path.Combine(folder, n)) && Directory.EnumerateFileSystemEntries(Path.Combine(folder, n)).Any());
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        // ---------------- крок 4 ----------------

        void BuildPreview()
        {
            var source = selected.Profile.Folder;
            var root = selected.Profile.Root;
            var target = app.GameDir;
            var keys = Categories.Where(c => c.Checked).Select(c => c.Key).ToList();
            ImportPreview result = null;
            var cancelled = false;
            Exclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Порівнюю файли..."));
                Importer.CheckFolders(root, target);
                // копії модів FPS Boost у mods - не файли користувача
                if (keys.Contains("mods")) BoostMods.Unsync(target);
                try { result = Importer.Preview(source, target, keys, t => app.Ui.Post(() => { scanning = t; Raise("Scanning"); }), cancel); }
                catch (OperationCanceledException) { cancelled = true; }
            }, () =>
            {
                scanning = "";
                if (cancelled) { app.SetStatus(I18n.T("Операцію скасовано."), "warn"); GoTo(3); return; }
                preview = result;
                FillPreview();
                app.SetStatus(I18n.T("Перевірте список і натисніть «Копіювати»."));
                GoTo(4);
            });
        }

        void FillPreview()
        {
            Summary.Clear();
            foreach (var category in Categories.Where(c => c.Checked))
            {
                var items = preview.Items.Where(i => i.Category == category.Key).ToList();
                Summary.Add(new SummaryRow
                {
                    Title = category.Title,
                    Text = I18n.T("файлів: {files} · {size} · нових: {new}, однакових: {same}, конфліктів: {conflicts}",
                        "files", items.Sum(i => i.Files.Count), "size", Files.Human(items.Sum(i => i.Size)),
                        "new", items.Count(i => i.State == ImportState.New), "same", items.Count(i => i.State == ImportState.Duplicate),
                        "conflicts", items.Count(i => i.State == ImportState.Conflict)),
                });
            }
            Conflicts.Clear();
            foreach (var item in preview.Items.Where(i => i.State == ImportState.Conflict).Take(ShownConflicts))
            {
                var actions = new List<Choice> { new Choice("Skip", I18n.T("Пропустити")) };
                if (item.CanRename) actions.Add(new Choice("Rename", I18n.T("Копія з новою назвою")));
                if (item.CanReplace) actions.Add(new Choice("Replace", I18n.T("Замінити (старий зберегти)")));
                Conflicts.Add(new ConflictRow
                {
                    Item = item, Title = item.Relative, Actions = actions, Changed = PreviewChanged,
                    Note = item.Reason == "same_mod" ? I18n.T("Цей мод уже є в іншій версії: дві копії не дадуть грі запуститися.")
                        : I18n.T("У MyLauncher уже є інший файл або папка з такою назвою."),
                });
            }
            Problems.Clear();
            foreach (var note in preview.Excluded.Take(100)) Problems.Add(note.Path + " - " + Reason(note.Reason));
        }

        void PreviewChanged()
        {
            Raise("TotalText");
            Refresh();
        }

        void SetAll(bool rename)
        {
            if (preview == null) return;
            foreach (var item in preview.Items.Where(i => i.State == ImportState.Conflict))
                item.Action = rename && item.CanRename ? ImportAction.Rename : ImportAction.Skip;
            foreach (var row in Conflicts) row.Raise("Action");
            PreviewChanged();
        }

        IEnumerable<ImportItem> ToCopy
        {
            get { return preview == null ? Enumerable.Empty<ImportItem>() : preview.Items.Where(i => i.State != ImportState.Duplicate && i.Action != ImportAction.Skip); }
        }

        int CopyCount { get { return ToCopy.Sum(i => i.Files.Count); } }

        public string TotalText
        {
            get
            {
                return CopyCount == 0 ? I18n.T("Копіювати нічого: усе вже є або пропущено.")
                    : I18n.T("Буде скопійовано файлів: {files}, обсяг {size}.", "files", CopyCount, "size", Files.Human(ToCopy.Sum(i => i.Size)));
            }
        }

        public bool HasConflicts { get { return Conflicts.Count > 0; } }
        public bool HasProblems { get { return Problems.Count > 0; } }

        public string MoreConflictsText
        {
            get
            {
                var hidden = preview == null ? 0 : preview.Items.Count(i => i.State == ImportState.Conflict) - Conflicts.Count;
                return hidden > 0 ? I18n.T("Ще конфліктів: {n}. Для них діють кнопки «усі».", "n", hidden) : "";
            }
        }

        public string Warning
        {
            get
            {
                var text = I18n.T("Закрийте Minecraft і TLauncher, щоб світи скопіювалися цілими.");
                if (selected != null && Categories.Any(c => c.Key == "mods" && c.Checked))
                    text += "\n" + I18n.T("Папка mods у MyLauncher спільна для всіх версій: запускайте ці моди з {version} ({loader}).",
                        "version", selected.Version, "loader", selected.Loader);
                return text;
            }
        }

        static string Reason(string code)
        {
            switch (code)
            {
                case "executable": return I18n.T("виконуваний файл, не копіюється");
                case "credentials": return I18n.T("може містити паролі чи токени, не копіюється");
                case "link": return I18n.T("посилання на іншу папку, пропущено");
                case "access": return I18n.T("немає доступу");
                case "same": return I18n.T("це та сама папка, що й у MyLauncher");
                default: return code;
            }
        }

        // ---------------- кроки 5 та 6 ----------------

        void Start()
        {
            var plan = preview;
            progress = new ImportProgress { TotalFiles = CopyCount };
            report = null;
            GoTo(5);
            ImportReport result = null;
            Exclusive((sink, cancel) =>
            {
                sink.Status(I18n.T("Копіюю файли..."));
                result = Importer.Run(plan, p =>
                {
                    sink.Progress(p.TotalBytes > 0 ? p.DoneBytes * 100.0 / p.TotalBytes : 0);
                    app.Ui.Post(() => { progress = p; RaiseProgress(); });
                }, cancel);
            }, () =>
            {
                report = result;
                preview = null; // повторний запуск того самого плану не потрібен
                Problems.Clear();
                foreach (var n in report.Failed.Take(100)) Problems.Add(n.Path + " - " + Reason(n.Reason));
                foreach (var name in report.Incomplete) Problems.Add(I18n.T("Неповна копія: {name}", "name", name));
                foreach (var n in report.Excluded.Take(100)) Problems.Add(n.Path + " - " + Reason(n.Reason));
                app.Log("TLauncher import: " + ResultText.Replace("\n", " ") + " " + report.LogFile);
                app.SetStatus(ResultTitle, report.Cancelled || report.Failed.Count > 0 ? "warn" : "ok");
                home.RaiseAll();
                GoTo(6);
            }, () => GoTo(4));
        }

        /// <summary>Тривала операція цієї сторінки: запам'ятовуємо, що скасовувати під час закриття.</summary>
        void Exclusive(Action<IProgressSink, System.Threading.CancellationToken> work, Action done, Action failed = null)
        {
            if (app.IsBusy) { app.RunExclusive(work, done, failed); return; } // покаже «зачекайте»
            working = true;
            app.RunExclusive(work, () => { working = false; done(); }, () => { working = false; if (failed != null) failed(); });
        }

        void RaiseProgress()
        {
            Raise("FilesText");
            Raise("CurrentFile");
            Raise("SpeedText");
            Raise("EtaText");
            Raise("IssuesText");
        }

        public string FilesText { get { return I18n.T("Файлів: {done} з {total}", "done", progress.DoneFiles, "total", progress.TotalFiles); } }
        public string CurrentFile { get { return progress.Current; } }
        public string SpeedText { get { return I18n.T("Швидкість: {speed}/с", "speed", Files.Human(progress.BytesPerSecond)); } }
        public string IssuesText { get { return I18n.T("Помилок: {errors}, пропущено: {skipped}", "errors", progress.Errors, "skipped", progress.Skipped); } }

        public string EtaText
        {
            get
            {
                if (progress.SecondsLeft == null) return I18n.T("Залишилось: обчислюю...");
                var left = TimeSpan.FromSeconds(Math.Ceiling(Math.Min(progress.SecondsLeft.Value, 359999)));
                return I18n.T("Залишилось приблизно {time}", "time", left.ToString(left.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss"));
            }
        }

        public string ResultTitle
        {
            get
            {
                if (report == null) return "";
                if (report.Cancelled) return I18n.T("Імпорт скасовано");
                return report.Failed.Count > 0 || report.Incomplete.Count > 0 ? I18n.T("Імпорт завершено з помилками") : I18n.T("Імпорт завершено");
            }
        }

        public string ResultText
        {
            get
            {
                if (report == null) return "";
                return I18n.T("Скопійовано файлів: {files} ({size})\nПід новою назвою: {renamed}\nОднакових, уже були: {same}\nКонфліктів пропущено: {conflicts}\nНе скопійовано з міркувань безпеки: {excluded}\nПомилок: {errors}",
                    "files", report.Copied, "size", Files.Human(report.Bytes), "renamed", report.Renamed, "same", report.Duplicates,
                    "conflicts", report.SkippedConflicts, "excluded", report.Excluded.Count, "errors", report.Failed.Count);
            }
        }

        string MatchingVersion()
        {
            if (selected == null || selected.Profile.Version.Length == 0) return null;
            var wanted = selected.Profile.Loader;
            return VersionCatalog.Installed(app.GameDir).FirstOrDefault(id =>
                VersionCatalog.BaseVersion(id, app.GameDir) == selected.Profile.Version &&
                (VersionCatalog.Loaders.Contains(wanted) ? VersionCatalog.Kind(id) == wanted : !VersionCatalog.Loaders.Contains(VersionCatalog.Kind(id))));
        }

        public string VersionHint
        {
            get
            {
                if (selected == null || selected.Profile.Version.Length == 0) return I18n.T("Оберіть на «Головній» ту версію гри, якою ви грали.");
                return I18n.T("Профіль використовував {version}, {loader}. Оберіть цю версію на «Головній».", "version", selected.Version, "loader", selected.Loader);
            }
        }

        public bool HasMatchingVersion { get { return MatchingVersion() != null; } }

        void UseVersion()
        {
            var id = MatchingVersion();
            if (id == null) return;
            home.Version = id;
            app.SetStatus(I18n.T("Обрано версію {version}.", "version", id));
        }
    }
}
