using MyLauncher.Downloads;
using MyLauncher.Launch;

namespace MyLauncher.Authentication
{
    public static class Identity
    {
        /// <summary>Дані для запуску активним акаунтом; без акаунта - офлайн за нікнеймом.</summary>
        public static LaunchIdentity Resolve(IHttp http, AccountStore store, string gameDir, string nickname, string clientId)
        {
            var account = store.Get();
            if (account == null) return new LaunchIdentity { Username = nickname, Uuid = AccountStore.OfflineUuid(nickname) };
            var result = new LaunchIdentity { Username = account.Name, Uuid = account.Uuid };
            if (account.Type == "ely")
            {
                var ely = new ElyBy(http, store);
                result.Token = ely.Session(account);
                result.Jvm.Add("-javaagent:" + ely.EnsureInjector(gameDir) + "=ely.by");
            }
            else if (account.Type == "microsoft")
            {
                result.Token = new MicrosoftAuth(http, store).Session(account, clientId);
                var updated = store.Get(account.Key) ?? account;
                result.Username = updated.Name;
            }
            return result;
        }
    }
}
