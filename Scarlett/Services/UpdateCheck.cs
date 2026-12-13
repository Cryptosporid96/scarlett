using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services
{
    /// <summary>
    /// Checks GitHub for a newer Scarlett release and hands a verified installer to Windows.
    /// </summary>
    public static class UpdateCheck
    {
        private const string Repository = "Eltarras/scarlett";
        public const string ReleasesPage = "https://github.com/" + Repository + "/releases/latest";
        /// <summary>The Scarlett Discord server's invite (Settings → Updates and about → Scarlett on Discord).</summary>
        public const string DiscordInvite = "https://discord.gg/aXgXAAMtWu";

        private static readonly TimeSpan Interval = TimeSpan.FromHours(6);
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim OneAtATime = new(1, 1);
        private static DateTime _lastCheck = DateTime.MinValue;

        public enum State { NotChecked, UpToDate, Available, MissingInstaller, Failed }

        public static State Status { get; private set; } = State.NotChecked;

        internal sealed record Release(Version Version, Uri InstallerUrl, byte[] Sha256, long Size);

        internal static Release? AvailableRelease { get; private set; }

        public static Version Installed
        {
            get
            {
                var v = Windows.ApplicationModel.Package.Current.Id.Version;
                return new Version(v.Major, v.Minor, v.Build);
            }
        }

        public static string StatusText => Status switch
        {
            State.Available => L10n.Format("0Available", AvailableRelease?.Version),
            State.MissingInstaller => L10n.Get("InstallerUnavailable"),
            State.UpToDate => L10n.Get("UpToDate"),
            State.Failed => L10n.Get("CouldntCheck"),
            _ => L10n.Get("NotCheckedYet"),
        };

        /// <summary>Returns the current status, asking GitHub first if the last check is old (or force is set).</summary>
        public static async Task<State> CheckAsync(bool force = false)
        {
            if (!force && DateTime.UtcNow - _lastCheck < Interval) return Status;
            await OneAtATime.WaitAsync();
            try
            {
                if (!force && DateTime.UtcNow - _lastCheck < Interval) return Status;
                _lastCheck = DateTime.UtcNow;
                AvailableRelease = null;

                using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
                if (!response.IsSuccessStatusCode)
                {
                    DebugLogger.Log($"[Update] GitHub answered {(int)response.StatusCode}");
                    return Status = State.Failed;
                }

                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                (Status, AvailableRelease) = ReadRelease(json.RootElement, Installed, RuntimeInformation.ProcessArchitecture);
                DebugLogger.Log($"[Update] installed {Installed}, GitHub tag {json.RootElement.GetProperty("tag_name")}: {Status}");
                return Status;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Update] check failed: {ex.Message}");
                return Status = State.Failed;
            }
            finally { OneAtATime.Release(); }
        }

        internal static async Task<Release?> RepairReleaseAsync()
        {
            using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest");
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return ReadRelease(json.RootElement, Installed, RuntimeInformation.ProcessArchitecture, allowCurrent: true).Item2;
        }

        internal static (State, Release?) ReadRelease(JsonElement release, Version installed, Architecture architecture, bool allowCurrent = false)
        {
            string? tag = release.GetProperty("tag_name").GetString();
            if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version)
                || version.Build < 0 || version.Revision >= 0 || tag != $"v{version}")
                return (State.Failed, null);

            if (version < installed || (version == installed && !allowCurrent)) return (State.UpToDate, null);

            string? platform = architecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null,
            };
            if (platform is null) return (State.MissingInstaller, null);

            string filename = $"ScarlettSetup-{version}-{platform}.exe";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != filename || asset.GetProperty("state").GetString() != "uploaded")
                    continue;

                if (!asset.TryGetProperty("digest", out var digestValue) || digestValue.GetString() is not { } digest
                    || !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71)
                    break;

                if (!digest.Skip(7).All(Uri.IsHexDigit))
                    break;

                long size = asset.GetProperty("size").GetInt64();
                if (size <= 0) break;

                var url = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{filename}");
                return (State.Available, new Release(version, url, Convert.FromHexString(digest.AsSpan(7)), size));
            }

            return (State.MissingInstaller, null);
        }

        private static Task _cleanUp = Task.CompletedTask;

        /// <summary>
        /// Deletes the setup files earlier updates downloaded (about 110 MB each, one per version). Called once at launch,
        /// when the update that used them has finished; a setup that is still running keeps its file locked and is skipped.
        /// </summary>
        public static void CleanUpInstallers()
        {
            _cleanUp = Task.Run(() =>
            {
                try { DeleteInstallers(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path); }
                catch (Exception ex) { DebugLogger.Log($"[Update] cleanup failed: {ex.Message}"); }
            });
        }

        /// <summary>Deletes every ScarlettSetup-*.exe in the folder that isn't in use; returns how many went.</summary>
        internal static int DeleteInstallers(string folder)
        {
            if (!Directory.Exists(folder)) return 0;
            int deleted = 0;
            long bytes = 0;
            foreach (var file in Directory.EnumerateFiles(folder, "ScarlettSetup-*.exe"))
            {
                try
                {
                    long size = new FileInfo(file).Length;
                    File.Delete(file);
                    deleted++;
                    bytes += size;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (deleted > 0) DebugLogger.Log($"[Update] deleted {deleted} old setup file(s), {bytes / (1024 * 1024)} MB");
            return deleted;
        }

        internal static async Task InstallAsync(Release release)
        {
            await _cleanUp; // never race the launch cleanup for the file about to be downloaded
            string path = Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path,
                Path.GetFileName(release.InstallerUrl.LocalPath));
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            try
            {
                using (var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await DownloadAsync(Http, release, file, timeout.Token);

                // Keep the verified file open for reading until Windows starts setup.
                using var installer = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                await VerifyAsync(release, installer, timeout.Token);
                using var process = Process.Start(new ProcessStartInfo(path, "--update") { UseShellExecute = true })
                    ?? throw new InvalidOperationException(L10n.Get("WindowsDidNotStartScarlettSetup"));
                // Setup ends Scarlett itself as it installs, without Scarlett's own close: that is no unclean exit (SafeStart).
                SafeStart.EndRun("Scarlett Setup is updating it");
            }
            catch
            {
                try { File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                throw;
            }
        }

        internal static async Task DownloadAsync(HttpClient client, Release release, Stream file, CancellationToken token)
        {
            using var response = await client.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            using var download = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var buffer = new byte[81920];
            long total = 0;
            int count;
            while ((count = await download.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
            {
                total += count;
                if (total > release.Size) throw new InvalidDataException(L10n.Get("ScarlettSetupIsLargerThanExpected"));
                await file.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
            }
        }

        internal static async Task VerifyAsync(Release release, Stream file, CancellationToken token)
        {
            if (file.Length != release.Size || !(await SHA256.HashDataAsync(file, token)).AsSpan().SequenceEqual(release.Sha256))
                throw new InvalidDataException(L10n.Get("SetupDownloadCouldNotBeVerified"));
        }

        private static HttpClient CreateClient()
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
            return http;
        }
    }
}
