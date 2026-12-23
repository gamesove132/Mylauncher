using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MyLauncher.Core;

namespace MyLauncher.Downloads
{
    public class DownloadItem
    {
        public string Url;
        public string Path;
        public string Sha1;      // null - контрольної суми немає
        public long Size = -1;
        public bool Optional;    // помилка не зупиняє встановлення
    }

    public interface IProgressSink
    {
        void Status(string text);
        void Progress(double percent);
    }

    public class NullProgress : IProgressSink
    {
        public void Status(string text) { }
        public void Progress(double percent) { }
    }

    public class Downloader
    {
        public readonly IHttp Http;
        public Downloader(IHttp http) { Http = http; }

        /// <summary>deep = перевіряти SHA-1 наявних файлів; інакше вистачає збігу розміру.</summary>
        public static bool IsValid(DownloadItem item, bool deep)
        {
            var info = new FileInfo(item.Path);
            if (!info.Exists) return false;
            if (item.Size >= 0 && info.Length != item.Size) return false;
            if (item.Sha1 == null) return info.Length > 0;
            if (!deep && item.Size >= 0) return true;
            return string.Equals(Files.Sha1(item.Path), item.Sha1, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Завантажує, якщо файлу немає або він пошкоджений. true - файл оновлено.</summary>
        public bool Ensure(DownloadItem item, bool deep)
        {
            if (IsValid(item, deep)) return false;
            Exception last = null;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var data = Http.GetBytes(item.Url, 600);
                    if (item.Sha1 != null && !string.Equals(Files.Sha1(data), item.Sha1, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("Контрольна сума не збігається: " + item.Url);
                    Files.WriteAtomic(item.Path, data);
                    return true;
                }
                catch (IOException e) { last = e; Thread.Sleep(500 * (attempt + 1)); }
            }
            throw new NetworkException("Не вдалося завантажити " + item.Url + ": " + last.Message, last);
        }

        public int EnsureAll(IList<DownloadItem> items, bool deep, string label, IProgressSink sink, CancellationToken cancel)
        {
            var unique = items.GroupBy(i => i.Path).Select(g => g.First()).ToList();
            int done = 0, changed = 0;
            sink.Status(label);
            var options = new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = cancel };
            try
            {
                Parallel.ForEach(unique, options, item =>
                {
                    try { if (Ensure(item, deep)) Interlocked.Increment(ref changed); }
                    catch (IOException) { if (!item.Optional) throw; }
                    int n = Interlocked.Increment(ref done);
                    if (n % 8 == 0 || n == unique.Count) sink.Progress(n * 100.0 / unique.Count);
                });
            }
            catch (AggregateException e) { throw e.Flatten().InnerExceptions[0]; }
            return changed;
        }
    }
}
