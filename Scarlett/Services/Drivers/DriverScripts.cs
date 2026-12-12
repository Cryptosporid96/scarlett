using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Drivers
{
    /// <summary>How an elevated driver script ended.</summary>
    internal enum DriverScriptResult
    {
        Installed, InstalledNeedsRestart, Declined, CouldNotStart,
        UnsafeFolder, CopyFailed, HashMismatch, BadSignature, WrongSigner,
        NotOffered, DownloadFailed, InstallerFailed, NoBackup, Failed,
    }

    /// <summary>One driver of a batch: a maker's package the app downloaded and checked (<see cref="Downloaded"/>), or one Windows Update offers.</summary>
    internal sealed record DriverBatchItem(DriverOffer Offer, string? Downloaded);

    /// <summary>Where one driver of a batch is, as the result file says: not reached, installing, held back, or ended.</summary>
    internal readonly record struct DriverItemState(bool Started, bool Held, DriverScriptResult? Result);

    /// <summary>
    /// The PowerShell scripts that install a driver or put the earlier one back, run as administrator through
    /// <see cref="ElevatedCommand"/>: one admin prompt for a batch of drivers (one, or all offered). Kept free of Windows calls so the tests
    /// can read them.
    /// <para>
    /// What they guard against: the app is not elevated and its downloads sit in a folder the signed-in user can change,
    /// so the maker's installer is copied into Program Files\Scarlett\Drivers (only administrators can write there) and
    /// checked again there, SHA-256 and signature, before it runs. Every value put into a script is checked here first and
    /// goes in as a single-quoted string.
    /// </para>
    /// Before installing they make a restore point (Windows makes at most one a day, so it may be skipped) and export the
    /// device's present driver package with pnputil into Program Files\Scarlett\DriverBackups (one kept per device), which
    /// <see cref="RollBack"/> installs again. A BIOS is never installed by any of them.
    /// </summary>
    internal static class DriverScripts
    {
        internal const string ScarlettFolder = "Scarlett";
        internal const string BackupsFolder = "DriverBackups";
        internal const string ResultsFolder = "DriverResults";
        internal const string StagingFolder = "Drivers";
        internal const string BackupManifest = "backup.json";

        private static readonly Regex InstanceIdChars = new(@"^[A-Za-z0-9\\&_.#{}\-]{1,200}$", RegexOptions.CultureInvariant);
        private static readonly Regex Hex64 = new("^[0-9A-F]{64}$", RegexOptions.CultureInvariant);

        /// <summary>
        /// The signers an installer from <paramref name="source"/> may carry, matched against the start of the
        /// certificate's organisation (O=). The maker itself; AMD too for graphics and chipset packages, which makers pass on.
        /// Which of these the packages really carry hasn't been seen yet: a package signed by anyone else is refused.
        /// </summary>
        internal static IReadOnlyList<string> AllowedSigners(DriverSource source, DriverKind kind)
        {
            var list = new List<string>();
            if (source == DriverSource.Asus) list.Add("ASUSTeK Computer");
            if (source == DriverSource.Lenovo) list.Add("Lenovo");
            if (kind is DriverKind.Graphics or DriverKind.Chipset) list.Add("Advanced Micro Devices");
            return list;
        }

        /// <summary>The organisation (O=) in a certificate subject; empty when it has none.</summary>
        internal static string Organisation(string? subject)
        {
            if (string.IsNullOrEmpty(subject)) return "";
            var m = Regex.Match(subject, @"(?:^|,\s*)O=(?:""([^""]+)""|([^,]+))", RegexOptions.CultureInvariant);
            return m.Success ? (m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value).Trim() : "";
        }

        internal static bool SignerAllowed(string? subject, DriverSource source, DriverKind kind)
        {
            string org = Organisation(subject);
            return org.Length > 0 && AllowedSigners(source, kind).Any(s => org.StartsWith(s, StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>The exit codes the scripts end with, as a result.</summary>
        internal static DriverScriptResult ResultOf(int? startError, int? exitCode) => (startError, exitCode) switch
        {
            (1223, _) => DriverScriptResult.Declined,
            ({ }, _) => DriverScriptResult.CouldNotStart,
            (_, 0) => DriverScriptResult.Installed,
            (_, 3010) => DriverScriptResult.InstalledNeedsRestart,
            (_, 10) => DriverScriptResult.UnsafeFolder,
            (_, 11) => DriverScriptResult.CopyFailed,
            (_, 12) => DriverScriptResult.HashMismatch,
            (_, 13) => DriverScriptResult.BadSignature,
            (_, 14) => DriverScriptResult.WrongSigner,
            (_, 30 or 31 or 32 or 33) => DriverScriptResult.NotOffered,
            (_, 34) => DriverScriptResult.DownloadFailed,
            (_, 20) => DriverScriptResult.InstallerFailed,
            (_, 41) => DriverScriptResult.NoBackup,
            _ => DriverScriptResult.Failed,
        };

        /// <summary>
        /// The script for one driver of a batch (<see cref="InstallBatch"/>): the body of its <c>RunItem</c> block, which
        /// ends with the code its result is (0, 3010, or one of the failure codes <see cref="ResultOf"/> reads). Null when
        /// a value can't safely go into a script.
        /// </summary>
        internal static string? ItemScript(DriverBatchItem item) =>
            item.Offer.Package.Source == DriverSource.WindowsUpdate ? WindowsUpdateItem(item.Offer) : PackageItem(item.Offer, item.Downloaded);

        /// <summary>
        /// Installs <paramref name="items"/> one after another with one admin prompt for them all. Each driver's outcome is
        /// written to the result file as it happens ("0=start", "0=3010", "1=held"), which the app reads while it runs.
        /// Before each driver the script looks for <paramref name="holdFile"/> (in the app's own folder): once the app has
        /// made it (a game started, the charger came out), the driver installing finishes and the rest are held. Null when
        /// a value can't safely go into the script.
        /// </summary>
        internal static string? InstallBatch(IReadOnlyList<DriverBatchItem> items, Guid run, string? holdFile)
        {
            if (items.Count == 0) return null;
            string? hold = holdFile == null ? "$null" : Quoted(holdFile);
            if (hold == null) return null;
            var first = items[0].Offer.Package;
            // The title and version are made plain here; the name keeps its colon, as a single install's did.
            string? restoreName = Quoted(items.Count == 1 ? $"Scarlett: before {Plain(first.Title)} {Plain(first.Version)}" : "Scarlett: before driver updates");
            if (restoreName == null) return null;
            var script = new StringBuilder(Folders(run)).Append(BatchFunctions(hold, restoreName));
            for (int i = 0; i < items.Count; i++)
            {
                if (ItemScript(items[i]) is not { } body) return null;
                script.Append("RunItem ").Append(i).Append(" {\n").Append(body).Append("}\n");
            }
            return script.Append("exit 0\n").ToString();
        }

        /// <summary>A maker's package that the app downloaded to <paramref name="downloaded"/> and has already checked.</summary>
        private static string? PackageItem(DriverOffer offer, string? downloaded)
        {
            var p = offer.Package;
            if (p.Source == DriverSource.WindowsUpdate || p.Sha256 is not { } sha || !Hex64.IsMatch(sha) || downloaded == null) return null;
            if (!CatalogRules.SafeArguments(p.Arguments) || p.Arguments.Trim().Length == 0) return null;
            if (Quoted(downloaded) is not { } file || ItemHeader(offer) is not { } header) return null;
            var signers = string.Join(", ", AllowedSigners(p.Source, p.Kind).Select(s => Quoted(s)));
            return header + $$"""
                $source = {{file}}
                $hash = '{{sha}}'
                $arguments = {{Quoted(p.Arguments)}}
                $signers = @({{signers}})
                $stage = Join-Path $staging "$run-$item"
                New-Item -ItemType Directory -Path $stage -Force | Out-Null
                $file = Join-Path $stage ([IO.Path]::GetFileName($source))
                function Discard { Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue }
                try { Copy-Item -LiteralPath $source -Destination $file -Force } catch { Discard; Fail 11 'copy' }
                if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hash) { Discard; Fail 12 'hash' }
                $sig = Get-AuthenticodeSignature -LiteralPath $file
                if ($sig.Status -ne 'Valid') { Discard; Fail 13 "signature $($sig.Status)" }
                $org = ''
                if ($sig.SignerCertificate.Subject -match '(?:^|,\s*)O=(?:"([^"]+)"|([^,]+))') { $org = (@($Matches[1], $Matches[2]) | Where-Object { $_ } | Select-Object -First 1).Trim() }
                if (-not ($signers | Where-Object { $org.StartsWith($_, [StringComparison]::OrdinalIgnoreCase) })) { Discard; Fail 14 "signer $org" }
                Result "signer=$org"
                Prepare
                Result 'installing=1'
                $process = Start-Process -FilePath $file -ArgumentList $arguments -Wait -PassThru -WindowStyle Hidden
                $code = $process.ExitCode
                Result "installer=$code"
                Discard
                if ($code -eq 0) { return 0 }
                if ($code -eq 3010 -or $code -eq 1641) { return 3010 }
                return 20

                """;
        }

        /// <summary>A driver Windows Update offers, by its update ID: Windows downloads and checks it itself.</summary>
        private static string? WindowsUpdateItem(DriverOffer offer)
        {
            if (offer.Package.UpdateId is not { } id || !Guid.TryParse(id, out var updateId) || ItemHeader(offer) is not { } header) return null;
            return header + $$"""
                $id = '{{updateId:D}}'
                $session = New-Object -ComObject Microsoft.Update.Session
                $session.ClientApplicationID = 'Scarlett'
                try { $found = $session.CreateUpdateSearcher().Search("UpdateID='$id'") } catch { Fail 30 'search' }
                $update = $null
                foreach ($u in $found.Updates) { if ($u.Identity.UpdateID -eq $id) { $update = $u } }
                if (-not $update) { Fail 31 'not offered' }
                if ($update.DriverClass -eq 'Firmware') { Fail 32 'firmware' }
                if (-not $update.EulaAccepted) { Fail 33 'licence' }
                Prepare
                $updates = New-Object -ComObject Microsoft.Update.UpdateColl
                [void]$updates.Add($update)
                $downloader = $session.CreateUpdateDownloader()
                $downloader.Updates = $updates
                $r = $downloader.Download()
                if ($r.ResultCode -ne 2 -and $r.ResultCode -ne 3) { Fail 34 "download $($r.ResultCode)" }
                Result 'installing=1'
                $installer = $session.CreateUpdateInstaller()
                $installer.Updates = $updates
                $r = $installer.Install()
                Result "installer=$($r.ResultCode)"
                if ($r.ResultCode -ne 2 -and $r.ResultCode -ne 3) { Fail 20 "install $($r.ResultCode)" }
                if ($r.RebootRequired) { return 3010 }
                return 0

                """;
        }

        /// <summary>The device, title and version Prepare reads, set at the start of one driver's block.</summary>
        private static string? ItemHeader(DriverOffer offer)
        {
            if (!InstanceIdChars.IsMatch(offer.Device.InstanceId)) return null;
            return $$"""
                $device = '{{offer.Device.InstanceId}}'
                $title = {{Quoted(Plain(offer.Package.Title))}}
                $version = {{Quoted(Plain(offer.Package.Version))}}

                """;
        }

        /// <summary>
        /// Puts back the driver kept in <paramref name="backupName"/> (a folder in Program Files\Scarlett\DriverBackups,
        /// by its name), forcing it onto the device it was taken from.
        /// </summary>
        internal static string? RollBack(string backupName, Guid run)
        {
            if (!Regex.IsMatch(backupName, @"^[0-9]{8}-[0-9]{6}-[0-9a-f]{8}$", RegexOptions.CultureInvariant)) return null;
            return Folders(run) + $$"""
                $dir = Join-Path $backups '{{backupName}}'
                if (-not (Test-Path -LiteralPath $dir) -or ((Get-Item -LiteralPath $dir -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { Fail 41 'no backup' }
                try { $kept = Get-Content -LiteralPath (Join-Path $dir '{{BackupManifest}}') -Raw | ConvertFrom-Json } catch { Fail 41 'no manifest' }
                $inf = Join-Path $dir ([IO.Path]::GetFileName([string]$kept.infFile))
                if (-not $kept.infFile -or -not (Test-Path -LiteralPath $inf)) { Fail 41 'no inf' }
                RestorePoint "Scarlett: before putting back $($kept.version)"
                Add-Type -TypeDefinition @'
                using System;
                using System.Runtime.InteropServices;
                public static class ScarlettNewDev
                {
                    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
                    public static extern bool UpdateDriverForPlugAndPlayDevices(IntPtr parent, string hardwareId, string fullInfPath, uint flags, out bool restart);
                }
                '@
                $restart = $false
                Result 'installing=1'
                # INSTALLFLAG_FORCE (1): the kept driver even though the installed one is newer.
                if (-not [ScarlettNewDev]::UpdateDriverForPlugAndPlayDevices([IntPtr]::Zero, [string]$kept.hardwareId, $inf, 1, [ref]$restart)) {
                    Fail 20 "win32 $([Runtime.InteropServices.Marshal]::GetLastWin32Error())"
                }
                Result "installer=0"
                if ($restart) { exit 3010 }
                exit 0
                """;
        }

        /// <summary>The folders, the result file and the restore point, shared by every script.</summary>
        private static string Folders(Guid run) => $$"""
            $ErrorActionPreference = 'Stop'
            $run = '{{run:D}}'
            $root = Join-Path $env:ProgramFiles '{{ScarlettFolder}}'
            $staging = Join-Path $root '{{StagingFolder}}'
            $backups = Join-Path $root '{{BackupsFolder}}'
            $results = Join-Path $root '{{ResultsFolder}}'
            foreach ($d in @($root, $staging, $backups, $results)) {
                if (Test-Path -LiteralPath $d) { if ((Get-Item -LiteralPath $d -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { exit 10 } }
                else { New-Item -ItemType Directory -Path $d -Force | Out-Null }
            }
            Get-ChildItem -LiteralPath $results -Filter *.txt -File -ErrorAction SilentlyContinue | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-14) } | Remove-Item -Force -ErrorAction SilentlyContinue
            function Result([string]$line) { Add-Content -LiteralPath (Join-Path $results "$run.txt") -Value $line -Encoding UTF8 }
            function Fail([int]$code, [string]$why) { Result "failed=$why"; exit $code }
            function RestorePoint([string]$description) {
                try {
                    Checkpoint-Computer -Description $description -RestorePointType MODIFY_SETTINGS -WarningAction SilentlyContinue -WarningVariable skipped
                    if ($skipped) { Result 'restore=skipped' } else { Result 'restore=made' }
                } catch { Result 'restore=failed' }
            }

            """;

        /// <summary>
        /// What a batch adds to <see cref="Folders"/>: Fail ends one driver (not the script), Result writes that driver's
        /// lines ("0.signer=…"), Prepare makes the restore point (once a batch) and keeps the device's driver, and RunItem
        /// runs one driver's block unless the app has asked to hold the rest.
        /// </summary>
        private static string BatchFunctions(string hold, string restoreName) => $$"""
            $hold = {{hold}}
            $restoreName = {{restoreName}}
            $script:item = 0
            $script:restored = $false
            function Mark([string]$line) { Add-Content -LiteralPath (Join-Path $results "$run.txt") -Value $line -Encoding UTF8 }
            function Result([string]$line) { Mark "$($script:item).$line" }
            function Fail([int]$code, [string]$why) { Result "failed=$why"; throw "scarlett-fail:$code" }
            function Prepare {
                if (-not $script:restored) { $script:restored = $true; RestorePoint $restoreName }
                $filter = "DeviceID='" + $device.Replace('\', '\\') + "'"
                $present = Get-CimInstance Win32_PnPSignedDriver -Filter $filter | Select-Object -First 1
                if (-not $present -or $present.InfName -notlike 'oem*.inf') { Result 'backup=none'; return }
                $hardware = @((Get-CimInstance Win32_PnPEntity -Filter $filter).HardwareID)
                # One kept per device: the one before this update.
                Get-ChildItem -LiteralPath $backups -Directory -ErrorAction SilentlyContinue | ForEach-Object {
                    try { if ((Get-Content -LiteralPath (Join-Path $_.FullName '{{BackupManifest}}') -Raw | ConvertFrom-Json).instanceId -eq $device) { Remove-Item -LiteralPath $_.FullName -Recurse -Force } } catch { }
                }
                $dir = Join-Path $backups ((Get-Date).ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
                New-Item -ItemType Directory -Path $dir -Force | Out-Null
                & pnputil.exe /export-driver $present.InfName $dir | Out-Null
                if ($LASTEXITCODE -ne 0) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue; Result "backup=failed $LASTEXITCODE"; return }
                $infs = @(Get-ChildItem -LiteralPath $dir -Filter *.inf -File)
                $inf = $infs | Where-Object { $f = $_.FullName; @($hardware | Where-Object { $_ -and (Select-String -LiteralPath $f -SimpleMatch $_ -Quiet) }).Count -gt 0 } | Select-Object -First 1
                if (-not $inf -and $infs.Count -eq 1) { $inf = $infs[0] }
                [ordered]@{
                    title = $title; replacedBy = $version; device = $present.DeviceName; version = $present.DriverVersion
                    instanceId = $device; hardwareId = ($hardware | Select-Object -First 1); infFile = $(if ($inf) { $inf.Name } else { '' })
                    made = (Get-Date).ToString('o')
                } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $dir '{{BackupManifest}}') -Encoding UTF8
                Result "backup=$dir"
            }
            function RunItem([int]$n, [scriptblock]$body) {
                $script:item = $n
                if ($hold -and (Test-Path -LiteralPath $hold)) { Mark "$n=held"; return }
                Mark "$n=start"
                $code = 1
                try {
                    $out = @(& $body)
                    if ($out.Count -gt 0) { $code = [int]$out[-1] }
                } catch {
                    if ("$($_.Exception.Message)" -match '^scarlett-fail:(\d+)$') { $code = [int]$Matches[1] }
                    else { Result "error=$($_.Exception.Message)" }
                }
                Mark "$n=$code"
            }

            """;

        /// <summary>
        /// A single-quoted PowerShell string; null for text that can't be one safely (PowerShell also ends a single-quoted
        /// string at the typographic quotes, and nothing here has a reason to contain control characters).
        /// </summary>
        internal static string? Quoted(string text)
        {
            if (text.Any(c => char.IsControl(c) || c is '\'' or '‘' or '’' or '‚' or '‛')) return null;
            return "'" + text + "'";
        }

        /// <summary>A catalog title or version reduced to letters, digits and plain punctuation, for a script.</summary>
        internal static string Plain(string text)
        {
            var sb = new StringBuilder(text.Length);
            foreach (char c in text) sb.Append(char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' or '_' or '(' or ')' or ',' ? c : ' ');
            return sb.ToString().Trim();
        }

        /// <summary>Where driver <paramref name="n"/> of a batch is, from its result file's lines (<see cref="ReadResult"/>).</summary>
        internal static DriverItemState ItemState(IReadOnlyDictionary<string, string> lines, int n)
        {
            if (!lines.TryGetValue(n.ToString(System.Globalization.CultureInfo.InvariantCulture), out var value)) return new(false, false, null);
            if (value == "held") return new(false, true, null);
            if (int.TryParse(value, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int code)) return new(true, false, ResultOf(null, code));
            return new(true, false, null);
        }

        /// <summary>The lines of a result file ("restore=made", "backup=…", "installer=0") as name and value.</summary>
        internal static IReadOnlyDictionary<string, string> ReadResult(IEnumerable<string> lines)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines)
            {
                int eq = line.IndexOf('=');
                if (eq > 0) result[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
            }
            return result;
        }
    }
}
