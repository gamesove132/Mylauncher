using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using MyLauncher.Downloads;

namespace MyLauncher.Core
{
    public class UpdateInfo
    {
        public string Version, PageUrl, AssetUrl, ShaUrl, AssetName, Digest;
        public long Size = -1;
    }

    public enum UpdateState
    {
        UpToDate,
        Available,
        /// <summary>Репозиторій доступний, але жодного релізу в ньому немає.</summary>
        NoRelease,
        /// <summary>Репозиторій не знайдено: помилка в адресі або репозиторій приватний.</summary>
        RepoNotFound,
        /// <summary>Тег останнього релізу не є номером версії (потрібно, наприклад, v3.0.0).</summary>
        BadTag,
        /// <summary>Новіший реліз є, але без інсталятора чи контрольної суми.</summary>
        MissingFiles,
    }

    public class UpdateResult
    {
        public UpdateState State;
        public UpdateInfo Info;
    }

    /// <summary>GitHub Releases API. Інсталятор приймається лише після звірки SHA-256.</summary>
    public class Updater
    {
        public const int Attempts = 3;
        readonly IHttp http;
        readonly string repo;
        /// <summary>Пауза між повторами; тести прибирають її.</summary>
        public Action<int> Wait = ms => Thread.Sleep(ms);

        public Updater(IHttp http, string repo) { this.http = http; this.repo = (repo ?? "").Trim(); }

        public bool Configured { get { return Regex.IsMatch(repo, @"^[\w.\-]+/[\w.\-]+$"); } }

        public UpdateResult Check(string currentVersion, string assetName)
        {
            if (!Configured) return new UpdateResult { State = UpdateState.NoRelease };
            var headers = new Dictionary<string, string> { { "Accept", "application/vnd.github+json" }, { "X-GitHub-Api-Version", "2022-11-28" } };
            var api = "https://api.github.com/repos/" + repo;
            var r = Request(api + "/releases/latest", headers);
            if (r.Status == 404)
            {
                // 404 буває і без релізів, і без доступу до репозиторію: розрізняємо окремим запитом
                var repository = Request(api, headers);
                if (repository.Status == 404) return new UpdateResult { State = UpdateState.RepoNotFound };
                if (!repository.Ok) throw new NetworkException("GitHub: HTTP " + repository.Status);
                return new UpdateResult { State = UpdateState.NoRelease };
            }
            if (!r.Ok) throw new NetworkException("GitHub: HTTP " + r.Status);

            var release = Json.ParseObject(r.Text);
            var tag = release.Str("tag_name").Trim().TrimStart('v', 'V');
            if (release.Bool("draft") || release.Bool("prerelease")) return new UpdateResult { State = UpdateState.UpToDate };
            if (!Regex.IsMatch(tag, @"^\d+(\.\d+){1,3}$")) return new UpdateResult { State = UpdateState.BadTag };
            if (Versioning.Compare(tag, currentVersion) <= 0)
                return new UpdateResult { State = UpdateState.UpToDate };

            var assets = release.Objs("assets").ToList();
            Func<string, JObj> find = name => assets.FirstOrDefault(a => string.Equals(a.Str("name"), name, StringComparison.OrdinalIgnoreCase));
            var setup = find(assetName);
            var sha = find(assetName + ".sha256");
            var digest = setup == null ? "" : setup.Str("digest");
            digest = digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest.Substring(7) : "";
            var info = new UpdateInfo
            {
                Version = tag, PageUrl = release.Str("html_url"), AssetName = assetName, Digest = digest,
                AssetUrl = setup == null ? null : setup.Str("browser_download_url"), ShaUrl = sha == null ? null : sha.Str("browser_download_url"),
                Size = setup == null ? -1 : setup.Long("size", -1),
            };
            var complete = setup != null && (sha != null || digest.Length == 64);
            return new UpdateResult { State = complete ? UpdateState.Available : UpdateState.MissingFiles, Info = info };
        }

        HttpReply Request(string url, IDictionary<string, string> headers)
        {
            var r = Retry(() =>
            {
                var reply = http.Get(url, 20, headers);
                if (reply.Status >= 500) throw new NetworkException("GitHub: HTTP " + reply.Status);
                return reply;
            }, CancellationToken.None);
            if (r.Status == 429 || r.Status == 403 && r.Header("X-RateLimit-Remaining") == "0") throw new RateLimitException("GitHub", MinutesUntil(r));
            return r;
        }

        static int MinutesUntil(HttpReply r)
        {
            long reset;
            if (!long.TryParse(r.Header("X-RateLimit-Reset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out reset)) return 60;
            var now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
            return (int)Math.Min(120, Math.Max(1, (reset - now + 59) / 60));
        }

        T Retry<T>(Func<T> work, CancellationToken cancel)
        {
            for (int attempt = 1; ; attempt++)
            {
                cancel.ThrowIfCancellationRequested();
                try { return work(); }
                catch (RateLimitException) { throw; }
                catch (IOException) { if (attempt >= Attempts) throw; }
                Wait(1000 * attempt);
            }
        }

        string ExpectedHash(UpdateInfo update, CancellationToken cancel)
        {
            if (update.ShaUrl == null) return update.Digest;
            var text = Retry(() => http.GetText(update.ShaUrl), cancel);
            var m = Regex.Match(text, @"\b[0-9a-fA-F]{64}\b");
            if (!m.Success) throw new IOException("release has no valid SHA-256");
            return m.Value;
        }

        /// <summary>Завантажує інсталятор; обірване чи пошкоджене завантаження повторюється.</summary>
        public string Download(UpdateInfo update, string folder, Action<double> progress = null, CancellationToken cancel = default(CancellationToken))
        {
            if (update.AssetUrl == null || update.ShaUrl == null && (update.Digest ?? "").Length != 64) throw new IOException("release has no verified installer");
            if (update.AssetName != Path.GetFileName(update.AssetName)) throw new IOException("bad asset name");
            var expected = ExpectedHash(update, cancel);
            var path = Path.Combine(folder, update.AssetName);
            var part = path + ".part";
            if (File.Exists(path) && Same(Files.Sha256(path), expected)) return path;
            try
            {
                Retry(() =>
                {
                    http.DownloadFile(update.AssetUrl, part, (done, total) =>
                    {
                        var size = total > 0 ? total : update.Size;
                        if (progress != null && size > 0) progress(Math.Min(100, done * 100.0 / size));
                    }, cancel);
                    if (!Same(Files.Sha256(part), expected)) throw new IOException("SHA-256 mismatch");
                    return true;
                }, cancel);
                if (File.Exists(path)) File.Delete(path);
                File.Move(part, path);
                return path;
            }
            finally
            {
                if (File.Exists(part))
                    try { File.Delete(part); }
                    catch (IOException) { }
            }
        }

        static bool Same(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }
}
