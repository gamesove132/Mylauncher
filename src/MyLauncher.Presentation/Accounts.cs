using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using MyLauncher.Authentication;
using MyLauncher.Core;
using MyLauncher.Friends;
using MyLauncher.Launch;
using MyLauncher.Versions;

namespace MyLauncher.Presentation
{
    public class AccountRow
    {
        public string Key { get; set; }
        public string Text { get; set; }
        public bool Active { get; set; }
    }

    public class AccountsPage : Observable
    {
        readonly LauncherApp app;
        readonly HomePage home;
        string newNick = "", message = "";
        AccountRow selected;
        CancellationTokenSource login;

        public ObservableCollection<AccountRow> Items { get; private set; }
        public Command ActivateCommand { get; private set; }
        public Command DeleteCommand { get; private set; }
        public Command AddCommand { get; private set; }
        public Command ImportCommand { get; private set; }
        public Command MicrosoftCommand { get; private set; }
        public Command CancelLoginCommand { get; private set; }
        public Command ElyCommand { get; private set; }

        public AccountsPage(LauncherApp app, HomePage home)
        {
            this.app = app;
            this.home = home;
            Items = new ObservableCollection<AccountRow>();
            ActivateCommand = new Command(Activate);
            DeleteCommand = new Command(Delete);
            AddCommand = new Command(Add);
            ImportCommand = new Command(Import);
            MicrosoftCommand = new Command(Microsoft, () => login == null);
            CancelLoginCommand = new Command(() => { if (login != null) login.Cancel(); }, () => login != null);
            ElyCommand = new Command(Ely);
            Refresh();
        }

        public string NewNick { get { return newNick; } set { Set(ref newNick, value ?? ""); } }
        public string Message { get { return message; } set { Set(ref message, value); } }
        public AccountRow Selected { get { return selected; } set { Set(ref selected, value); } }
        public string ClientId
        {
            get { return app.Config.MsClientId; }
            set { app.Config.MsClientId = (value ?? "").Trim(); app.Config.Save(); Raise(); }
        }
        public string RedirectText { get { return "Redirect URI: " + MicrosoftAuth.Redirect; } }
        public bool LoggingIn { get { return login != null; } }

        public void Refresh()
        {
            Items.Clear();
            var active = app.Accounts.Active;
            Items.Add(new AccountRow { Key = "", Text = I18n.T("Офлайн-профіль: {name}", "name", app.Config.Username), Active = active.Length == 0 });
            foreach (var a in app.Accounts.Accounts)
                Items.Add(new AccountRow
                {
                    Key = a.Key,
                    Text = a.Name + " · " + (a.Type == "microsoft" ? "Microsoft" : a.Type == "ely" ? "Ely.by" : I18n.T("Офлайн")),
                    Active = a.Key == active
                });
        }

        void Changed()
        {
            Refresh();
            home.Raise("Username");
            home.Raise("LoginText");
            home.UpdateStatus();
        }

        void Activate()
        {
            if (Selected == null) return;
            app.Accounts.Active = Selected.Key;
            app.Accounts.Save();
            var account = app.Accounts.Get();
            if (account != null && account.Type == "offline")
            {
                app.Config.Username = account.Name;
                app.Config.Save();
            }
            Changed();
        }

        void Delete()
        {
            if (Selected == null || Selected.Key.Length == 0) return;
            var account = app.Accounts.Get(Selected.Key);
            if (account == null) return;
            var question = account.Type == "offline"
                ? I18n.T("Видалити офлайн-акаунт {name}?", "name", account.Name)
                : I18n.T("Вийти з акаунта {name}?", "name", account.Name);
            if (!app.Confirm(I18n.T("Акаунти"), question)) return;
            var key = account.Key;
            if (account.Type == "ely")
                app.Run(() =>
                {
                    // локальне видалення важливіше за відповідь сервера
                    try { new ElyBy(app.Http, app.Accounts).Logout(account); }
                    catch (Exception e) { app.Log(e.Message); }
                    return true;
                }, _ => { app.Accounts.Remove(key); Changed(); });
            else
            {
                app.Accounts.Remove(key);
                Changed();
            }
        }

        void Add()
        {
            var nick = NewNick.Trim();
            if (!AccountStore.ValidNick(nick)) { app.Error(I18n.T("Введіть коректний нікнейм: 3-16 символів, латиниця, цифри або _")); return; }
            if (!app.Accounts.AddOffline(nick, "", true)) { app.Error(I18n.T("Такий акаунт уже є: {name}", "name", nick)); return; }
            app.Config.Username = nick;
            app.Config.Save();
            NewNick = "";
            Changed();
        }

        void Import()
        {
            var files = TLauncherImport.FindFiles();
            if (files.Count == 0)
            {
                app.Info("TLauncher", I18n.T("TLauncher не знайдено. Можна вказати файл профілів вручну."));
                var picked = app.Ui.PickFile(I18n.T("Імпорт з TLauncher"), "*.json, *.properties|*.json;*.properties|*.*|*.*");
                if (picked == null) return;
                files = new List<string> { picked };
            }
            var names = files.SelectMany(TLauncherImport.ParseFile).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (names.Count == 0) { app.Info("TLauncher", I18n.T("У цьому файлі нікнеймів не знайдено.")); return; }
            var added = names.Count(n => app.Accounts.AddOffline(n, "tlauncher", false));
            Changed();
            app.Info("TLauncher", I18n.T("Знайдено нікнеймів: {found}, додано нових: {added}. Паролі та скіни TLauncher не переносяться.",
                "found", names.Count, "added", added));
        }

        void SetLogin(CancellationTokenSource value)
        {
            login = value;
            MicrosoftCommand.Refresh();
            CancelLoginCommand.Refresh();
            Raise("LoggingIn");
        }

        void Microsoft()
        {
            var clientId = ClientId;
            if (clientId.Length == 0) { app.Error(I18n.T("Спершу вкажіть Azure Client ID.")); return; }
            var cancel = new CancellationTokenSource();
            SetLogin(cancel);
            Message = I18n.T("Завершіть вхід у браузері...");
            app.Run(() => new MicrosoftAuth(app.Http, app.Accounts).Login(clientId, cancel.Token), account =>
            {
                SetLogin(null);
                LoggedIn(account);
            }, () => { SetLogin(null); Message = ""; });
        }

        void LoggedIn(Account account)
        {
            Message = I18n.T("Ви увійшли як {name}.", "name", account.Name);
            Changed();
        }

        void Ely()
        {
            var fields = new List<Field>
            {
                new Field(I18n.T("Логін або email Ely.by")),
                new Field(I18n.T("Пароль"), "", true),
                new Field(I18n.T("Код 2FA (якщо увімкнено)")),
            };
            var answer = app.Ui.Dialog("Ely.by", I18n.T("Пароль надсилається лише на Ely.by і не зберігається. Зберігається тільки токен входу в зашифрованому вигляді."),
                new[] { I18n.T("Увійти"), I18n.T("Скасувати") }, fields);
            if (answer != 0) return;
            var login_ = fields[0].Value.Trim();
            var password = fields[1].Value;
            var totp = fields[2].Value.Trim();
            fields[1].Value = "";
            app.Run(() => new ElyBy(app.Http, app.Accounts).Login(login_, password, totp), LoggedIn);
        }
    }

    public class FriendRow
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>incoming, friend, outgoing</summary>
        public string Kind { get; set; }
        public string Text { get; set; }
        public string Level { get; set; }
        public FriendData Raw { get; set; }
        public bool CanJoin { get { return Kind == "friend"; } }
        public bool CanAccept { get { return Kind == "incoming"; } }
    }

    /// <summary>Сирі дані друга з сервера, потрібні для приєднання.</summary>
    public class FriendData
    {
        public JObj Data;
    }

    public class FriendsPage : Observable
    {
        readonly LauncherApp app;
        readonly HomePage home;
        string serverUrl = "", displayName = "", friendCode = "", message = "";

        public ObservableCollection<FriendRow> Items { get; private set; }
        public Command ConnectCommand { get; private set; }
        public Command EnableCommand { get; private set; }
        public Command DisableCommand { get; private set; }
        public Command DeleteAccountCommand { get; private set; }
        public Command CopyCommand { get; private set; }
        public Command AddCommand { get; private set; }
        public Command RefreshCommand { get; private set; }
        public Command JoinCommand { get; private set; }
        public Command AcceptCommand { get; private set; }
        public Command RemoveCommand { get; private set; }

        public FriendsPage(LauncherApp app, HomePage home)
        {
            this.app = app;
            this.home = home;
            Items = new ObservableCollection<FriendRow>();
            ConnectCommand = new Command(Connect);
            EnableCommand = new Command(() => { app.Friends.EnabledFlag = true; app.Friends.Save(); Start(); });
            DisableCommand = new Command(Disable);
            DeleteAccountCommand = new Command(DeleteAccount);
            CopyCommand = new Command(() => { app.Ui.CopyText(Code); Message = I18n.T("Код скопійовано: {code}", "code", Code); });
            AddCommand = new Command(Add);
            RefreshCommand = new Command(Refresh);
            JoinCommand = new Command(p => Join((FriendRow)p));
            AcceptCommand = new Command(p => Act(() => app.Friends.Accept(((FriendRow)p).Id)));
            RemoveCommand = new Command(p => Remove((FriendRow)p));
            serverUrl = app.Friends.Server;
            displayName = app.Friends.Name.Length > 0 ? app.Friends.Name : app.Config.Username;
        }

        public bool Enabled { get { return app.Friends.Enabled; } }
        public bool Paused { get { return app.Friends.Registered && !app.Friends.Enabled; } }
        public bool NeedsSetup { get { return !app.Friends.Registered; } }
        public string Code { get { return app.Friends.Code; } }
        public bool ShareServer
        {
            get { return app.Friends.ShareServer; }
            set { app.Friends.ShareServer = value; app.Friends.Save(); Raise(); Wake(); }
        }
        public string ServerUrl { get { return serverUrl; } set { Set(ref serverUrl, value ?? ""); } }
        public string DisplayName { get { return displayName; } set { Set(ref displayName, value ?? ""); } }
        public string FriendCode { get { return friendCode; } set { Set(ref friendCode, value ?? ""); } }
        public string Message { get { return message; } set { Set(ref message, value); } }

        /// <summary>Запускає фонове оновлення статусів, якщо друзі увімкнені.</summary>
        public void Start()
        {
            Stop();
            if (app.Friends.Enabled)
            {
                var client = app.Friends;
                app.Presence = new PresenceService(client, () => app.Game.Payload(client.ShareServer), (data, error) => app.Ui.Post(() =>
                {
                    if (client != app.Friends) return;
                    if (error != null) Message = app.Explain(error);
                    else { Message = ""; Show(data); }
                }));
            }
            RaiseAll();
        }

        public void Stop()
        {
            if (app.Presence != null) app.Presence.Stop();
            app.Presence = null;
        }

        /// <summary>Під час виходу з лаунчера: повідомити друзям, що ми офлайн.</summary>
        public void Shutdown()
        {
            Stop();
            if (!app.Friends.Enabled) return;
            try { app.Friends.Offline(); }
            catch (Exception e) { app.Log(e.Message); }
        }

        void Wake() { if (app.Presence != null) app.Presence.Wake(); }

        public void Show(JObj data)
        {
            Items.Clear();
            if (data == null) return;
            var now = data.Long("now");
            foreach (var f in data.Objs("incoming"))
                Items.Add(Row(f, "incoming", f.Str("name") + "  ·  " + I18n.T("хоче додати вас у друзі"), "incoming"));
            foreach (var f in data.Objs("friends"))
            {
                string level;
                var text = FriendLogic.Describe(f, now, out level);
                Items.Add(Row(f, "friend", f.Str("name") + " · " + text, level));
            }
            foreach (var f in data.Objs("outgoing"))
                Items.Add(Row(f, "outgoing", f.Str("name") + "  ·  " + I18n.T("очікує підтвердження"), "offline"));
        }

        static FriendRow Row(JObj f, string kind, string text, string level)
        {
            return new FriendRow { Id = f.Str("id"), Name = f.Str("name"), Kind = kind, Text = text, Level = level, Raw = new FriendData { Data = f } };
        }

        void Connect()
        {
            var url = ServerUrl;
            var name = DisplayName.Trim();
            var client = app.Friends;
            app.Run(() =>
            {
                client.SetServer(url);
                client.Register(name);
                return true;
            }, _ => Start(), RaiseAll);
        }

        void Disable()
        {
            var client = app.Friends;
            Stop();
            client.EnabledFlag = false;
            client.Save();
            Items.Clear();
            RaiseAll();
            app.Spawn(() =>
            {
                try { client.Offline(); }
                catch (Exception e) { app.Log(e.Message); }
            });
        }

        void DeleteAccount()
        {
            if (!app.Confirm(I18n.T("Друзі"), I18n.T("Видалити акаунт друзів? Список друзів на сервері буде втрачено."))) return;
            var client = app.Friends;
            Stop();
            app.Run(() => { client.DeleteAccount(); return true; }, _ => { Items.Clear(); RaiseAll(); });
        }

        void Add()
        {
            var code = FriendCode.Trim();
            if (code.Length == 0) { app.Error(I18n.T("Введіть код друга.")); return; }
            app.Run(() => app.Friends.SendRequest(code), r =>
            {
                Message = r.Str("result") == "friends"
                    ? I18n.T("Тепер ви друзі: {name}", "name", r.Str("name"))
                    : I18n.T("Запит надіслано: {name}. Друг має ввести ваш код або прийняти запит.", "name", r.Str("name"));
                FriendCode = "";
                Wake();
            });
        }

        void Act(Action action)
        {
            app.Run(() => { action(); return true; }, _ => Refresh());
        }

        void Refresh()
        {
            if (!app.Friends.Enabled) return;
            app.Run(() => app.Friends.Overview(), Show);
        }

        void Remove(FriendRow row)
        {
            if (!app.Confirm(I18n.T("Друзі"), I18n.T("Видалити {name} зі списку?", "name", row.Name))) return;
            Act(() => { if (row.Kind == "friend") app.Friends.Remove(row.Id); else app.Friends.Decline(row.Id); });
        }

        public void Join(FriendRow row)
        {
            if (row == null || row.Kind != "friend") return;
            var f = row.Raw.Data;
            var title = I18n.T("Друзі");
            if (!f.Bool("online") || f.Str("where") != "server")
            {
                app.Info(title, I18n.T("Друг зараз не на сервері. Приєднатися можна лише до серверів: до одиночних світів підключитися неможливо."));
                return;
            }
            var address = f.Str("server");
            if (address.Length == 0) { app.Info(title, I18n.T("Друг приховав адресу свого сервера.")); return; }
            ServerTarget target;
            try { target = Servers.ParseAddress(address, "java"); }
            catch (FormatException) { app.Error(I18n.T("Адреса сервера друга некоректна: {server}", "server", address)); return; }
            if (!app.CanChange) { app.Info(title, I18n.T("Дочекайтесь завершення поточної операції.")); return; }
            var version = f.Str("version");
            var choice = FriendLogic.ResolveVersion(version, home.AllVersions, VersionCatalog.Installed(app.GameDir));
            if (choice == null || choice.Version == null) { app.Error(I18n.T("Версію друга ({version}) не знайдено в списку версій.", "version", version)); return; }
            var text = I18n.T("Приєднатися до {name}?\nСервер: {server}\nЛаунчер змінить версію на {version} і запустить гру.",
                "name", row.Name, "server", address, "version", choice.Version);
            if (!choice.Exact) text += "\n" + I18n.T("Друг грає зі збіркою {version}: моди з неї потрібно встановити самому.", "version", version);
            if (!app.Confirm(title, text)) return;
            home.Version = choice.Version;
            home.Play(target);
        }
    }
}
