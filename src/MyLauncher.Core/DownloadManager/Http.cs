using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MyLauncher.Core;

namespace MyLauncher.Downloads
{
    public class HttpReply
    {
        public int Status;
        public byte[] Body = new byte[0];
        public Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Header(string name) { string v; return Headers.TryGetValue(name, out v) ? v : ""; }
        public string Text { get { return Encoding.UTF8.GetString(Body); } }
        public bool Ok { get { return Status >= 200 && Status < 300; } }
        public JObj TryJson()
        {
            try { return Json.Parse(Text) as JObj; }
            catch (FormatException) { return null; }
        }
    }

    public class NetworkException : IOException
    {
        public NetworkException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>Сервер обмежив кількість запитів (GitHub, Modrinth).</summary>
    public class RateLimitException : NetworkException
    {
        public readonly string Service;
        public readonly int Minutes;
        public RateLimitException(string service, int minutes) : base(service + ": rate limit") { Service = service; Minutes = Math.Max(1, minutes); }
    }

    /// <summary>Потокове завантаження великих файлів із прогресом і скасуванням.</summary>
    public interface IStreamingHttp
    {
        /// <returns>код відповіді; тіло пишеться в target лише при 2xx</returns>
        int Download(string url, Stream target, Action<long, long> progress, CancellationToken cancel);
    }

    /// <summary>Мережа за інтерфейсом, щоб логіку можна було тестувати без інтернету.</summary>
    public interface IHttp
    {
        HttpReply Send(string method, string url, byte[] body, string contentType, IDictionary<string, string> headers, int timeoutSeconds);
    }

    public class Http : IHttp, IStreamingHttp
    {
        public static readonly string UserAgent = "MyLauncher/" + typeof(Http).Assembly.GetName().Version.ToString(3);
        readonly HttpClient client;

        public Http()
        {
            // Windows 7: TLS 1.2 у .NET 4.6 треба ввімкнути явно.
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            ServicePointManager.DefaultConnectionLimit = 16;
            client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", UserAgent);
        }

        public HttpReply Send(string method, string url, byte[] body, string contentType, IDictionary<string, string> headers, int timeoutSeconds)
        {
            var uri = new Uri(url);
            if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback)
                throw new NetworkException("Дозволено лише HTTPS: " + url);
            try
            {
                using (var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds)))
                using (var request = new HttpRequestMessage(new HttpMethod(method), uri))
                {
                    if (body != null)
                    {
                        request.Content = new ByteArrayContent(body);
                        if (contentType != null) request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                    }
                    if (headers != null)
                        foreach (var h in headers) request.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    // Task.Run: щоб синхронне очікування не блокувало потік інтерфейсу WPF.
                    return Task.Run(async () =>
                    {
                        using (var response = await client.SendAsync(request, cancel.Token).ConfigureAwait(false))
                        {
                            var reply = new HttpReply { Status = (int)response.StatusCode, Body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false) };
                            foreach (var h in response.Headers) reply.Headers[h.Key] = string.Join(",", h.Value);
                            return reply;
                        }
                    }).GetAwaiter().GetResult();
                }
            }
            catch (HttpRequestException e) { throw new NetworkException(e.Message, e); }
            catch (OperationCanceledException e) { throw new NetworkException("timeout: " + uri.Host, e); }
        }

        public int Download(string url, Stream target, Action<long, long> progress, CancellationToken cancel)
        {
            var uri = new Uri(url);
            if (uri.Scheme != Uri.UriSchemeHttps && !uri.IsLoopback) throw new NetworkException("Дозволено лише HTTPS: " + url);
            try
            {
                return Task.Run(async () =>
                {
                    using (var stall = CancellationTokenSource.CreateLinkedTokenSource(cancel))
                    {
                        // таймаут не на весь файл, а на паузу: повільний інтернет не обриває завантаження
                        stall.CancelAfter(TimeSpan.FromSeconds(60));
                        using (var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, stall.Token).ConfigureAwait(false))
                        {
                            if (!response.IsSuccessStatusCode) return (int)response.StatusCode;
                            long total = response.Content.Headers.ContentLength ?? -1, done = 0;
                            using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                            {
                                var buffer = new byte[81920];
                                while (true)
                                {
                                    stall.CancelAfter(TimeSpan.FromSeconds(60));
                                    int n;
                                    // у .NET 4.6 ReadAsync не завжди реагує на токен, тому скасування закриває потік
                                    using (stall.Token.Register(source.Dispose))
                                        n = await source.ReadAsync(buffer, 0, buffer.Length, stall.Token).ConfigureAwait(false);
                                    if (n == 0) break;
                                    target.Write(buffer, 0, n);
                                    done += n;
                                    if (progress != null) progress(done, total);
                                }
                            }
                            stall.Token.ThrowIfCancellationRequested();
                            if (total >= 0 && done != total) throw new NetworkException("incomplete download: " + url);
                            return (int)response.StatusCode;
                        }
                    }
                }).GetAwaiter().GetResult();
            }
            catch (Exception e) when (cancel.IsCancellationRequested) { throw new OperationCanceledException("cancelled", e, cancel); }
            catch (HttpRequestException e) { throw new NetworkException(e.Message, e); }
            catch (OperationCanceledException e) { throw new NetworkException("timeout: " + uri.Host, e); }
            catch (ObjectDisposedException e) { throw new NetworkException("timeout: " + uri.Host, e); }
        }
    }

    public static class HttpExtensions
    {
        public static HttpReply Get(this IHttp http, string url, int timeout = 30, IDictionary<string, string> headers = null)
        {
            return http.Send("GET", url, null, null, headers, timeout);
        }

        public static byte[] GetBytes(this IHttp http, string url, int timeout = 120)
        {
            var r = http.Get(url, timeout);
            if (!r.Ok) throw new NetworkException("HTTP " + r.Status + ": " + url);
            return r.Body;
        }

        /// <summary>Завантажує у файл: потоково, якщо мережа це вміє, інакше цілком (тести).</summary>
        public static void DownloadFile(this IHttp http, string url, string path, Action<long, long> progress, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested();
            Files.EnsureParent(path);
            var streaming = http as IStreamingHttp;
            if (streaming == null)
            {
                var data = http.GetBytes(url, 900);
                File.WriteAllBytes(path, data);
                if (progress != null) progress(data.Length, data.Length);
                return;
            }
            using (var file = File.Create(path))
            {
                var status = streaming.Download(url, file, progress, cancel);
                if (status < 200 || status >= 300) throw new NetworkException("HTTP " + status + ": " + url);
            }
        }

        public static string GetText(this IHttp http, string url) { return Encoding.UTF8.GetString(http.GetBytes(url, 30)); }
        public static JObj GetJson(this IHttp http, string url) { return Json.ParseObject(http.GetText(url)); }

        public static HttpReply PostJson(this IHttp http, string url, object payload, IDictionary<string, string> headers = null, int timeout = 30)
        {
            return http.Send("POST", url, Encoding.UTF8.GetBytes(Json.Write(payload)), "application/json", headers, timeout);
        }
    }
}
