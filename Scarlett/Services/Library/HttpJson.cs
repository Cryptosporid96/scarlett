using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// A JSON answer parsed as it arrives, rather than read into one string first. The store's answers are large (the
    /// Game Pass catalogue comes as about 26 pages of product details, 1–2 MB of JSON each): as a string each page is
    /// twice that in UTF-16, on the large object heap, and a catalogue refresh made some 60 MB of them, enough for three
    /// full collections in a row, which stall the UI thread 20–60 ms each on a handheld at 7 W. Parsed from the stream,
    /// the bytes go through buffers the runtime pools and reuses. Same results, same errors (a failed status throws as
    /// GetStringAsync does), and the client's timeout covers the whole answer as it did.
    /// </summary>
    internal static class HttpJson
    {
        /// <summary>GET <paramref name="url"/> and parse the answer; dispose the document when done with it.</summary>
        public static async Task<JsonDocument> GetJsonAsync(this HttpClient http, string url)
        {
            // Reading the body after the headers is outside HttpClient.Timeout, so the same time limit covers it here.
            using var cts = new CancellationTokenSource(http.Timeout);
            using var res = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            res.EnsureSuccessStatusCode();
            await using var stream = await res.Content.ReadAsStreamAsync(cts.Token);
            return await JsonDocument.ParseAsync(stream, cancellationToken: cts.Token);
        }

        /// <summary>An answer already received (its body read), parsed from its bytes.</summary>
        public static async Task<JsonDocument> ReadJsonAsync(this HttpContent content)
        {
            await using var stream = await content.ReadAsStreamAsync();
            return await JsonDocument.ParseAsync(stream);
        }
    }
}
