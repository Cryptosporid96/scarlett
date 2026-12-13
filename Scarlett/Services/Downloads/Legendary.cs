using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Scarlett.Models;

namespace Scarlett.Services.Downloads
{
    /// <summary>
    /// Wrapper around Legendary (github.com/legendary-gl/legendary, GPL-3.0), an open-source Epic Games client.
    /// Scarlett installs and runs a verified release separately from the official Epic launcher.
    /// </summary>
    public static class Legendary
    {
        private const string Version = "0.21.1";
        public const string LoginUrl = "https://legendary.gl/epiclogin";

        /// <summary>Epic's page that returns a one-time authorization code for the launcher's client once you're signed in.</summary>
        public const string CodeRedirectUrl = "https://www.epicgames.com/id/api/redirect";

        /// <summary>Epic's own sign-in page, sending you to <see cref="CodeRedirectUrl"/> afterwards (what legendary.gl/epiclogin redirects to).</summary>
        public static readonly Uri EmbeddedLoginUri = new("https://www.epicgames.com/id/login?redirectUrl="
            + Uri.EscapeDataString(CodeRedirectUrl + "?clientId=34a02cf8f4414e29b15921876da36f9a&responseType=code"));

        /// <summary>
        /// True when the Epic Games Launcher on this device remembers a sign-in that <see cref="TryImportLauncherLoginAsync"/> can take over.
        /// </summary>
        public static bool LauncherSignInFound
        {
            get
            {
                try
                {
                    var ini = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        @"EpicGamesLauncher\Saved\Config\Windows\GameUserSettings.ini");
                    if (!File.Exists(ini)) return false;
                    bool rememberMe = false;
                    foreach (var raw in File.ReadLines(ini))
                    {
                        var line = raw.Trim();
                        if (line.StartsWith('[')) rememberMe = line.Equals("[RememberMe]", StringComparison.OrdinalIgnoreCase);
                        else if (rememberMe && line.StartsWith("Data=", StringComparison.OrdinalIgnoreCase) && line.Length > 20) return true;
                    }
                }
                catch { }
                return false;
            }
        }
        private static bool IsArm => RuntimeInformation.OSArchitecture == Architecture.Arm64;

        private static readonly string ToolsDir = Path.Combine(ApplicationData.Current.LocalFolder.Path, "tools");
        public static string Exe => Path.Combine(ToolsDir, $"legendary-{Version}.exe");
        public static bool IsInstalled => File.Exists(Exe) || File.Exists(Path.Combine(ToolsDir, "legendary.exe"));
        private static readonly SemaphoreSlim DownloadLock = new(1, 1);

        public static string InstallBase => SettingsStore.Clean(SettingsStore.Data.EpicInstallPath) ?? @"C:\Games\Epic";

        public static async Task EnsureInstalledAsync()
        {
            if (File.Exists(Exe)) return;
            await DownloadLock.WaitAsync();
            try
            {
                if (File.Exists(Exe)) return;
                Directory.CreateDirectory(ToolsDir);
                DebugLogger.Log("[Legendary] downloading legendary.exe");
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
                http.DefaultRequestHeaders.UserAgent.ParseAdd("Scarlett-Launcher/1.0");
                var arch = IsArm ? "arm64" : "x64";
                var bytes = await http.GetByteArrayAsync(
                    $"https://github.com/legendary-gl/legendary/releases/download/{Version}/legendary_windows_{arch}.exe");
                var expected = IsArm
                    ? "5ca178d75713cb92ee24daa5df1905c75f05b8b403383669ca7aa32a5809fba3"
                    : "6be77857dc0a6dd33ea7442ce8b5291944ec6da53757f81ca95b57ce794baf5b";
                if (!Convert.ToHexString(SHA256.HashData(bytes)).Equals(expected, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The Legendary download could not be verified.");
                await File.WriteAllBytesAsync(Exe + ".tmp", bytes);
                File.Move(Exe + ".tmp", Exe, overwrite: true);
            }
            finally { DownloadLock.Release(); }
        }

        /// <summary>Run legendary with arguments; returns the exit code and stdout when it is 0, stderr otherwise.</summary>
        public static async Task<(int Code, string Output)> RunAsync(string args, CancellationToken ct = default, Action<string>? onLine = null)
        {
            var (code, stdout, stderr) = await RunFullAsync(args, ct, onLine);
            return (code, code == 0 ? stdout : stderr);
        }

        /// <summary>
        /// Run legendary with arguments; returns the exit code with both outputs. Legendary (and the workers it starts)
        /// is tied to Scarlett's lifetime, so it never keeps downloading, or holds its install lock, after Scarlett is gone.
        /// </summary>
        private static async Task<(int Code, string Stdout, string Stderr)> RunFullAsync(string args, CancellationToken ct = default, Action<string>? onLine = null)
        {
            await EnsureInstalledAsync();
            var psi = new ProcessStartInfo(Exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            using var p = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            void Line(StringBuilder output, string? l)
            {
                if (l == null) return;
                output.AppendLine(l);
                onLine?.Invoke(l);
            }
            p.OutputDataReceived += (_, e) => Line(stdout, e.Data);
            p.ErrorDataReceived += (_, e) => Line(stderr, e.Data);
            p.Start();
            ChildProcessJob.Add(p, "legendary");
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            using (ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } }))
                await p.WaitForExitAsync();
            ct.ThrowIfCancellationRequested();
            return (p.ExitCode, stdout.ToString(), stderr.ToString());
        }

        /// <summary>True when signed in to Epic.</summary>
        public static async Task<bool> IsSignedInAsync()
        {
            if (!IsInstalled) return false;
            var (code, output) = await RunAsync("status --json");
            if (code != 0) return false;
            try
            {
                using var doc = JsonDocument.Parse(output);
                var account = doc.RootElement.GetProperty("account").GetString();
                return !string.IsNullOrEmpty(account) && !account.Contains("not logged in", StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        /// <summary>Try reusing the Epic Games Launcher's sign-in; returns true on success.</summary>
        public static async Task<bool> TryImportLauncherLoginAsync()
        {
            var (code, _) = await RunAsync("-y auth --import");
            DebugLogger.Log($"[Legendary] auth --import exit {code}");
            return code == 0 && await IsSignedInAsync();
        }

        public static async Task<bool> SignInWithCodeAsync(string authorizationCode)
        {
            if (!Regex.IsMatch(authorizationCode, @"\A[A-Za-z0-9_-]{16,512}\z")) return false;
            var (code, _) = await RunAsync($"auth --code {authorizationCode}");
            DebugLogger.Log($"[Legendary] auth --code exit {code}");
            return code == 0 && await IsSignedInAsync();
        }

        private static readonly Regex ProgressLine = new(@"Progress:\s*([\d.]+)%", RegexOptions.Compiled);
        private static readonly Regex DownloadedLine = new(@"Downloaded:\s*([\d.]+)\s*(\w+)", RegexOptions.Compiled);
        private static readonly Regex SpeedLine = new(@"\+ Download\s*-\s*([\d.]+)\s*(\w+)/s", RegexOptions.Compiled);
        private static readonly Regex SizeLine = new(@"Download size:\s*([\d.]+)\s*(\w+)", RegexOptions.Compiled);

        /// <summary>Install (or resume installing) a game, reporting progress.</summary>
        public static async Task InstallAsync(string appName, DownloadJob job, Action report, CancellationToken ct)
        {
            Directory.CreateDirectory(InstallBase);
            var (code, stdout, stderr) = await RunFullAsync($"-y install {appName} --base-path \"{InstallBase}\" --skip-sdl", ct, line =>
            {
                Match m;
                if ((m = ProgressLine.Match(line)).Success)
                {
                    job.Progress = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 100;
                    job.State = DownloadState.Downloading;
                    if (job.BytesTotal > 0) job.BytesDone = (long)(job.Progress * job.BytesTotal);
                    report();
                }
                else if (LegendaryStatus.TryTotals(line, out long downloaded, out long written))
                {
                    // Raw network bytes and decompressed bytes on disk, for download mode's power log.
                    job.DownloadedBytes = downloaded;
                    job.WrittenBytes = written;
                    job.BytesKind = "epic download bytes";
                }
                else if (LegendaryStatus.TryNetwork(line, out double raw, out double decompressed))
                {
                    job.BytesPerSecond = raw;
                    job.StoreRates = (raw, decompressed, job.StoreRates?.DiskWrite ?? 0);
                }
                else if (LegendaryStatus.TryDiskWrite(line, out double disk))
                    job.StoreRates = (job.StoreRates?.Raw ?? 0, job.StoreRates?.Decompressed ?? 0, disk);
                else if ((m = SpeedLine.Match(line)).Success)
                    job.BytesPerSecond = ToBytes(m.Groups[1].Value, m.Groups[2].Value);
                else if ((m = SizeLine.Match(line)).Success)
                    job.BytesTotal = (long)ToBytes(m.Groups[1].Value, m.Groups[2].Value);
                else if (line.Contains("Finished download", StringComparison.OrdinalIgnoreCase) || line.Contains("Running", StringComparison.Ordinal) && line.Contains("prerequisite"))
                {
                    job.State = DownloadState.Installing;
                    report();
                }
            });
            // Exit code 0 isn't proof: legendary also exits with 0 when another legendary holds its install lock.
            string? installed = ReadInstalledJson();
            if (LegendaryInstallCheck.Failure(code, stdout, stderr, installed, appName, Directory.Exists) is string failure)
            {
                DebugLogger.Log($"[Legendary] install {appName} exit {code}, not installed: {failure}");
                throw new InstallFailedException(failure == LegendaryInstallCheck.DiskSpace(stdout, stderr) ? DownloadFailure.DiskSpace : DownloadFailure.Other, failure);
            }
            job.State = DownloadState.Installing;
            report();
        }

        private static double ToBytes(string value, string unit)
        {
            double v = double.Parse(value, CultureInfo.InvariantCulture);
            return unit.ToUpperInvariant() switch
            {
                "KIB" or "KB" => v * 1024,
                "MIB" or "MB" => v * 1024 * 1024,
                "GIB" or "GB" => v * 1024 * 1024 * 1024,
                _ => v,
            };
        }

        /// <summary>Owned Epic games (more accurate than the launcher's cache) when signed in.</summary>
        internal static async Task<List<LegendaryOwned.Entry>> OwnedAsync()
        {
            var (code, output) = await RunAsync("list-games --json");
            if (code != 0) throw new InvalidOperationException(L10n.Get("EpicLibraryCouldNotBeLoaded"));
            return LegendaryOwned.Parse(output);
        }

        /// <summary>Legendary's installed.json as text: the games it has installed or taken over from the old Epic launcher. Null when there is none or it can't be read.</summary>
        internal static string? ReadInstalledJson()
        {
            try
            {
                var file = Path.Combine(ConfigDir, "installed.json");
                return File.Exists(file) ? File.ReadAllText(file) : null;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Legendary] installed.json unreadable: {ex.Message}");
                return null;
            }
        }

        /// <summary>Legendary's settings folder (installed.json, user.json).</summary>
        public static string ConfigDir => Environment.GetEnvironmentVariable("LEGENDARY_CONFIG_PATH")
            ?? Path.Combine(Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config"), "legendary");

        public static List<Game> InstalledGames()
        {
            var file = Path.Combine(ConfigDir, "installed.json");
            var games = new List<Game>();
            if (!File.Exists(file) || !IsInstalled) return games;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                foreach (var entry in doc.RootElement.EnumerateObject())
                {
                    var item = entry.Value;
                    if (item.TryGetProperty("is_dlc", out var dlc) && dlc.ValueKind == JsonValueKind.True) continue;
                    if (!item.TryGetProperty("install_path", out var path) || path.GetString() is not { Length: > 0 } folder ||
                        !Directory.Exists(folder) || !item.TryGetProperty("title", out var title) ||
                        title.GetString() is not { Length: > 0 } name) continue;
                    games.Add(new Game
                    {
                        Key = "epic:" + entry.Name,
                        Source = GameSource.Epic,
                        SourceId = entry.Name,
                        Name = name,
                        InstallDir = folder,
                        LaunchKind = LaunchKind.Exe,
                        LaunchTarget = Exe,
                        Added = new DateTimeOffset(Directory.GetCreationTimeUtc(folder)).ToUnixTimeSeconds(),
                    });
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Legendary] installed games scan failed: {ex.GetType().Name}"); }
            return games;
        }
    }

    /// <summary>Epic games installed through Legendary.</summary>
    internal sealed class EpicInstaller : IInstaller
    {
        public bool CanPause => true;
        private CancellationTokenSource? _run;
        private volatile bool _paused;

        public async Task RunAsync(DownloadJob job, Action report, CancellationToken ct)
        {
            job.State = DownloadState.Starting;
            job.Message = L10n.Get("PreparingTheEpicDownloader");
            report();
            await Legendary.EnsureInstalledAsync();
            if (!await Legendary.IsSignedInAsync() && !(Legendary.LauncherSignInFound && await Legendary.TryImportLauncherLoginAsync()))
                throw new InvalidOperationException(L10n.Get("SignInToEpicGamesInScarlettSettings"));

            while (true)
            {
                _run = CancellationTokenSource.CreateLinkedTokenSource(ct);
                try
                {
                    await Legendary.InstallAsync(job.Item.Id, job, report, _run.Token);
                    return;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // Paused: legendary resumes where it left off when started again.
                    while (_paused) await Task.Delay(500, ct);
                }
            }
        }

        public void Pause(DownloadJob job) { _paused = true; _run?.Cancel(); }
        public void Resume(DownloadJob job) => _paused = false; // the RunAsync loop restarts legendary
        public void Cancel(DownloadJob job) => _run?.Cancel();
    }
}
