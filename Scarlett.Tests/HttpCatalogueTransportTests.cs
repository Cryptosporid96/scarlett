using Scarlett.Extensions;
using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A tiny HTTP/1.1 server on 127.0.0.1 for one test, on a port of its own: each request's head is recorded, then the
    /// test's answer is written by hand. Every answer should send "Connection: close", so each request comes on its own
    /// connection. Disposing it stops everything it started, waiting a bounded time.
    /// </summary>
    internal sealed class ScriptedHttpServer : IAsyncDisposable
    {
        private static readonly TimeSpan StopBound = TimeSpan.FromSeconds(5);

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Func<string, Stream, CancellationToken, Task> _answer;
        private readonly ConcurrentQueue<string> _heads = new();
        private readonly ConcurrentQueue<Task> _serving = new();
        private readonly Task _accepting;
        private int _connections;

        /// <summary>Starts listening. <paramref name="answer"/> gets the request's path, the connection and a token cancelled when the server stops.</summary>
        public ScriptedHttpServer(Func<string, Stream, CancellationToken, Task> answer)
        {
            _answer = answer;
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _accepting = AcceptAsync();
        }

        public int Port { get; }

        public int Connections => Volatile.Read(ref _connections);

        /// <summary>Each request's head (request line and headers), in the order they came.</summary>
        public string[] Heads => _heads.ToArray();

        /// <summary>The path of each request, in the order they came.</summary>
        public string[] Paths => Heads.Select(head => head.Split(' ')[1]).ToArray();

        public string Url(string path) => $"http://127.0.0.1:{Port}{path}";

        public static Task WriteAsync(Stream stream, string text, CancellationToken token) =>
            stream.WriteAsync(Encoding.ASCII.GetBytes(text), token).AsTask();

        /// <summary>A whole answer: status, Content-Length, any other headers given (each ending in CRLF), then the body.</summary>
        public static async Task AnswerAsync(Stream stream, string status, byte[] body, CancellationToken token, string headers = "")
        {
            await WriteAsync(stream, $"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\n{headers}Connection: close\r\n\r\n", token);
            await stream.WriteAsync(body, token);
            await stream.FlushAsync(token);
        }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                    Interlocked.Increment(ref _connections);
                    _serving.Enqueue(Task.Run(() => ServeAsync(client)));
                }
            }
            catch (Exception)
            {
                // Stopped.
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    string? head = await ReadHeadAsync(stream, _stop.Token);
                    if (head == null) return;
                    _heads.Enqueue(head);
                    await _answer(head.Split(' ')[1], stream, _stop.Token);
                }
                catch (Exception)
                {
                    // The client went away, or the server stopped.
                }
            }
        }

        // The request line and headers, up to the blank line; null when the connection ends first or sends too much.
        private static async Task<string?> ReadHeadAsync(Stream stream, CancellationToken token)
        {
            var head = new StringBuilder();
            var buffer = new byte[1];
            while (head.Length < 16 * 1024)
            {
                if (await stream.ReadAsync(buffer, token) == 0) return null;
                head.Append((char)buffer[0]);
                if (head.Length >= 4 && head.ToString(head.Length - 4, 4) == "\r\n\r\n") return head.ToString();
            }
            return null;
        }

        public async ValueTask DisposeAsync()
        {
            _stop.Cancel();
            _listener.Stop();
            try
            {
                await _accepting.WaitAsync(StopBound);
                await Task.WhenAll(_serving.ToArray()).WaitAsync(StopBound);
            }
            catch (Exception)
            {
                // A handler that doesn't end in time is left; the test's result stands.
            }
            _stop.Dispose();
        }
    }

    /// <summary>
    /// The catalogue's HTTP transport (HttpCatalogueTransport) against a scripted local server: whole bodies, the size cap
    /// however the body comes, no redirects, time limits, the caller's token, refused addresses and progress.
    /// </summary>
    public sealed class HttpCatalogueTransportTests
    {
        private static readonly TimeSpan Bound = TimeSpan.FromSeconds(15);

        private static HttpCatalogueTransport Transport(TimeSpan? limit = null) => new(_ => true, limit ?? TimeSpan.FromSeconds(10));

        private static Task<byte[]?> Get(HttpCatalogueTransport transport, string url, long maxBytes,
            CancellationToken token = default, IProgress<long>? progress = null) =>
            transport.GetAsync(url, maxBytes, token, progress).WaitAsync(Bound);

        private static byte[] Body(int length)
        {
            var body = new byte[length];
            new Random(length).NextBytes(body);
            return body;
        }

        [Fact]
        public async Task AWholeBodyComesBack()
        {
            byte[] body = Body(200_000);
            await using var server = new ScriptedHttpServer((_, stream, token) => ScriptedHttpServer.AnswerAsync(stream, "200 OK", body, token));
            Assert.Equal(body, await Get(Transport(), server.Url("/v1/index.json"), body.Length));
            Assert.Equal(new[] { "/v1/index.json" }, server.Paths);
            Assert.Contains("\r\nUser-Agent: Scarlett\r\n", server.Heads[0]);
        }

        [Fact]
        public async Task ABodyLongerThanTheCapByItsLengthIsRefused()
        {
            byte[] body = Body(2000);
            await using var server = new ScriptedHttpServer((_, stream, token) => ScriptedHttpServer.AnswerAsync(stream, "200 OK", body, token));
            var progress = new RecordingProgress();
            Assert.Null(await Get(Transport(), server.Url("/a"), 1999, progress: progress));
            Assert.Empty(progress.Values);
        }

        [Fact]
        public async Task AChunkedBodyThatRunsPastTheCapIsRefusedAndNotReadOn()
        {
            const long Endless = 64L * 1024 * 1024;
            var stopped = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var server = new ScriptedHttpServer(async (_, stream, token) =>
            {
                long written = 0;
                try
                {
                    await ScriptedHttpServer.WriteAsync(stream, "HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\n", token);
                    byte[] chunk = Encoding.ASCII.GetBytes("4000\r\n").Concat(new byte[0x4000]).Concat(Encoding.ASCII.GetBytes("\r\n")).ToArray();
                    while (written < Endless)
                    {
                        await stream.WriteAsync(chunk, token);
                        written += 0x4000;
                    }
                }
                catch (Exception)
                {
                    // The transport closed the connection.
                }
                finally
                {
                    stopped.TrySetResult(written);
                }
            });
            Assert.Null(await Get(Transport(), server.Url("/a"), 64 * 1024));
            long sent = await stopped.Task.WaitAsync(Bound);
            Assert.True(sent < Endless, $"The server could send {sent} bytes: the transport kept reading.");
        }

        [Fact]
        public async Task AGzipBodyIsCappedAfterItUnpacks()
        {
            static byte[] Gzip(int length)
            {
                using var packed = new MemoryStream();
                using (var gzip = new GZipStream(packed, CompressionLevel.Optimal))
                    gzip.Write(new byte[length]);
                return packed.ToArray();
            }
            byte[] small = Gzip(1000), large = Gzip(1024 * 1024);
            Assert.True(large.Length < 64 * 1024);
            await using var server = new ScriptedHttpServer((path, stream, token) =>
                ScriptedHttpServer.AnswerAsync(stream, "200 OK", path == "/small" ? small : large, token, "Content-Encoding: gzip\r\n"));
            var transport = Transport();
            // Unpacked, so the cap is checked against what it unpacks to.
            Assert.Equal(new byte[1000], await Get(transport, server.Url("/small"), 64 * 1024));
            Assert.Null(await Get(transport, server.Url("/large"), 64 * 1024));
        }

        [Fact]
        public async Task ARedirectIsNotFollowed()
        {
            string elsewhere = "";
            await using var server = new ScriptedHttpServer((path, stream, token) => path == "/moved"
                ? ScriptedHttpServer.AnswerAsync(stream, "302 Found", Array.Empty<byte>(), token, $"Location: {elsewhere}\r\n")
                : ScriptedHttpServer.AnswerAsync(stream, "200 OK", Body(10), token));
            elsewhere = server.Url("/elsewhere");
            Assert.Null(await Get(Transport(), server.Url("/moved"), 1000));
            Assert.Equal(new[] { "/moved" }, server.Paths);
        }

        [Fact]
        public async Task NotFoundIsNull()
        {
            await using var server = new ScriptedHttpServer((_, stream, token) => ScriptedHttpServer.AnswerAsync(stream, "404 Not Found", Encoding.ASCII.GetBytes("gone"), token));
            Assert.Null(await Get(Transport(), server.Url("/a"), 1000));
            Assert.Single(server.Paths);
        }

        [Theory]
        [InlineData("/no-answer")]
        [InlineData("/headers-only")]
        public async Task AServerThatStallsIsGivenUpOnAtTheLimit(string path)
        {
            await using var server = new ScriptedHttpServer(async (asked, stream, token) =>
            {
                if (asked == "/headers-only")
                {
                    await ScriptedHttpServer.WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nConnection: close\r\n\r\n0123456789", token);
                    await stream.FlushAsync(token);
                }
                await Task.Delay(Timeout.Infinite, token);
            });
            var clock = Stopwatch.StartNew();
            Assert.Null(await Get(Transport(TimeSpan.FromMilliseconds(300)), server.Url(path), 1000));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Gave up after {clock.Elapsed}.");
        }

        [Fact]
        public async Task TheCallersTokenStopsAStalledRequest()
        {
            await using var server = new ScriptedHttpServer(async (_, stream, token) =>
            {
                await ScriptedHttpServer.WriteAsync(stream, "HTTP/1.1 200 OK\r\nContent-Length: 1000\r\nConnection: close\r\n\r\n", token);
                await stream.FlushAsync(token);
                await Task.Delay(Timeout.Infinite, token);
            });
            using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));
            var clock = Stopwatch.StartNew();
            Assert.Null(await Get(Transport(TimeSpan.FromSeconds(60)), server.Url("/a"), 1000, cancel.Token));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(5), $"Stopped after {clock.Elapsed}.");
        }

        [Fact]
        public async Task AnAddressThatIsntAllowedIsNeverConnectedTo()
        {
            await using var server = new ScriptedHttpServer((_, stream, token) => ScriptedHttpServer.AnswerAsync(stream, "200 OK", Body(10), token));
            var asked = new ConcurrentQueue<string>();
            var refusing = new HttpCatalogueTransport(url => { asked.Enqueue(url); return false; }, TimeSpan.FromSeconds(10));
            Assert.Null(await Get(refusing, server.Url("/a"), 1000));
            Assert.Equal(new[] { server.Url("/a") }, asked.ToArray());
            // The app's transport allows only the catalogue's own addresses.
            Assert.Null(await Get(new HttpCatalogueTransport(), server.Url("/a"), 1000));
            await Task.Delay(200);
            Assert.Equal(0, server.Connections);
        }

        [Fact]
        public async Task ProgressRisesToTheBodysLength()
        {
            byte[] body = Body(300_000);
            await using var server = new ScriptedHttpServer(async (_, stream, token) =>
            {
                await ScriptedHttpServer.WriteAsync(stream, $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n", token);
                // In pieces, so the body is read in more than one block.
                for (int at = 0; at < body.Length; at += 100_000)
                {
                    await stream.WriteAsync(body.AsMemory(at, Math.Min(100_000, body.Length - at)), token);
                    await stream.FlushAsync(token);
                    await Task.Delay(20, token);
                }
            });
            var progress = new RecordingProgress();
            Assert.Equal(body, await Get(Transport(), server.Url("/a"), body.Length, progress: progress));
            long[] values = progress.Values;
            Assert.NotEmpty(values);
            Assert.True(values.Zip(values.Skip(1)).All(pair => pair.First < pair.Second), string.Join(", ", values));
            Assert.Equal(body.Length, values[^1]);
        }
    }
}
