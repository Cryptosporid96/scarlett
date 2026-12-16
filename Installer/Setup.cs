using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using Microsoft.Win32;

namespace ScarlettSetup
{
    public enum StepState { Waiting, Working, Done, Failed }

    /// <summary>One line of the install list.</summary>
    public sealed class Step
    {
        public Step(string title, double weight) { Title = title; Weight = weight; }
        public string Title { get; }
        public double Weight { get; }
        public StepState State { get; set; }
        public string Detail { get; set; } = "Waiting";
    }

    /// <summary>
    /// Installs Scarlett from the packages embedded in this exe: trusts the signing certificate, installs the framework
    /// packages that are missing, then Scarlett and the Command Center widget. Package work goes through Windows PowerShell's
    /// Add-AppxPackage, the same path the old Install.ps1 used.
    /// </summary>
    public sealed class Setup
    {
        public const string FamilyName = "Scarlett_yzt3y8c8yzts0";
        /// <summary>Scarlett's package needs Windows 11 24H2 build 26100.7019 (its manifest MinVersion) or any later build.</summary>
        public const int MinimumBuild = 26100, MinimumUpdate = 7019;
        private const int HandheldDeviceForm = 46;
        /// <summary>Starts setup's admin helper: trusts the certificate and/or holds Developer Mode on (see <see cref="RunElevatedHelper"/>).</summary>
        internal const string ElevatedArgument = "--elevated";

        public static readonly string LogPath = Path.Combine(Path.GetTempPath(), "ScarlettSetup.log");

        public Step Certificate { get; } = new Step("Trust Scarlett’s signing certificate", 15);
        public Step Frameworks { get; } = new Step("Windows App Runtime and other frameworks", 20);
        public Step App { get; } = new Step("Scarlett", 55);
        public Step Widget { get; } = new Step("Scarlett Command Center (Game Bar widget)", 10);
        public IReadOnlyList<Step> Steps => new[] { Certificate, Frameworks, App, Widget };

        /// <summary>Raised (on a worker thread) whenever a step or the overall progress changes.</summary>
        public event Action Changed;

        /// <summary>0–1 across all steps.</summary>
        public double Progress { get; private set; }

        public bool WasUpdate { get; private set; }

        /// <summary>Developer Mode as it was before setup started (setup only turns it on for the Scarlett step).</summary>
        private readonly bool DeveloperModeWasOn = DeveloperModeOn;

        private string _work;

        // ── Checks shown before installing ──────────────────────────────────────

        public static int WindowsBuild
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return int.TryParse(key?.GetValue("CurrentBuildNumber") as string, out int b) ? b : Environment.OSVersion.Version.Build;
            }
        }

        /// <summary>The update number after the build (26100.<b>7019</b>).</summary>
        public static int WindowsUpdate
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                    return key?.GetValue("UBR") is int ubr ? ubr : 0;
            }
        }

        /// <summary>
        /// True when Windows can install Scarlett's package. The build alone isn't enough: 24H2 is build 26100 from its
        /// first release, but Windows refuses the package until update 7019, at the Scarlett step of the install.
        /// </summary>
        public static bool WindowsSupported => WindowsBuild > MinimumBuild || (WindowsBuild == MinimumBuild && WindowsUpdate >= MinimumUpdate);

        public static string WindowsVersionText
        {
            get
            {
                using (var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    string display = key?.GetValue("DisplayVersion") as string;
                    object ubr = key?.GetValue("UBR");
                    return $"Version {display ?? "?"}, build {WindowsBuild}{(ubr != null ? "." + ubr : "")}";
                }
            }
        }

        [DllImport("api-ms-win-gaming-experience-l1-1-0.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsGamingFullScreenExperienceSupported();

        /// <summary>True when Xbox mode exists on this PC at all.</summary>
        public static bool XboxModeAvailable
        {
            get { try { return IsGamingFullScreenExperienceSupported(); } catch { return false; } }
        }

        /// <summary>True for the handheld edition of Xbox mode, the one that allows a custom home app.</summary>
        public static bool XboxModeHandheldEdition
        {
            get
            {
                try
                {
                    using (var oem = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\OEM"))
                        return oem?.GetValue("DeviceForm") is int form && form == HandheldDeviceForm;
                }
                catch { return false; }
            }
        }

        // ── Install ─────────────────────────────────────────────────────────────

        public async Task RunAsync()
        {
            Log($"==== Scarlett setup {DateTime.Now:yyyy-MM-dd HH:mm:ss}, Windows {WindowsVersionText}");
            try
            {
                await Task.Run(() =>
                {
                    Unpack();
                    // One Windows approval covers both admin jobs: trusting the certificate, and Developer Mode while
                    // Scarlett itself installs (released again right after that step, or if setup stops).
                    using (StartElevatedHelper())
                    {
                        InstallFrameworks();
                        WasUpdate = InstalledVersion("Scarlett") != null;
                        InstallPackage(App, "Scarlett_*.msix");
                    }
                    InstallPackage(Widget, "ScarlettWidget_*.msix");
                    Progress = 1;
                    Changed?.Invoke();
                });
            }
            finally
            {
                try { if (_work != null) Directory.Delete(_work, true); } catch { }
            }
        }

        private void Unpack()
        {
            Begin(Certificate, "Unpacking…");
            using (var zip = OpenPayload())
            {
                _work = Path.Combine(Path.GetTempPath(), "ScarlettSetup-" + Guid.NewGuid().ToString("N").Substring(0, 8));
                zip.ExtractToDirectory(_work);
            }
            Log("unpacked to " + _work);
        }

        // ── Developer Mode ──────────────────────────────────────────────────────
        //
        // Scarlett declares Microsoft's gamingHome custom capability (that's what lists it under Xbox mode → Choose home
        // app). Its descriptor (CustomCapability.SCCD) isn't signed by Microsoft, and Windows only accepts an unsigned one
        // while Developer Mode is on; without it, installing Scarlett fails with "invalid catalog" (0x80073CF6). Windows
        // checks it only when the package is installed: Scarlett stays a home app after Developer Mode is turned off
        // again. So setup turns it on just for the Scarlett step and puts it back right after (as AnyFSE does).

        private const string DeveloperModeKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\AppModelUnlock";
        private const string DeveloperModeValue = "AllowDevelopmentWithoutDevLicense";

        public static bool DeveloperModeOn
        {
            get
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var key = hklm.OpenSubKey(DeveloperModeKey))
                    return key?.GetValue(DeveloperModeValue) is int on && on == 1;
            }
        }

        /// <summary>Sets the value (admin only); null removes it, as on a PC where Developer Mode was never touched.</summary>
        private static void SetDeveloperMode(int? value)
        {
            using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = hklm.CreateSubKey(DeveloperModeKey, true))
            {
                if (value is int v) key.SetValue(DeveloperModeValue, v, RegistryValueKind.DWord);
                else key.DeleteValue(DeveloperModeValue, false);
            }
        }

        // ── Admin helper ────────────────────────────────────────────────────────

        /// <summary>
        /// Starts the admin helper when anything needs admin rights, behind one Windows approval. Returns null when nothing
        /// does. Disposing it lets the helper put Developer Mode back and waits for that.
        /// </summary>
        private IDisposable StartElevatedHelper()
        {
            bool needCertificate, needDeveloperMode = !DeveloperModeOn;
            using (var cert = ReadEmbeddedCertificate()) needCertificate = !IsCertificateTrusted(cert);
            if (!needCertificate && !needDeveloperMode)
            {
                Finish(Certificate, "Already trusted");
                return null;
            }

            Begin(Certificate, "Waiting for Windows approval…");
            string id = Guid.NewGuid().ToString("N");
            var ready = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\ScarlettSetup.Ready." + id);
            var done = new EventWaitHandle(false, EventResetMode.ManualReset, @"Local\ScarlettSetup.Done." + id);
            Process helper;
            try
            {
                helper = Process.Start(new ProcessStartInfo(Assembly.GetExecutingAssembly().Location,
                    $"{ElevatedArgument} {id} {Process.GetCurrentProcess().Id} {(needCertificate ? 1 : 0)} {(needDeveloperMode ? 1 : 0)}")
                {
                    UseShellExecute = true,
                    Verb = "runas",
                });
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                ready.Dispose(); done.Dispose();
                throw new SetupException("Windows approval was cancelled. Setup needs it to trust Scarlett’s signing certificate"
                    + (needDeveloperMode ? " and to turn on Developer Mode while Scarlett installs." : "."));
            }

            var session = new HelperSession(helper, ready, done);
            try
            {
                while (!ready.WaitOne(200))
                    if (helper == null || helper.HasExited) break;
                if (needCertificate)
                    using (var cert = ReadEmbeddedCertificate())
                        if (!IsCertificateTrusted(cert)) throw new SetupException("Windows couldn’t trust Scarlett’s signing certificate.");
                if (needDeveloperMode && !DeveloperModeOn)
                    throw new SetupException("Setup couldn’t turn on Developer Mode, which Windows needs while Scarlett installs. "
                        + "Turn it on in Settings › System › For developers, run setup again, and turn it off afterwards if you like.");
                Finish(Certificate, needCertificate ? "Done" : "Already trusted");
                return session;
            }
            catch
            {
                session.Dispose();
                throw;
            }
        }

        private sealed class HelperSession : IDisposable
        {
            private readonly Process _helper;
            private readonly EventWaitHandle _ready, _done;
            public HelperSession(Process helper, EventWaitHandle ready, EventWaitHandle done) { _helper = helper; _ready = ready; _done = done; }

            public void Dispose()
            {
                _done.Set();
                try { _helper?.WaitForExit(30000); } catch { }
                _helper?.Dispose();
                _ready.Dispose();
                _done.Dispose();
            }
        }

        /// <summary>
        /// The admin helper (setup started again with admin rights). Arguments: id, setup's process id, trust the
        /// certificate (1/0), hold Developer Mode on (1/0). It holds Developer Mode on until setup signals it's done,
        /// closes, or 30 minutes pass, then puts back exactly what was there before.
        /// </summary>
        internal static int RunElevatedHelper(string[] args)
        {
            string id = args[1];
            int parentId = int.Parse(args[2]);
            bool trust = args[3] == "1", developerMode = args[4] == "1";
            bool changedDeveloperMode = false;
            int? previous = null;
            try
            {
                if (trust) InstallEmbeddedCertificate();
                if (developerMode)
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                    using (var key = hklm.OpenSubKey(DeveloperModeKey))
                        previous = key?.GetValue(DeveloperModeValue) as int?;
                    SetDeveloperMode(1);
                    changedDeveloperMode = true;
                    Log($"Developer Mode on while Scarlett installs (was {(previous?.ToString() ?? "not set")})");
                }

                using (var ready = EventWaitHandle.OpenExisting(@"Local\ScarlettSetup.Ready." + id))
                using (var done = EventWaitHandle.OpenExisting(@"Local\ScarlettSetup.Done." + id))
                {
                    ready.Set();
                    Process parent = null;
                    try { parent = Process.GetProcessById(parentId); } catch { }
                    var started = Stopwatch.StartNew();
                    while (!done.WaitOne(500))
                        if (parent == null || parent.HasExited || started.Elapsed > TimeSpan.FromMinutes(30)) break;
                }
                return 0;
            }
            catch (Exception ex)
            {
                Log("Admin helper failed: " + ex);
                return 1;
            }
            finally
            {
                if (changedDeveloperMode)
                {
                    try { SetDeveloperMode(previous); Log($"Developer Mode put back ({(previous?.ToString() ?? "not set")})"); }
                    catch (Exception ex) { Log("Couldn't put Developer Mode back: " + ex); }
                }
            }
        }

        private static ZipArchive OpenPayload()
        {
            Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.zip");
            if (payload == null) throw new SetupException("This copy of the installer has no packages inside it. Download it again from the Scarlett releases page.");
            return new ZipArchive(payload, ZipArchiveMode.Read);
        }

        private static X509Certificate2 ReadEmbeddedCertificate()
        {
            using (var zip = OpenPayload())
            using (var bytes = new MemoryStream())
            {
                var entry = zip.GetEntry("Scarlett.cer") ?? throw new SetupException("The installer is missing its signing certificate.");
                using (var certificate = entry.Open()) certificate.CopyTo(bytes);
                return new X509Certificate2(bytes.ToArray());
            }
        }

        private static bool IsCertificateTrusted(X509Certificate2 cert)
        {
            using (var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadOnly);
                return store.Certificates.Find(X509FindType.FindByThumbprint, cert.Thumbprint, false).Count > 0;
            }
        }

        internal static void InstallEmbeddedCertificate()
        {
            using (var cert = ReadEmbeddedCertificate())
            using (var store = new X509Store(StoreName.TrustedPeople, StoreLocation.LocalMachine))
            {
                store.Open(OpenFlags.ReadWrite);
                store.Add(cert);
                Log($"certificate {cert.Subject} {cert.Thumbprint}: added");
            }
        }

        private void InstallFrameworks()
        {
            string dir = Path.Combine(_work, "Dependencies");
            var deps = Directory.Exists(dir)
                ? Directory.GetFiles(dir).Where(f => f.EndsWith(".appx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".msix", StringComparison.OrdinalIgnoreCase)).ToArray()
                : new string[0];
            int installed = 0;
            for (int i = 0; i < deps.Length; i++)
            {
                var id = ReadIdentity(deps[i]);
                Begin(Frameworks, $"Checking {i + 1} of {deps.Length}…", (double)i / Math.Max(1, deps.Length));
                Version have = InstalledVersion(id.Name, id.Architecture);
                if (have != null && have >= id.Version) { Log($"{id.Name} {id.Version}: have {have}, skipped"); continue; }

                Begin(Frameworks, $"Installing {id.Name}…", (double)i / Math.Max(1, deps.Length));
                string result = AddPackage(deps[i], forceShutdown: false);
                if (result == null) installed++;
                else if (result.Contains("0x80073D06")) Log($"{id.Name}: newer version present");
                else if (result.Contains("0x80073D02")) Log($"{id.Name}: in use by another app, keeping the installed one");
                else throw new SetupException($"Couldn’t install {id.Name}.", result);
            }
            Finish(Frameworks, installed == 0 ? "Already installed" : $"Installed {installed}");
        }

        private void InstallPackage(Step step, string pattern)
        {
            string file = Directory.GetFiles(_work, pattern).FirstOrDefault();
            if (file == null) throw new SetupException($"The installer is missing {pattern}. Download it again.");
            var id = ReadIdentity(file);
            Version before = InstalledVersion(id.Name);
            if (before != null && IsDeveloperBuild(id.Name))
                throw new SetupException($"A developer build of {step.Title} is installed. Remove it first (Settings › Apps), then run setup again.");

            Begin(step, (before == null ? "Installing" : "Updating") + (step == App && !DeveloperModeWasOn ? " (Developer Mode on for a moment)…" : "…"), 0.1);
            string result = AddPackage(file, forceShutdown: true);
            if (result != null)
            {
                if (result.Contains("0x80073D06"))
                    throw new SetupException($"A newer version of {step.Title} ({before}) is already installed.", result);
                if (result.Contains("0x80073CFD"))
                    throw new SetupException($"{step.Title} needs a newer version of Windows ({MinimumBuild}.{MinimumUpdate} or later; this PC has {WindowsVersionText}). Install the latest updates in Settings › Windows Update, then run setup again.", result);
                throw new SetupException($"Couldn’t install {step.Title}.", result);
            }
            Finish(step, before == null ? "Installed" : before == id.Version ? "Reinstalled" : $"Updated from {Display(before)}");
        }

        // ── Helpers ─────────────────────────────────────────────────────────────

        private void Begin(Step step, string detail, double fraction = 0)
        {
            step.State = StepState.Working;
            step.Detail = detail;
            Progress = Steps.TakeWhile(s => s != step).Sum(s => s.Weight) / Steps.Sum(s => s.Weight)
                     + step.Weight * fraction / Steps.Sum(s => s.Weight);
            Changed?.Invoke();
        }

        private void Finish(Step step, string detail)
        {
            step.State = StepState.Done;
            step.Detail = detail;
            Progress = Steps.TakeWhile(s => s != step).Sum(s => s.Weight) / Steps.Sum(s => s.Weight) + step.Weight / Steps.Sum(s => s.Weight);
            Changed?.Invoke();
        }

        public void Fail(string detail)
        {
            var step = Steps.FirstOrDefault(s => s.State == StepState.Working);
            if (step != null) { step.State = StepState.Failed; step.Detail = detail; }
            Changed?.Invoke();
        }

        /// <summary>"0.2.8" for a stable release (X.Y.Z.0), "0.2.8.1" for an experimental build.</summary>
        public static string Display(Version version) => version.Revision > 0 ? version.ToString(4) : version.ToString(3);

        private sealed class Identity { public string Name; public Version Version; public string Architecture; }

        private static Identity ReadIdentity(string package)
        {
            using (var zip = ZipFile.OpenRead(package))
            {
                var entry = zip.GetEntry("AppxManifest.xml") ?? throw new SetupException($"{Path.GetFileName(package)} is damaged. Download the installer again.");
                var doc = new XmlDocument();
                using (var s = entry.Open()) doc.Load(s);
                var identity = doc.DocumentElement.ChildNodes.OfType<XmlElement>().First(e => e.LocalName == "Identity");
                return new Identity
                {
                    Name = identity.GetAttribute("Name"),
                    Version = Version.Parse(identity.GetAttribute("Version")),
                    Architecture = identity.GetAttribute("ProcessorArchitecture"),
                };
            }
        }

        private static Version InstalledVersion(string name, string architecture = null)
        {
            string filter = architecture == null ? "" : $" | Where-Object {{ \"$($_.Architecture)\" -eq {Quote(architecture)} }}";
            var (_, output) = PowerShell($"Get-AppxPackage -Name {Quote(name)}{filter} | ForEach-Object {{ $_.Version.ToString() }}");
            return output.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => Version.TryParse(l.Trim(), out var v) ? v : null)
                .Where(v => v != null).OrderByDescending(v => v).FirstOrDefault();
        }

        private static bool IsDeveloperBuild(string name)
        {
            var (_, output) = PowerShell($"Get-AppxPackage -Name {Quote(name)} | ForEach-Object {{ $_.IsDevelopmentMode }}");
            return output.IndexOf("True", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>Installs a package; null on success, otherwise the error text.</summary>
        private static string AddPackage(string path, bool forceShutdown)
        {
            var (_, output) = PowerShell(
                "$ErrorActionPreference = 'Stop'; try { Add-AppxPackage -Path " + Quote(path) + (forceShutdown ? " -ForceApplicationShutdown" : "") +
                "; 'SCARLETT-OK' } catch { 'SCARLETT-ERR ' + $_.Exception.Message }");
            if (output.Contains("SCARLETT-OK")) return null;
            int i = output.IndexOf("SCARLETT-ERR ", StringComparison.Ordinal);
            return i >= 0 ? output.Substring(i + 13).Trim() : output.Trim();
        }

        private static string Quote(string s) => "'" + s.Replace("'", "''") + "'";

        private static (int code, string output) PowerShell(string script)
        {
            Log("> " + script);
            string encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
            var psi = new ProcessStartInfo(
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"WindowsPowerShell\v1.0\powershell.exe"),
                "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + encoded)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
            };
            using (var p = Process.Start(psi))
            {
                var stderr = p.StandardError.ReadToEndAsync();
                string stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                string all = stdout + stderr.Result;
                Log(all.TrimEnd());
                return (p.ExitCode, all);
            }
        }

        public static void Log(string line)
        {
            try { File.AppendAllText(LogPath, line + Environment.NewLine); } catch { }
        }

        // ── After installing ────────────────────────────────────────────────────

        /// <summary>Opens a file, protocol or packaged app through the Windows shell.</summary>
        public static void OpenAsUser(string target)
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", target) { UseShellExecute = false }); }
            catch (Exception ex) { Log("open failed: " + ex.Message); }
        }

        /// <summary>
        /// Scarlett sets this event once its window is on screen (see Scarlett's App.SignalSetupShown), so setup can stay
        /// in front until then instead of dropping the user back to whatever was behind it.
        /// </summary>
        private const string ShownEventName = @"Local\Scarlett.Shown";

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        private const int AnyProcess = -1; // ASFW_ANY

        /// <summary>
        /// Opens Scarlett and waits until it shows a window (or the timeout passes). Setup is in the foreground, so it can
        /// hand Scarlett the right to take the foreground; without that, Windows (and Xbox mode) may keep it behind.
        /// </summary>
        public static async Task<bool> LaunchScarlettAndWaitAsync(TimeSpan timeout)
        {
            using (var shown = new EventWaitHandle(false, EventResetMode.ManualReset, ShownEventName))
            {
                shown.Reset();
                AllowSetForegroundWindow(AnyProcess);
                OpenAsUser($"shell:AppsFolder\\{FamilyName}!App");
                Log("waiting for Scarlett's window");

                var started = Stopwatch.StartNew();
                while (started.Elapsed < timeout)
                {
                    if (shown.WaitOne(0)) { Log($"Scarlett signalled after {started.ElapsedMilliseconds} ms"); return true; }
                    // Older builds don't set the event: a visible Scarlett window counts too, after a short grace period.
                    if (started.Elapsed > TimeSpan.FromSeconds(3) && ScarlettWindowVisible()) { Log($"Scarlett window seen after {started.ElapsedMilliseconds} ms"); return true; }
                    AllowSetForegroundWindow(AnyProcess);
                    await Task.Delay(200);
                }
                Log("Scarlett didn't show a window in time");
                return false;
            }
        }

        private static bool ScarlettWindowVisible()
        {
            foreach (var p in Process.GetProcessesByName("Scarlett"))
            {
                using (p)
                {
                    try { if (p.MainWindowHandle != IntPtr.Zero && IsWindowVisible(p.MainWindowHandle)) return true; }
                    catch { }
                }
            }
            return false;
        }

        public static void OpenXboxModeSettings() => OpenAsUser("ms-settings:gaming-fullscreen");
    }

    public sealed class SetupException : Exception
    {
        public SetupException(string message, string details = null) : base(message) { Details = details; }
        public string Details { get; }
    }
}
