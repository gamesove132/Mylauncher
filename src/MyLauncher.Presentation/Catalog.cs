using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using MyLauncher.Catalog;
using MyLauncher.Core;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class CatalogRow
    {
        public CatalogItem Item { get; set; }
        public string Title { get { return Item.Title; } }
        public string Letter { get { return Item.Title.Length > 0 ? Item.Title.Substring(0, 1).ToUpperInvariant() : "?"; } }
        public string Summary { get { return Item.Summary; } }
        public string IconUrl { get { return Item.IconUrl; } }
        public string Info { get; set; }
    }

    public abstract class CatalogPage : Observable
    {
        readonly LauncherApp app;
        readonly MainViewModel main;
        readonly ProjectKind kind;
        CancellationTokenSource search, details;
        CatalogFilter shown;
        SearchQuery query;
        bool opened, loading, more;
        string text = "", version = "", loader = "", category = "", sort = "relevance", message = "", description = "", compatibility = "", lastProfile;
        CatalogRow selected;

        public LauncherApp App { get { return app; } }
        public Command CancelCommand { get; private set; }
        public ObservableCollection<CatalogRow> Items { get; private set; }
        public ObservableCollection<string> Screenshots { get; private set; }
        public List<Choice> Loaders { get; private set; }
        public List<Choice> CategoryList { get; private set; }
        public List<Choice> Sorts { get; private set; }
        public Command SearchCommand { get; private set; }
        public Command MoreCommand { get; private set; }
        public Command InstallCommand { get; private set; }
        public Command OpenPageCommand { get; private set; }
        public Command ScreenshotCommand { get; private set; }
        public Command SettingsCommand { get; private set; }

        protected CatalogPage(LauncherApp app, MainViewModel main, ProjectKind kind)
        {
            this.app = app;
            this.main = main;
            this.kind = kind;
            Items = new ObservableCollection<CatalogRow>();
            Screenshots = new ObservableCollection<string>();
            Loaders = new List<Choice> { new Choice("", I18n.T("Будь-який")), new Choice("fabric", "Fabric"), new Choice("forge", "Forge"), new Choice("neoforge", "NeoForge"), new Choice("quilt", "Quilt") };
            CategoryList = new[] { new Choice("", I18n.T("Усі категорії")) }
                .Concat((IsMods ? Categories.Mods : Categories.Packs).Select(c => new Choice(c.Key, I18n.T(c.Title)))).ToList();
            var sorts = new[] { "relevance|За релевантністю", "popularity|За популярністю", "downloads|За завантаженнями", "rating|За вподобаннями",
                "date|За датою виходу", "name|За назвою", "compatibility|За сумісністю" };
            Sorts = sorts.Select(s => s.Split('|')).Select(s => new Choice(s[0], I18n.T(s[1]))).ToList();
            SearchCommand = new Command(() => Search(false));
            CancelCommand = new Command(() => app.Cancel());
            MoreCommand = new Command(() => Search(true));
            InstallCommand = new Command(Install);
            OpenPageCommand = new Command(() => { if (selected != null && selected.Item.PageUrl.StartsWith("https://", StringComparison.Ordinal)) app.Ui.Open(selected.Item.PageUrl); });
            ScreenshotCommand = new Command(p => app.Ui.Open((string)p));
            SettingsCommand = new Command(() => { main.Settings.Category = "catalog"; main.Navigate("settings"); });
        }

        public bool IsMods { get { return kind == ProjectKind.Mod; } }
        public string Heading { get { return IsMods ? I18n.T("Каталог модів") : I18n.T("Каталог ресурс-паків"); } }
        public string Text { get { return text; } set { Set(ref text, value ?? ""); } }
        public string GameVersion { get { return version; } set { Set(ref version, (value ?? "").Trim()); } }
        public string Loader { get { return loader; } set { if (value != null) Set(ref loader, value); } }
        public string CategoryKey { get { return category; } set { if (value != null && Set(ref category, value) && opened) Search(false); } }
        public string Sort { get { return sort; } set { if (value != null && Set(ref sort, value) && opened) Search(false); } }
        public string Message { get { return message; } private set { Set(ref message, value); } }
        public bool IsLoading { get { return loading; } private set { Set(ref loading, value); Raise("HasMore"); } }
        public bool HasMore { get { return more && !loading; } }
        public bool HasSelection { get { return selected != null; } }
        public string SelectedTitle { get { return selected == null ? "" : selected.Title; } }
        public string SelectedInfo { get { return selected == null ? "" : selected.Info; } }
        public string Description { get { return description; } private set { Set(ref description, value); } }
        public string Compatibility { get { return compatibility; } private set { Set(ref compatibility, value); } }
        public string Folder { get { return Path.Combine(app.GameDir, IsMods ? "mods" : "resourcepacks"); } }

        /// <summary>Сторінку відкрито: фільтри підлаштовуються під обрану версію гри.</summary>
        public void Open()
        {
            var profile = app.Config.Version;
            var changed = profile != lastProfile;
            if (changed)
            {
                lastProfile = profile;
                GameVersion = app.BaseVersion;
                var k = VersionCatalog.Kind(profile);
                Loader = IsMods && Loaders.Any(l => l.Key == k) ? k : "";
            }
            if (!opened || changed) { opened = true; Search(false); }
        }

        CatalogService Service(out string note)
        {
            var list = new List<ICatalogSource>();
            note = "";
            if (app.Config.SourceEnabled(kind, "modrinth")) list.Add(new ModrinthSource(app.Http));
            if (app.Config.SourceEnabled(kind, "curseforge"))
            {
                var secret = app.Config.CurseForgeKey.Length == 0 ? null : app.Protector.Unseal(app.Config.CurseForgeKey);
                if (secret != null && secret.Str("key").Length > 0) list.Add(new CurseForgeSource(app.Http, secret.Str("key")));
                else note = I18n.T("CurseForge пропущено: додайте API-ключ у налаштуваннях каталогів.");
            }
            return new CatalogService(app.Http, list);
        }

        void Search(bool next)
        {
            if (search != null) search.Cancel();
            var cancel = search = new CancellationTokenSource();
            if (!next)
            {
                query = UkrainianQuery.Parse(text);
                if (category.Length > 0) query.Category = category;
                shown = new CatalogFilter { Kind = kind, GameVersion = version, Loader = IsMods ? loader : "", Category = category, Sort = sort };
                Items.Clear();
                Select(null);
                more = false;
            }
            else shown.Offset += ModrinthSource.Page;
            string note;
            var service = Service(out note);
            var q = query;
            var f = shown;
            // нічого не зрозуміли - не видаємо популярне за результат пошуку
            if (text.Trim().Length > 0 && q.Terms.Count == 0)
            {
                Message = I18n.T("Не зрозумів запит. Спробуйте інші слова або англійську назву.");
                IsLoading = false;
                return;
            }
            IsLoading = true;
            Message = I18n.T("Шукаю...");
            app.Spawn(() =>
            {
                SearchResult result;
                try { result = service.Search(q, f, cancel.Token); }
                catch (OperationCanceledException) { return; }
                catch (Exception e)
                {
                    app.Log(e.ToString());
                    app.Ui.Post(() => { if (cancel != search) return; IsLoading = false; Message = app.Explain(e); });
                    return;
                }
                app.Ui.Post(() => { if (cancel == search) Show(result, note, q); });
            });
        }

        void Show(SearchResult result, string note, SearchQuery q)
        {
            foreach (var item in result.Items)
            {
                if (Items.Any(r => r.Item.Source == item.Source && r.Item.Id == item.Id)) continue;
                var names = item.Also == null ? Name(item.Source) : Name(item.Source) + ", " + Name(item.Also.Source);
                Items.Add(new CatalogRow { Item = item, Info = I18n.T("{author} · завантажень: {count} · {source}", "author", item.Author, "count", item.Downloads.ToString("N0"), "source", names) });
            }
            more = result.More;
            var lines = new List<string>();
            if (note.Length > 0) lines.Add(note);
            foreach (var e in result.Errors) lines.Add(Name(e.Key) + ": " + app.Explain(e.Value));
            if (q.Unknown.Count > 0) lines.Add(I18n.T("Невідомі слова: {words}", "words", string.Join(", ", q.Unknown)));
            if (Items.Count == 0 && result.Errors.Count == 0) lines.Add(I18n.T("Нічого не знайдено. Перевірте джерела та фільтри."));
            Message = string.Join(Environment.NewLine, lines);
            IsLoading = false;
        }

        static string Name(string source) { return source == "modrinth" ? "Modrinth" : "CurseForge"; }

        public CatalogRow Selected { get { return selected; } set { if (value != selected) Select(value); } }

        void Select(CatalogRow row)
        {
            selected = row;
            if (details != null) details.Cancel();
            var cancel = details = new CancellationTokenSource();
            Screenshots.Clear();
            Description = row == null ? "" : I18n.T("Завантажую опис...");
            Compatibility = "";
            foreach (var p in new[] { "Selected", "HasSelection", "SelectedTitle", "SelectedInfo" }) Raise(p);
            if (row == null) return;
            string note;
            var service = Service(out note);
            var item = row.Item;
            var mc = version;
            var chosen = IsMods ? loader : "";
            app.Spawn(() =>
            {
                var about = new CatalogDetails();
                var lines = new List<string>();
                try
                {
                    about = service.Details(item, cancel.Token);
                    lines.Add(I18n.T("Версії гри: {versions}", "versions", string.Join(", ", item.GameVersions.AsEnumerable().Reverse().Take(8))));
                    if (IsMods && item.Loaders.Count > 0) lines.Add(I18n.T("Завантажувачі: {loaders}", "loaders", string.Join(", ", item.Loaders)));
                    if (mc.Length == 0 || IsMods && chosen.Length == 0) lines.Add(I18n.T("Щоб перевірити сумісність, задайте версію гри та завантажувач."));
                    else
                    {
                        var file = service.Latest(item, kind, mc, chosen, cancel.Token);
                        lines.Add(file == null ? I18n.T("Немає сумісної версії для {version}.", "version", (mc + " " + chosen).Trim())
                            : I18n.T("Сумісна версія: {version}", "version", file.VersionName));
                        if (file != null && IsMods && file.Requires.Count > 0)
                            lines.Add(I18n.T("Залежності: {names}", "names", string.Join(", ", service.Titles(item.Source, file.Requires, cancel.Token).Values)));
                    }
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) { app.Log(e.ToString()); lines.Add(app.Explain(e)); }
                app.Ui.Post(() =>
                {
                    if (cancel != details) return;
                    Description = about.Description;
                    Compatibility = string.Join(Environment.NewLine, lines);
                    foreach (var s in about.Screenshots) Screenshots.Add(s);
                });
            });
        }

        void Install()
        {
            if (selected == null) return;
            var item = selected.Item;
            var title = item.Title;
            var mc = version;
            var chosen = IsMods ? loader : "";
            if (mc.Length == 0 || IsMods && chosen.Length == 0) { app.Error(I18n.T("Щоб перевірити сумісність, задайте версію гри та завантажувач.")); return; }
            if (!app.CanChange) { app.Info(title, I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            var current = VersionCatalog.Kind(app.Config.Version);
            if ((mc != app.BaseVersion || IsMods && chosen != current) && !app.Confirm(title,
                    I18n.T("Обрана для запуску версія «{version}» не збігається з фільтром {filter}. Мод може не працювати або зламати запуск. Продовжити?",
                        "version", app.Config.Version, "filter", (mc + " " + chosen).Trim()))) return;
            string note;
            var service = Service(out note);
            var folder = Folder;
            app.Run(() =>
            {
                var plan = service.Plan(item, kind, mc, chosen, CancellationToken.None);
                if (plan == null) return Tuple.Create((InstallPlan)null, "");
                var ids = plan.Missing.Concat(plan.Manual.Select(m => m.ProjectId)).Concat(plan.Incompatible).Distinct().ToList();
                var names = service.Titles(item.Source, ids, CancellationToken.None);
                Func<IEnumerable<string>, string> list = x => string.Join(", ", x.Select(i => names.ContainsKey(i) ? names[i] : i));
                var text = new List<string>();
                if (plan.Files.Count > 0) text.Add(I18n.T("Буде завантажено: {names}", "names", string.Join(", ", plan.Files.Select(x => x.FileName))));
                if (plan.Manual.Count > 0) text.Add(I18n.T("Завантажте вручну з сайту (автоматично не дозволено): {names}", "names", list(plan.Manual.Select(m => m.ProjectId))));
                if (plan.Missing.Count > 0) text.Add(I18n.T("Увага: немає сумісної версії залежностей: {names}", "names", list(plan.Missing)));
                if (plan.Incompatible.Count > 0) text.Add(I18n.T("Увага: несумісно з: {names}", "names", list(plan.Incompatible)));
                return Tuple.Create(plan, string.Join(Environment.NewLine, text));
            }, found =>
            {
                var plan = found.Item1;
                if (plan == null) { app.Error(I18n.T("Немає сумісної версії для {version}.", "version", (mc + " " + chosen).Trim()), title); return; }
                if (plan.Files.Count == 0)
                {
                    if (app.Confirm(title, found.Item2 + Environment.NewLine + I18n.T("Відкрити сторінку"))) OpenPageCommand.Execute(null);
                    return;
                }
                if (!app.Confirm(title, found.Item2)) return;
                InstallReport report = null;
                app.RunExclusive((sink, cancel) =>
                {
                    sink.Status(I18n.T("Завантажую {name}...", "name", title));
                    report = service.Install(plan, kind, folder, sink, cancel);
                }, () =>
                {
                    app.SetStatus(I18n.T("Готово"));
                    var lines = I18n.T("Встановлено файлів: {count}", "count", report.Installed.Count);
                    if (report.Kept.Count > 0) lines += Environment.NewLine + I18n.T("Уже є (не змінено): {names}", "names", string.Join(", ", report.Kept));
                    app.Info(title, lines);
                });
            });
        }
    }

    public class ModCatalogPage : CatalogPage
    {
        public ModCatalogPage(LauncherApp app, MainViewModel main) : base(app, main, ProjectKind.Mod) { }
    }

    public class PackCatalogPage : CatalogPage
    {
        public PackCatalogPage(LauncherApp app, MainViewModel main) : base(app, main, ProjectKind.ResourcePack) { }
    }
}
