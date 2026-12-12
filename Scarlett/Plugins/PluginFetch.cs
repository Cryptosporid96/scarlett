using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Plugins
{
    /// <summary>A fetch Scarlett refused or that failed, with the sentence the plugin's promise is rejected with.</summary>
    internal sealed class PluginFetchException : Exception
    {
        public PluginFetchException(string message) : base(message) { }
    }

    /// <summary>
    /// <c>scarlett.fetch</c> (docs/plugins.md, "Limits"): https to the sites the manifest lists, a small request, a
    /// response of at most <see cref="PluginLimits.FetchResponseBytes"/>, in <see cref="PluginLimits.FetchTimeout"/>.
    /// Redirects are followed here, not by the client (<see cref="CreateClient"/> turns its own off), so each address is
    /// checked against the list before it is asked. No cookies are kept and nothing of the player's is sent. The
    /// request and the response cross as JSON text. No XAML: linked into the tests.
    /// </summary>
    internal static class PluginFetch
    {
        private static readonly HashSet<string> Methods = new(StringComparer.Ordinal) { "GET", "HEAD", "POST", "PUT", "PATCH", "DELETE" };

        // Headers the client sets itself, or that would reach past what the plugin was approved for.
        private static readonly HashSet<string> Refused = new(StringComparer.OrdinalIgnoreCase)
        {
            "host", "content-length", "transfer-encoding", "connection", "keep-alive", "upgrade", "te", "trailer",
            "proxy-authorization", "proxy-connection", "cookie", "expect",
        };

        private const int MaxHeaders = 32, MaxHeaderLength = 4096;

        /// <summary>The client plugins fetch with: no redirects of its own, no cookies, no proxy credentials.</summary>
        public static HttpClient CreateClient() => new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All,
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        })
        {
            Timeout = Timeout.InfiniteTimeSpan,
            MaxResponseContentBufferSize = PluginLimits.FetchResponseBytes,
        };

        /// <summary>
        /// Sends a plugin's request (<c>{ method, headers, body }</c> as JSON) to <paramref name="url"/>, and gives the
        /// response as JSON (<c>{ status, url, headers, body }</c>). Throws <see cref="PluginFetchException"/> with the
        /// reason for anything refused or failed.
        /// </summary>
        public static async Task<string> SendAsync(HttpClient client, IReadOnlyList<string> domains, string url, string requestJson, CancellationToken stop)
        {
            var (method, headers, body) = ReadRequest(requestJson);
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) throw new PluginFetchException("This isn't a web address.");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(PluginLimits.FetchTimeout);
            try
            {
                for (int redirects = 0; ; redirects++)
                {
                    if (PluginDomains.Refusal(domains, uri) is { } refusal) throw new PluginFetchException(refusal);
                    using var request = new HttpRequestMessage(new HttpMethod(method), uri);
                    foreach (var (name, value) in headers)
                        if (!request.Headers.TryAddWithoutValidation(name, value) && body == null)
                            throw new PluginFetchException($"The header \"{name}\" goes with a body.");
                    request.Headers.UserAgent.ParseAdd("Scarlett-Plugin/1");
                    if (body != null)
                    {
                        request.Content = new ByteArrayContent(body);
                        foreach (var (name, value) in headers)
                            if (name.StartsWith("content-", StringComparison.OrdinalIgnoreCase)) request.Content.Headers.TryAddWithoutValidation(name, value);
                    }
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                    int status = (int)response.StatusCode;
                    if (status is 301 or 302 or 303 or 307 or 308 && response.Headers.Location is { } location)
                    {
                        if (redirects == PluginLimits.Redirects) throw new PluginFetchException($"The site redirected more than {PluginLimits.Redirects} times.");
                        uri = location.IsAbsoluteUri ? location : new Uri(uri, location);
                        // As browsers do: a 303, and a 301 or 302 after a POST, ask again with GET and no body.
                        if (status == 303 || (status is 301 or 302 && method == "POST"))
                        {
                            method = "GET";
                            body = null;
                        }
                        continue;
                    }
                    var bytes = await ReadBody(response, timeout.Token).ConfigureAwait(false);
                    return WriteResponse(status, uri, response, bytes);
                }
            }
            catch (OperationCanceledException) when (!stop.IsCancellationRequested)
            {
                throw new PluginFetchException($"The site didn't answer within {PluginLimits.FetchTimeout.TotalSeconds:0} seconds.");
            }
            catch (HttpRequestException e)
            {
                throw new PluginFetchException("The site couldn't be reached: " + e.Message);
            }
        }

        private static (string Method, List<(string, string)> Headers, byte[]? Body) ReadRequest(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 4 });
                var root = document.RootElement;
                string method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString()!.ToUpperInvariant() : "GET";
                if (!Methods.Contains(method)) throw new PluginFetchException($"fetch can't use the method \"{method}\".");
                var headers = new List<(string, string)>();
                if (root.TryGetProperty("headers", out var h) && h.ValueKind == JsonValueKind.Object)
                {
                    foreach (var header in h.EnumerateObject())
                    {
                        string value = header.Value.ValueKind == JsonValueKind.String ? header.Value.GetString()! : header.Value.GetRawText();
                        if (Refused.Contains(header.Name)) throw new PluginFetchException($"fetch can't set the header \"{header.Name}\".");
                        if (header.Name.Length == 0 || header.Name.Length + value.Length > MaxHeaderLength || value.AsSpan().IndexOfAny('\r', '\n') >= 0)
                            throw new PluginFetchException("A header is empty, too long or holds a line break.");
                        headers.Add((header.Name, value));
                    }
                    if (headers.Count > MaxHeaders) throw new PluginFetchException($"fetch sends at most {MaxHeaders} headers.");
                }
                byte[]? body = null;
                if (root.TryGetProperty("body", out var b) && b.ValueKind == JsonValueKind.String)
                {
                    body = Encoding.UTF8.GetBytes(b.GetString()!);
                    if (body.Length > PluginLimits.FetchBodyBytes) throw new PluginFetchException($"A request's body is at most {PluginLimits.FetchBodyBytes / 1024} KiB.");
                    if (method is "GET" or "HEAD") throw new PluginFetchException($"A {method} request has no body.");
                }
                return (method, headers, body);
            }
            catch (JsonException)
            {
                throw new PluginFetchException("fetch's options couldn't be read.");
            }
        }

        private static async Task<byte[]> ReadBody(HttpResponseMessage response, CancellationToken token)
        {
            if (response.Content.Headers.ContentLength > PluginLimits.FetchResponseBytes) throw TooLarge();
            await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var memory = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > PluginLimits.FetchResponseBytes) throw TooLarge();
                memory.Write(buffer, 0, read);
            }
            return memory.ToArray();
        }

        private static PluginFetchException TooLarge() => new($"The response is larger than {PluginLimits.FetchResponseBytes / (1024 * 1024)} MiB, the most a plugin may fetch.");

        private static string WriteResponse(int status, Uri uri, HttpResponseMessage response, byte[] body)
        {
            using var output = new MemoryStream();
            using (var writer = new Utf8JsonWriter(output))
            {
                writer.WriteStartObject();
                writer.WriteNumber("status", status);
                writer.WriteString("url", uri.AbsoluteUri);
                writer.WriteStartObject("headers");
                var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var header in Headers(response))
                    // Cookies stay out: a plugin keeps nothing a site would use to know the player again.
                    if (!header.Key.Equals("set-cookie", StringComparison.OrdinalIgnoreCase) && written.Add(header.Key))
                        writer.WriteString(header.Key.ToLowerInvariant(), string.Join(", ", header.Value));
                writer.WriteEndObject();
                writer.WriteString("body", Encoding.UTF8.GetString(body));
                writer.WriteEndObject();
            }
            return Encoding.UTF8.GetString(output.ToArray());
        }

        private static IEnumerable<KeyValuePair<string, IEnumerable<string>>> Headers(HttpResponseMessage response)
        {
            foreach (var header in response.Headers) yield return header;
            foreach (var header in response.Content.Headers) yield return header;
        }
    }
}
