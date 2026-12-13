using Scarlett.Services;
using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Extensions
{
    /// <summary>
    /// The catalogue over HTTPS. One client for the whole app: redirects not followed, no cookies, a plain "Scarlett"
    /// User-Agent with no version and nothing that identifies the device or the player. Only addresses
    /// <see cref="CatalogueRules.AllowedUrl"/> allows are asked, so even a caller's mistake can't point it off the
    /// catalogue. One 60 s limit covers the whole request, body included: the client's own timeout stops counting once
    /// the headers are in, so a server that drips the body could otherwise hold a request (and the lock behind it) for
    /// ever. Only a 200 answer counts, and its body is read with a hard cap, so a server that sends more than asked for
    /// (or a compressed body that unpacks to more) gets nothing kept. Never throws.
    /// </summary>
    internal sealed class HttpCatalogueTransport : ICatalogueTransport
    {
        private const string Tag = "[Catalogue]";

        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        private static readonly HttpClient Client = CreateClient();

        public HttpCatalogueTransport()
        {
        }

        private static HttpClient CreateClient()
        {
            var handler = new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                AutomaticDecompression = DecompressionMethods.All,
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            };
            var client = new HttpClient(handler) { Timeout = Limit };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett");
            return client;
        }

        public async Task<byte[]?> GetAsync(string url, long maxBytes, CancellationToken token)
        {
            if (maxBytes <= 0 || !CatalogueRules.AllowedUrl(url) || !Uri.TryCreate(url, UriKind.Absolute, out var uri)) return null;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(Limit);
            var stop = limit.Token;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, uri);
                using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.OK)
                {
                    DebugLogger.Log($"{Tag} {uri.AbsolutePath}: {(int)response.StatusCode}");
                    return null;
                }
                if (response.Content.Headers.ContentLength is long length && length > maxBytes)
                {
                    DebugLogger.Log($"{Tag} {uri.AbsolutePath}: larger than allowed");
                    return null;
                }
                using var body = await response.Content.ReadAsStreamAsync(stop).ConfigureAwait(false);
                using var kept = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = await body.ReadAsync(buffer.AsMemory(), stop).ConfigureAwait(false)) > 0)
                {
                    if (kept.Length + read > maxBytes)
                    {
                        DebugLogger.Log($"{Tag} {uri.AbsolutePath}: larger than allowed");
                        return null;
                    }
                    kept.Write(buffer, 0, read);
                }
                return kept.ToArray();
            }
            catch (OperationCanceledException)
            {
                // The caller's token, or the time limit.
                if (!token.IsCancellationRequested) DebugLogger.Log($"{Tag} {uri.AbsolutePath}: no answer in time");
                return null;
            }
            catch (Exception e)
            {
                DebugLogger.Log($"{Tag} {uri.AbsolutePath}: {e.GetType().Name}");
                return null;
            }
        }
    }
}
