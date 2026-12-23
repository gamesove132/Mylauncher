using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MyLauncher.Downloads;

namespace MyLauncher.Core
{
    public class UpdateInfo
    {
        public string Version, PageUrl, AssetUrl, ShaUrl, AssetName;
    }

    /// <summary>Перевірка нових релізів на GitHub. Інсталятор запускається лише після звірки SHA-256.</summary>
    public class Updater
    {
        readonly IHttp http;
        readonly string repo;
        public Updater(IHttp http, string repo) { this.http = http; this.repo = (repo ?? "").Trim(); }

        public bool Configured { get { return repo.Contains("/"); } }

        public UpdateInfo Check(string currentVersion, string assetName)
        {
            if (!Configured) return null;
            var r = http.Get("https://api.github.com/repos/" + repo + "/releases/latest", 20);
            if (r.Status == 404) return null;
            if (!r.Ok) throw new NetworkException("HTTP " + r.Status);
            var release = Json.ParseObject(r.Text);
            var tag = release.Str("tag_name").TrimStart('v', 'V');
            if (tag.Length == 0 || Versioning.Compare(tag, currentVersion) <= 0) return null;
            var assets = release.Objs("assets").ToList();
            Func<string, string> url = name => assets.Where(a => a.Str("name") == name).Select(a => a.Str("browser_download_url")).FirstOrDefault();
            // реліз щойно створено, а GitHub Actions ще не додав файли - пропонувати нема чого
            if (url(assetName) == null || url(assetName + ".sha256") == null) return null;
            return new UpdateInfo { Version = tag, PageUrl = release.Str("html_url"), AssetName = assetName, AssetUrl = url(assetName), ShaUrl = url(assetName + ".sha256") };
        }

        public string Download(UpdateInfo update, string folder)
        {
            if (update.AssetUrl == null || update.ShaUrl == null) throw new IOException("release has no verified installer");
            var expected = http.GetText(update.ShaUrl).Trim().Split(' ')[0];
            var data = http.GetBytes(update.AssetUrl, 900);
            if (!string.Equals(Files.Sha256(data), expected, StringComparison.OrdinalIgnoreCase)) throw new IOException("SHA-256 mismatch");
            var path = Path.Combine(folder, update.AssetName);
            Files.WriteAtomic(path, data);
            return path;
        }
    }
}
