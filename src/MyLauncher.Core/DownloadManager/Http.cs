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

    /// <summary>Мережа за інтерфейсом, щоб логіку можна було тестувати без інтернету.</summary>
    public interface IHttp
    {
        HttpReply Send(string method, string url, byte[] body, string contentType, IDictionary<string, string> headers, int timeoutSeconds);
    }

    public class Http : IHttp
    {
        public const string UserAgent = "MyLauncher/3.0";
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
                            return new HttpReply { Status = (int)response.StatusCode, Body = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false) };
                    }).GetAwaiter().GetResult();
                }
            }
            catch (HttpRequestException e) { throw new NetworkException(e.Message, e); }
            catch (OperationCanceledException e) { throw new NetworkException("timeout: " + uri.Host, e); }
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

        public static string GetText(this IHttp http, string url) { return Encoding.UTF8.GetString(http.GetBytes(url, 30)); }
        public static JObj GetJson(this IHttp http, string url) { return Json.ParseObject(http.GetText(url)); }

        public static HttpReply PostJson(this IHttp http, string url, object payload, IDictionary<string, string> headers = null, int timeout = 30)
        {
            return http.Send("POST", url, Encoding.UTF8.GetBytes(Json.Write(payload)), "application/json", headers, timeout);
        }
    }
}
