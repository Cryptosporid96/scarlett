using Microsoft.Win32;
using Scarlett.Services.Downloads;
using Scarlett.Services.Power;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Management;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Drivers
{
    /// <summary>A driver kept before an update (Program Files\Scarlett\DriverBackups), which can be put back.</summary>
    internal sealed record KeptDriver(string Name, string Title, string Device, string Version, string ReplacedBy, DateTime? Made);

    /// <summary>
    /// Settings → Updates and about → Drivers on a ROG Ally or Legion Go (design agreed with the user 2026-12-12): once a
    /// day the maker's catalog (ASUS's support API, Lenovo's) and Windows Update's drivers are checked against the drivers
    /// the handheld has. Newer ones are announced with a toast and the dot on Settings and installed only when chosen,
    /// one admin prompt each (<see cref="DriverScripts"/>), never during a game or with one frozen in Quick Resume, only
    /// on the charger at 30% or more. Scarlett never restarts the handheld by itself, and never installs a BIOS: a newer
    /// one is only listed, with the maker's page.
    /// </summary>
    internal static class DriverUpdates
    {
        internal enum State { NotChecked, Checking, UpToDate, Available, Failed }

        private static readonly TimeSpan Interval = TimeSpan.FromDays(1);
        private static readonly HttpClient Http = CreateClient();
        private static readonly SemaphoreSlim OneCheck = new(1, 1);
        private static readonly Lazy<(DriverSource Source, string Model, string Bios)?> Device = new(Detect);
        private static int _installing;

        public static State Status { get; private set; } = State.NotChecked;
        public static IReadOnlyList<DriverOffer> Offers { get; private set; } = Array.Empty<DriverOffer>();
        public static BiosOffer? Bios { get; private set; }
        /// <summary>The handheld's graphics (the AMD display adapter) as the last check found it, for its version on the page.</summary>
        public static InstalledDevice? Graphics { get; private set; }
        public static DateTime? CheckedAt => SettingsStore.Data.DriversCheckedAt;
        /// <summary>The check or the list changed (raised on whatever thread finished the check).</summary>
        public static event Action? Changed;

        /// <summary>A handheld whose maker's catalog Scarlett reads: a ROG Ally or a Legion Go.</summary>
        public static bool Supported => Device.Value != null;
        public static DriverSource? Maker => Device.Value?.Source;
        public static bool Installing => Volatile.Read(ref _installing) != 0;

        /// <summary>
        /// Checks again when the last check is a day old (or <paramref name="force"/>): the maker's catalog, Windows
        /// Update's drivers and the drivers this handheld has. Never throws.
        /// </summary>
        public static async Task<State> CheckAsync(bool force = false)
        {
            if (Device.Value is not { } device) return Status;
            if (!force && Status != State.NotChecked && CheckedAt is { } last && DateTime.UtcNow - last < Interval) return Status;
            await OneCheck.WaitAsync().ConfigureAwait(false);
            try
            {
                if (!force && Status != State.NotChecked && CheckedAt is { } again && DateTime.UtcNow - again < Interval) return Status;
                var previous = Status;
                Status = State.Checking;
                Changed?.Invoke();
                var watch = Stopwatch.StartNew();
                var devicesTask = Task.Run(ReadDevices);
                var windowsTask = Task.Run(ReadWindowsUpdate);
                IReadOnlyList<DriverPackage> maker;
                BiosOffer? bios;
                try { (maker, bios) = await ReadMakerAsync(device).ConfigureAwait(false); }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Drivers] {device.Source} catalog for {device.Model}: {ex.GetType().Name} {ex.Message}");
                    (maker, bios) = (Array.Empty<DriverPackage>(), null);
                }
                var devices = await devicesTask.ConfigureAwait(false);
                var windows = await windowsTask.ConfigureAwait(false);
                if (devices.Count == 0 || (maker.Count == 0 && windows == null))
                {
                    DebugLogger.Log($"[Drivers] check failed: {devices.Count} devices read, {maker.Count} maker drivers, Windows Update {(windows == null ? "not answering" : "answered")}");
                    // A failed check keeps what the last one found.
                    Status = previous is State.Available or State.UpToDate ? previous : State.Failed;
                    return Status;
                }
                Offers = DriverMatching.Match(maker.Concat(windows ?? Array.Empty<DriverPackage>()), devices);
                Graphics = DriverMatching.GraphicsDevice(devices);
                Bios = bios;
                Status = Offers.Count > 0 ? State.Available : State.UpToDate;
                SettingsStore.Data.DriversCheckedAt = DateTime.UtcNow;
                DebugLogger.Log($"[Drivers] checked {device.Source} {device.Model} in {watch.ElapsedMilliseconds} ms: {devices.Count} devices, "
                    + $"{maker.Count} maker drivers, {windows?.Count.ToString() ?? "no"} from Windows Update; offering "
                    + (Offers.Count == 0 ? "nothing" : string.Join("; ", Offers.Select(o => $"{o.Package.Source} {o.Package.Title} {o.Device.Version} → {DriverMatching.ShownVersion(o.Package)}")))
                    + (Graphics != null ? $"; graphics {Graphics.Version}" : "")
                + (bios != null ? $"; BIOS {bios.Installed} → {bios.Version} (link only)" : ""));
                return Status;
            }
            finally
            {
                OneCheck.Release();
                Changed?.Invoke();
            }
        }

        /// <summary>Why a driver can't be installed now (read on the UI thread).</summary>
        public static DriverInstallBlock Block() => DriverMatching.Block(
            gameRunning: PowerService.ForegroundGame != null,
            gameFrozen: QuickResume.HasSuspendedGames,
            pluggedIn: PowerService.Source == PowerSource.Plugged,
            batteryPercent: BatteryPercent(),
            downloading: DownloadManager.ActiveJobs.Any(),
            busy: Installing);

        private static int? BatteryPercent()
        {
            try
            {
                if (Windows.System.Power.PowerManager.BatteryStatus == Windows.System.Power.BatteryStatus.NotPresent) return null;
                return Windows.System.Power.PowerManager.RemainingChargePercent;
            }
            catch { return null; }
        }

        /// <summary>
        /// Downloads (makers' drivers), checks and installs <paramref name="offer"/> with one admin prompt.
        /// <paramref name="progress"/> gets the step: "download" with a fraction, "verify", "approve", "install".
        /// </summary>
        public static async Task<DriverScriptResult> InstallAsync(DriverOffer offer, Action<string, double?> progress, CancellationToken token = default)
        {
            if (Interlocked.Exchange(ref _installing, 1) == 1) return DriverScriptResult.CouldNotStart;
            Changed?.Invoke();
            var run = Guid.NewGuid();
            try
            {
                string? script;
                if (offer.Package.Source == DriverSource.WindowsUpdate)
                    script = DriverScripts.InstallWindowsUpdate(offer, run);
                else
                {
                    var file = await DownloadAsync(offer.Package, f => progress("download", f), token).ConfigureAwait(false);
                    if (file == null) return DriverScriptResult.DownloadFailed;
                    progress("verify", null);
                    string? signer = await Task.Run(() => Authenticode.ValidSigner(file), token).ConfigureAwait(false);
                    if (signer == null) { TryDelete(file); return DriverScriptResult.BadSignature; }
                    if (!DriverScripts.SignerAllowed(signer, offer.Package.Source, offer.Package.Kind))
                    {
                        DebugLogger.Log($"[Drivers] {offer.Package.Title} {offer.Package.Version} is signed by '{DriverScripts.Organisation(signer)}': not one {offer.Package.Source} packages may carry");
                        TryDelete(file);
                        return DriverScriptResult.WrongSigner;
                    }
                    script = DriverScripts.InstallPackage(offer, file, run);
                }
                if (script == null)
                {
                    DebugLogger.Log($"[Drivers] {offer.Package.Title}: a value can't safely go into the install script");
                    return DriverScriptResult.CouldNotStart;
                }
                progress("approve", null);
                var result = await RunAsync(script, run, $"install {offer.Package.Source} {offer.Package.Title} {offer.Package.Version}", () => progress("install", null)).ConfigureAwait(false);
                if (result is DriverScriptResult.Installed or DriverScriptResult.InstalledNeedsRestart)
                {
                    Offers = Offers.Where(o => o.Key != offer.Key).ToList();
                    if (Offers.Count == 0 && Status == State.Available) Status = State.UpToDate;
                    if (offer.Package.Source != DriverSource.WindowsUpdate && offer.Package.Sha256 is { } sha) TryDelete(DownloadPath(sha));
                }
                return result;
            }
            catch (OperationCanceledException) { return DriverScriptResult.Failed; }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] install {offer.Package.Title}: {ex}");
                return DriverScriptResult.Failed;
            }
            finally
            {
                Volatile.Write(ref _installing, 0);
                Changed?.Invoke();
            }
        }

        /// <summary>Puts back a kept driver, with one admin prompt.</summary>
        public static async Task<DriverScriptResult> RollBackAsync(KeptDriver kept, Action started)
        {
            if (Interlocked.Exchange(ref _installing, 1) == 1) return DriverScriptResult.CouldNotStart;
            Changed?.Invoke();
            try
            {
                var run = Guid.NewGuid();
                if (DriverScripts.RollBack(kept.Name, run) is not { } script) return DriverScriptResult.NoBackup;
                return await RunAsync(script, run, $"put back {kept.Device} {kept.Version}", started).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _installing, 0);
                Changed?.Invoke();
            }
        }

        /// <summary>The drivers kept before updates, newest first.</summary>
        public static IReadOnlyList<KeptDriver> Kept()
        {
            var list = new List<KeptDriver>();
            try
            {
                string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DriverScripts.ScarlettFolder, DriverScripts.BackupsFolder);
                if (!Directory.Exists(root)) return list;
                foreach (var dir in Directory.GetDirectories(root))
                {
                    try
                    {
                        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, DriverScripts.BackupManifest)));
                        var r = json.RootElement;
                        string Text(string name) => r.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                        if (Text("infFile").Length == 0) continue;
                        list.Add(new KeptDriver(Path.GetFileName(dir), Text("title"), Text("device"), Text("version"), Text("replacedBy"),
                            DateTime.TryParse(Text("made"), null, System.Globalization.DateTimeStyles.RoundtripKind, out var made) ? made : null));
                    }
                    catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return list.OrderByDescending(k => k.Made).ToList();
        }

        private static async Task<DriverScriptResult> RunAsync(string script, Guid run, string what, Action approved)
        {
            if (ElevatedCommand.Arguments(script) is not { } arguments)
            {
                DebugLogger.Log($"[Drivers] the {what} script ({script.Length} characters) is too long for Windows to start");
                return DriverScriptResult.CouldNotStart;
            }
            int? startError = null, exitCode = null;
            try
            {
                // Off the UI thread: Process.Start waits for the admin prompt.
                using var p = await Task.Run(() => Process.Start(new ProcessStartInfo("powershell.exe", arguments)
                {
                    UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
                })).ConfigureAwait(false);
                if (p == null) startError = -1;
                else
                {
                    approved();
                    await p.WaitForExitAsync().ConfigureAwait(false);
                    exitCode = p.ExitCode;
                }
            }
            catch (System.ComponentModel.Win32Exception ex) { startError = ex.NativeErrorCode; }
            var result = DriverScripts.ResultOf(startError, exitCode);
            var lines = ReadResultFile(run);
            DebugLogger.Log($"[Drivers] {what}: {result}{(exitCode is { } c ? $" (exit {c})" : startError is { } e ? $" (start error {e})" : "")}"
                + (lines.Count > 0 ? " · " + string.Join(", ", lines.Select(kv => $"{kv.Key}={kv.Value}")) : ""));
            return result;
        }

        private static IReadOnlyDictionary<string, string> ReadResultFile(Guid run)
        {
            try
            {
                string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DriverScripts.ScarlettFolder, DriverScripts.ResultsFolder, run.ToString("D") + ".txt");
                return File.Exists(path) ? DriverScripts.ReadResult(File.ReadAllLines(path)) : new Dictionary<string, string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new Dictionary<string, string>(); }
        }

        // ── Reading ────────────────────────────────────────────────────────────────────────────────────────────

        private static async Task<(IReadOnlyList<DriverPackage>, BiosOffer?)> ReadMakerAsync((DriverSource Source, string Model, string Bios) device)
        {
            if (device.Source == DriverSource.Asus)
            {
                var drivers = AsusCatalog.Parse(await Http.GetStringAsync(AsusCatalog.DriversUrl(device.Model)).ConfigureAwait(false));
                BiosOffer? bios = null;
                try { bios = AsusCatalog.Bios(await Http.GetStringAsync(AsusCatalog.BiosUrl(device.Model)).ConfigureAwait(false), device.Bios); }
                catch (Exception ex) { DebugLogger.Log($"[Drivers] ASUS BIOS list: {ex.GetType().Name}"); }
                return (drivers, bios);
            }
            // Lenovo's API answers pages of its own site: Lenovo Legion Toolkit sends that site as the referrer, and so does Scarlett.
            using var request = new HttpRequestMessage(HttpMethod.Get, LenovoCatalog.DriversUrl(device.Model));
            request.Headers.Referrer = new Uri("https://pcsupport.lenovo.com/");
            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            var (lenovo, listed) = LenovoCatalog.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
            return (lenovo, LenovoCatalog.Bios(listed, device.Bios));
        }

        /// <summary>Every device with a driver, with its hardware and compatible IDs (two WMI reads, a few seconds).</summary>
        private static IReadOnlyList<InstalledDevice> ReadDevices()
        {
            try
            {
                var ids = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
                using (var entities = new ManagementObjectSearcher("SELECT PNPDeviceID, HardwareID, CompatibleID FROM Win32_PnPEntity"))
                    foreach (ManagementObject e in entities.Get())
                        using (e)
                        {
                            if (e["PNPDeviceID"] is not string id) continue;
                            var all = new List<string>();
                            if (e["HardwareID"] is string[] hw) all.AddRange(hw);
                            if (e["CompatibleID"] is string[] compatible) all.AddRange(compatible);
                            ids[id] = all;
                        }
                var devices = new List<InstalledDevice>();
                using (var drivers = new ManagementObjectSearcher("SELECT DeviceID, DeviceName, DeviceClass, DriverVersion, InfName FROM Win32_PnPSignedDriver"))
                    foreach (ManagementObject d in drivers.Get())
                        using (d)
                        {
                            if (d["DeviceID"] is not string id || !ids.TryGetValue(id, out var hardware) || hardware.Count == 0) continue;
                            devices.Add(new InstalledDevice(id, d["DeviceName"] as string ?? "", (d["DeviceClass"] as string ?? "").ToUpperInvariant(),
                                d["DriverVersion"] as string, hardware, d["InfName"] as string));
                        }
                return devices;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] reading the installed drivers: {ex.GetType().Name} {ex.Message}");
                return Array.Empty<InstalledDevice>();
            }
        }

        /// <summary>The drivers Windows Update offers this handheld, optional ones too; null when it didn't answer.</summary>
        private static IReadOnlyList<DriverPackage>? ReadWindowsUpdate()
        {
            try
            {
                var type = Type.GetTypeFromProgID("Microsoft.Update.Session");
                if (type == null) return null;
                dynamic session = Activator.CreateInstance(type)!;
                session.ClientApplicationID = "Scarlett";
                dynamic searcher = session.CreateUpdateSearcher();
                searcher.Online = true;
                dynamic result = searcher.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
                var list = new List<DriverPackage>();
                int count = result.Updates.Count;
                for (int i = 0; i < count; i++)
                {
                    dynamic u = result.Updates[i];
                    string title = u.Title ?? "";
                    string driverClass = u.DriverClass ?? "";
                    string hardwareId = u.DriverHardwareID ?? "";
                    if (DriverMatching.WindowsUpdateKind(driverClass) is not { } kind || hardwareId.Length == 0) continue;
                    DateTime? date = null;
                    try { date = (DateTime)u.DriverVerDate; } catch { }
                    long? size = null;
                    try { size = Convert.ToInt64(u.MaxDownloadSize); } catch { }
                    list.Add(new DriverPackage(DriverSource.WindowsUpdate, kind, DriverMatching.WindowsUpdateName(title), DriverMatching.WindowsUpdateVersion(title) ?? "", date,
                        null, null, size, "", NeedsRestart: false, new[] { hardwareId }, UpdateId: (string)u.Identity.UpdateID));
                }
                return list;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Drivers] Windows Update: {ex.GetType().Name} {ex.Message}");
                return null;
            }

        }

        /// <summary>The maker's catalog to read: an Ally's model code ("RC73XA") or a Legion's machine type ("83N0").</summary>
        private static (DriverSource, string, string)? Detect()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS");
                string Read(string name) => key?.GetValue(name) as string ?? "";
                string bios = Read("BIOSVersion");
                if (AllyModel.Current != null || AllyModel.Unrecognized != null)
                {
                    string? code = Code(Read("BaseBoardProduct")) ?? Code(Read("SystemProductName"));
                    if (code != null) return (DriverSource.Asus, code, bios);
                }
                if (LegionModel.Current != null && Regex.IsMatch(Read("SystemProductName").Trim(), "^[0-9A-Z]{4}$"))
                    return (DriverSource.Lenovo, Read("SystemProductName").Trim().ToUpperInvariant(), bios);
            }
            catch (Exception ex) { DebugLogger.Log($"[Drivers] model check failed: {ex.Message}"); }
            return null;

            static string? Code(string text) =>
                Regex.Match(text, @"\bRC7\d[A-Z0-9]*", RegexOptions.IgnoreCase) is { Success: true } m ? m.Value.ToUpperInvariant() : null;
        }

        // ── Downloading ────────────────────────────────────────────────────────────────────────────────────────

        private static string DownloadPath(string sha) =>
            Path.Combine(Windows.Storage.ApplicationData.Current.TemporaryFolder.Path, "Drivers", sha + ".exe");

        /// <summary>The maker's installer, downloaded and its SHA-256 compared with the catalog's; null when it doesn't match.</summary>
        private static async Task<string?> DownloadAsync(DriverPackage package, Action<double?> progress, CancellationToken token)
        {
            if (package.Url is not { } url || package.Sha256 is not { } sha) return null;
            string path = DownloadPath(sha);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path) && await HashAsync(path, token).ConfigureAwait(false) == sha) return path;
            string part = path + ".part";
            try
            {
                using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                // Redirects stay on the maker's host (the catalog's own rule).
                string host = package.Source == DriverSource.Asus ? AsusCatalog.DownloadHost : LenovoCatalog.DownloadHost;
                if (response.RequestMessage?.RequestUri is { } final && (final.Scheme != Uri.UriSchemeHttps || !final.Host.Equals(host, StringComparison.OrdinalIgnoreCase)))
                {
                    DebugLogger.Log($"[Drivers] {package.Title}: the download went to {final.Host}, not {host}");
                    return null;
                }
                long? total = response.Content.Headers.ContentLength ?? package.Size;
                using var sha256 = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using (var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
                await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, useAsync: true))
                {
                    var buffer = new byte[1 << 16];
                    long done = 0, lastShown = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                    {
                        await output.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
                        sha256.AppendData(buffer, 0, read);
                        done += read;
                        if (done - lastShown > 4 << 20) { lastShown = done; progress(total is > 0 ? Math.Min(1, (double)done / total.Value) : null); }
                    }
                }
                string got = Convert.ToHexString(sha256.GetHashAndReset());
                if (got != sha)
                {
                    DebugLogger.Log($"[Drivers] {package.Title} {package.Version}: SHA-256 {got} is not the catalog's {sha}");
                    TryDelete(part);
                    return null;
                }
                File.Move(part, path, overwrite: true);
                return path;
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or TaskCanceledException)
            {
                DebugLogger.Log($"[Drivers] downloading {package.Title} {package.Version}: {ex.GetType().Name} {ex.Message}");
                TryDelete(part);
                return null;
            }
        }

        private static async Task<string> HashAsync(string path, CancellationToken token)
        {
            await using var file = File.OpenRead(path);
            return Convert.ToHexString(await SHA256.HashDataAsync(file, token).ConfigureAwait(false));
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
            client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Scarlett", "1.0"));
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            return client;
        }
    }
}
