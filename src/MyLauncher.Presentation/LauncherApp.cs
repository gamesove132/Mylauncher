using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Downloads;
using MyLauncher.Friends;
using MyLauncher.Import;
using MyLauncher.Java;
using MyLauncher.Launch;
using MyLauncher.Settings;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    /// <summary>Спільні служби та стан програми; сторінки звертаються одна до одної тільки через нього.</summary>
    public class LauncherApp : Observable
    {
        public readonly IUi Ui;
        public readonly IHttp Http;
        public readonly ISecretProtector Protector;
        public readonly Storage Storage;
        public Config Config { get; private set; }
        public VersionCatalog Catalog { get; private set; }
        public GameInstaller Installer { get; private set; }
        public LoaderInstaller Loaders { get; private set; }
        public AccountStore Accounts { get; private set; }
        public FriendsClient Friends { get; private set; }
        public readonly GameState Game = new GameState();
        public PresenceService Presence;
        public readonly string AppVersion = GameCommand.LauncherVersion;

        /// <summary>Запуск фонової роботи; тести підміняють на синхронний виклик.</summary>
        public Action<Action> Spawn = work => new Thread(() => work()) { IsBackground = true }.Start();

        public event Action Reloaded;
        public event Action<string> LogAdded;

        readonly List<string> log = new List<string>();
        public const int LogKeep = 5000;

        bool busy, gameRunning;
        double progress;
        string status = "", statusLevel = "ok";
        CancellationTokenSource operation;

        public LauncherApp(IUi ui, IHttp http, ISecretProtector protector, Storage storage)
        {
            Ui = ui;
            Http = http;
            Protector = protector;
            Storage = storage;
            Config = Config.Load(storage.ConfigPath);
            I18n.SetLanguage(Config.Language);
            JavaInfo.CacheFile = Path.Combine(Path.GetDirectoryName(storage.ConfigPath), "java_cache.json");
            Reload();
        }

        public string GameDir { get { return Storage.GameDir; } }
        public bool IsBusy { get { return busy; } private set { Set(ref busy, value); Raise("CanChange"); } }
        public bool GameRunning { get { return gameRunning; } set { Set(ref gameRunning, value); Raise("CanChange"); } }
        public bool CanChange { get { return !busy && !gameRunning; } }
        public double Progress { get { return progress; } set { Set(ref progress, value); } }
        public string Status { get { return status; } private set { Set(ref status, value); } }
        /// <summary>ok, warn, err або busy - колір крапки стану.</summary>
        public string StatusLevel { get { return statusLevel; } private set { Set(ref statusLevel, value); } }

        public void SetStatus(string text, string level = "ok")
        {
            Status = text;
            StatusLevel = level;
        }

        /// <summary>Перечитує все, що залежить від папки гри (старт і перенесення файлів).</summary>
        public void Reload()
        {
            Catalog = new VersionCatalog(Http);
            Installer = new GameInstaller(Http, Catalog);
            Loaders = new LoaderInstaller(Installer) { Log = Log };
            Accounts = new AccountStore(GameDir, Protector);
            Friends = new FriendsClient(GameDir, Http, Protector);
            var handler = Reloaded;
            if (handler != null) handler();
        }

        // ---------------- журнал ----------------

        public string LogPath { get { return Path.Combine(Path.Combine(GameDir, "logs"), "launcher.log"); } }

        public void Log(string line)
        {
            var stamped = "[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line;
            lock (log)
            {
                log.Add(stamped);
                if (log.Count > LogKeep) log.RemoveRange(0, log.Count - LogKeep);
                try
                {
                    Files.EnsureParent(LogPath);
                    var info = new FileInfo(LogPath);
                    if (info.Exists && info.Length > 2000000) Files.Replace(LogPath, Path.Combine(Path.GetDirectoryName(LogPath), "launcher.old.log"));
                    File.AppendAllText(LogPath, stamped + Environment.NewLine, Encoding.UTF8);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            var handler = LogAdded;
            if (handler != null) handler(stamped);
        }

        public string LogText() { lock (log) return string.Join(Environment.NewLine, log); }

        // ---------------- помилки та фонова робота ----------------

        public string Explain(Exception e)
        {
            var auth = e as AuthException;
            if (auth != null)
                switch (auth.Code)
                {
                    case "2fa": return I18n.T("Потрібен код двофакторної автентифікації.");
                    case "credentials": return I18n.T("Невірний логін, пароль або код.");
                    case "cancelled": return I18n.T("Вхід скасовано або час очікування минув.");
                    case "no_client_id": return I18n.T("Спершу вкажіть Azure Client ID.");
                    case "not_permitted": return I18n.T("Ваш Azure-застосунок ще не схвалений Mojang для Minecraft API.");
                    case "no_game": return I18n.T("На цьому акаунті нема профілю Minecraft.");
                    case "expired": return I18n.T("Сесія недійсна. Увійдіть в акаунт знову.");
                    default: return I18n.T("Помилка авторизації: {detail}", "detail", auth.Detail);
                }
            var friends = e as FriendsException;
            if (friends != null)
                switch (friends.Code)
                {
                    case "no_server": return I18n.T("Вкажіть адресу сервера статусів.");
                    case "network": return I18n.T("Немає зв'язку із сервером статусів. Перевірте адресу та інтернет.");
                    case "unauthorized": return I18n.T("Сервер не впізнав ваш акаунт. Підключіться до друзів заново.");
                    case "not_found": return I18n.T("Такого коду не знайдено.");
                    case "already": return I18n.T("Ця людина вже у ваших друзях.");
                    case "self": return I18n.T("Це ваш власний код.");
                    case "rate": return I18n.T("Забагато спроб. Спробуйте пізніше.");
                    case "limit": return I18n.T("Досягнуто ліміт друзів.");
                    case "bad_name": return I18n.T("Ім'я має містити 1-24 символи.");
                    default: return I18n.T("Помилка сервера друзів: {detail}", "detail", friends.Detail);
                }
            var import = e as ImportException;
            if (import != null)
                switch (import.Code)
                {
                    case "same": return I18n.T("Ця папка збігається з папкою гри MyLauncher або лежить у ній (чи навпаки). Імпорт неможливий.");
                    case "source": return I18n.T("Папку профілю не знайдено. Повторіть пошук.");
                    case "no_space": return I18n.T("Недостатньо місця на диску.");
                    default: return e.Message;
                }
            var storage = e as StorageException;
            if (storage != null) return StorageText(storage);
            var limit = e as RateLimitException;
            if (limit != null)
                return I18n.T("{service} тимчасово обмежив кількість запитів. Спробуйте приблизно через {n} хв.", "service", limit.Service, "n", limit.Minutes);
            if (e is NetworkException)
                return I18n.T("Немає з'єднання з інтернетом або сервери недоступні. Перевірте мережу чи антивірус/брандмауер і спробуйте ще раз.");
            if (e is OperationCanceledException) return I18n.T("Операцію скасовано.");
            return e.Message;
        }

        static string StorageText(StorageException e)
        {
            string text;
            switch (e.Code)
            {
                case "same": text = I18n.T("Це та сама папка."); break;
                case "nested": text = I18n.T("Нова папка не може бути всередині старої (і навпаки)."); break;
                case "not_empty": text = I18n.T("Папка не порожня. Оберіть порожню або нову."); break;
                case "not_writable": text = I18n.T("Немає прав на запис у цю папку."); break;
                case "no_space": text = I18n.T("Недостатньо місця на диску."); break;
                case "copy": text = I18n.T("Не вдалося скопіювати файли."); break;
                case "verify": text = I18n.T("Перевірка цілісності не пройдена: копія відрізняється від оригіналу."); break;
                case "pointer": text = I18n.T("Не вдалося зберегти нове розташування."); break;
                case "cancelled": text = I18n.T("Перенесення скасовано."); break;
                default: text = e.Message; break;
            }
            return e.Detail.Length > 0 ? text + "\n" + e.Detail : text;
        }

        public void Info(string title, string text) { Ui.Dialog(title, text, new[] { "OK" }, null); }

        public void Error(string text, string title = null)
        {
            Log(text);
            Ui.Dialog(title ?? I18n.T("Помилка"), text, new[] { "OK" }, null);
        }

        public bool Confirm(string title, string text)
        {
            return Ui.Dialog(title, text, new[] { I18n.T("Так"), I18n.T("Скасувати") }, null) == 0;
        }

        /// <summary>Фонова дія без блокування інтерфейсу; done виконується в потоці вікна лише після успіху.</summary>
        public void Run<T>(Func<T> work, Action<T> done, Action failed = null)
        {
            Spawn(() =>
            {
                T result;
                try { result = work(); }
                catch (Exception e)
                {
                    Log(e.ToString());
                    Ui.Post(() =>
                    {
                        if (failed != null) failed();
                        Error(Explain(e));
                    });
                    return;
                }
                Ui.Post(() => done(result));
            });
        }

        class Sink : IProgressSink
        {
            readonly LauncherApp app;
            public Sink(LauncherApp app) { this.app = app; }
            public void Status(string text) { app.Log(text); app.Ui.Post(() => app.SetStatus(text, "busy")); }
            public void Progress(double percent) { app.Ui.Post(() => app.Progress = percent); }
        }

        /// <summary>Одна тривала операція з прогресом (встановлення, перенесення). false - уже щось виконується.</summary>
        public bool RunExclusive(Action<IProgressSink, CancellationToken> work, Action done, Action failed = null)
        {
            if (IsBusy)
            {
                Info(I18n.T("Зачекайте"), I18n.T("Дочекайтесь завершення поточної операції."));
                return false;
            }
            IsBusy = true;
            Progress = 0;
            operation = new CancellationTokenSource();
            var token = operation.Token;
            var sink = new Sink(this);
            Spawn(() =>
            {
                Exception error = null;
                try { work(sink, token); }
                catch (Exception e) { error = e; Log(e.ToString()); }
                Ui.Post(() =>
                {
                    IsBusy = false;
                    Progress = 0;
                    if (error == null) { done(); return; }
                    if (error is AggregateException) error = ((AggregateException)error).Flatten().InnerExceptions[0];
                    SetStatus(I18n.T("Помилка"), "err");
                    if (failed != null) failed();
                    Error(Explain(error));
                });
            });
            return true;
        }

        public void Cancel() { if (operation != null) operation.Cancel(); }

        // ---------------- пам'ять ----------------

        [StructLayout(LayoutKind.Sequential)]
        class MemoryStatus
        {
            public uint Length = (uint)Marshal.SizeOf(typeof(MemoryStatus));
            public uint Load;
            public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus status);

        /// <returns>[всього, вільно] у ГБ</returns>
        public static double[] Memory()
        {
            const double gb = 1024.0 * 1024 * 1024;
            try
            {
                if (Platform.IsWindows)
                {
                    var s = new MemoryStatus();
                    if (GlobalMemoryStatusEx(s)) return new[] { s.TotalPhys / gb, s.AvailPhys / gb };
                }
                else
                {
                    var info = File.ReadAllLines("/proc/meminfo").Select(l => l.Split(new[] { ':', ' ' }, StringSplitOptions.RemoveEmptyEntries))
                        .Where(p => p.Length > 1).ToDictionary(p => p[0], p => long.Parse(p[1]));
                    return new[] { info["MemTotal"] * 1024 / gb, info["MemAvailable"] * 1024 / gb };
                }
            }
            catch (IOException) { }
            catch (KeyNotFoundException) { }
            return new[] { 8.0, 4.0 };
        }

        public static int MaxRam { get { return Optimizer.MaxAllowedRam(Memory()[0], Platform.Is64Bit); } }

        public string UpdateStateFile { get { return Path.Combine(Path.GetDirectoryName(Storage.ConfigPath), "update_state.json"); } }

        public string BaseVersion
        {
            get { return Config.Version.Length == 0 ? "" : VersionCatalog.BaseVersion(Config.Version, GameDir); }
        }
    }
}
