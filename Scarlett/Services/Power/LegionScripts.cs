using Scarlett.Services.Devices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Scarlett.Services.Power
{
    /// <summary>
    /// The PowerShell that <see cref="LegionSpace"/> runs as administrator: the handoff itself, and the helper it
    /// installs. Kept apart from the code that runs them so the scripts can be checked without a Legion Go.
    /// </summary>
    internal static class LegionScripts
    {
        // Legion Space's background pieces: the service (Handheld Companion's LegionSpaceWatcher names it, as GoPilot's
        // LegionSpaceControl does), and the programs it leaves running. LegionSettingMenu is started by the service with
        // Legion Space and keeps running after the service is stopped (seen on a Go 2, 2026-12-11; GoPilot's list has it
        // too). Lenovo's Game Bar widget (LegionGoGameBarWidget) is left alone: Game Bar starts it, and the handoff
        // already puts Scarlett's widget in Game Bar's device slot.
        internal static readonly string[] Services = { "DAService" };
        internal static readonly string[] Processes = { "LegionSpace", "LSDaemon", "LegionGoQuickSettings", "LegionSettingMenu" };

        internal const string HelperTask = "ScarlettLegionPower";

        // The one-shot helper of Scarlett 0.2.4 and earlier (protocol 1): still on devices whose handoff ran before the
        // pipe helper existed, and used, slowly, until the handoff runs again (LegionPower).
        internal const string RequestFile = "legion-power-request.txt";
        internal const string ResultKey = @"SOFTWARE\Scarlett", ResultValue = "LegionPowerResult";

        /// <summary>What the helper is built with: everything it checks a request against is fixed here, at install time.</summary>
        /// <param name="PipeName">The pipe it serves (<see cref="LegionHelperProtocol.PipeName"/>; another name only for a test run).</param>
        /// <param name="UserSid">The signed-in user, the only account besides SYSTEM and Administrators that may open the pipe.</param>
        /// <param name="MinWatts">Scarlett's standard lowest limit (<see cref="LegionModel.MinWatts"/>).</param>
        /// <param name="MaxWatts">This model's highest limit (<see cref="LegionModel.MaxWatts"/>).</param>
        /// <param name="FanFloor">This model's lowest fan curve (<see cref="LegionModel.FanCurveFloor"/>), or null: no fan table is
        /// written on this model.</param>
        /// <param name="LowestWatts">This model's lowest limit (<see cref="LegionModel.LowestWatts"/>): below
        /// <paramref name="MinWatts"/> only where the firmware's own range for the power source goes that low.</param>
        internal sealed record HelperSettings(string PipeName, string UserSid, int MinWatts, int MaxWatts, IReadOnlyList<int>? FanFloor,
            int IdleSeconds = LegionHelperProtocol.IdleSeconds, int LowestWatts = LegionModel.MinWatts);

        /// <summary>A user SID as Windows writes it: the only thing ever put into the helper as the pipe's user.</summary>
        internal static bool ValidSid(string sid) => Regex.IsMatch(sid, @"^S-1-5-21(-\d{1,10}){3,6}$");

        /// <summary>
        /// The helper (protocol <see cref="LegionHelperProtocol.Version"/>): a PowerShell script that stays running, elevated,
        /// and answers Scarlett over a named pipe, so a firmware change costs milliseconds instead of a PowerShell start.
        /// The way GoPilot's service works (https://github.com/dlavia/GoPilot, src/GoSPanel.Service: PipeServer.cs,
        /// CommandRouter.cs, ThermalModeWatcher.cs), kept to Scarlett's own trust model:
        /// <list type="bullet">
        /// <item>it lives in an administrators-only folder and is started by Scarlett's scheduled task, never from a path the
        /// user can write to;</item>
        /// <item>the pipe admits SYSTEM, Administrators and the signed-in user only, never the network, and has one
        /// instance, owned by Administrators (Scarlett checks that, so a program that took the name first isn't believed);</item>
        /// <item>it takes a fixed list of requests (<see cref="LegionHelperProtocol"/>), each value checked here against
        /// this model's range and the firmware's own capability table (video memory: an index of the BIOS's own list, read
        /// for each request); there is no request that calls an arbitrary method, and none restarts the device;</item>
        /// <item>it runs at normal task priority and raises its own process above normal, so a game at a low power limit
        /// can't starve it (and with it the request that would raise the limit);</item>
        /// <item>it keeps its WMI objects (fetched again once when a call on one throws), watches the firmware's mode-change event and the system's resume event, and
        /// passes them on as "event …" lines;</item>
        /// <item>it ends by itself <see cref="HelperSettings.IdleSeconds"/> after the last client left, when its own file
        /// changes or goes (the handoff renewed or removed it), and on "quit".</item>
        /// </list>
        /// Power: Custom mode first (other modes ignore written limits), then the three limits to one value, in the order
        /// that never has a lower limit above a higher one (GoPilot's SetTdp), then read back. Exit codes, for Task
        /// Scheduler's last result: 0 ended normally, 2 the pipe couldn't be made (another helper has it), 3 no firmware
        /// interface.
        /// </summary>
        internal static string HelperScript(HelperSettings s)
        {
            if (!ValidSid(s.UserSid)) throw new ArgumentException("Not a user SID: " + s.UserSid, nameof(s));
            if (!Regex.IsMatch(s.PipeName, "^[A-Za-z0-9]{1,64}$")) throw new ArgumentException("Not a pipe name: " + s.PipeName, nameof(s));
            if (s.FanFloor != null && !LegionFanTable.Valid(s.FanFloor)) throw new ArgumentException("Not a fan curve", nameof(s));
            if (s.LowestWatts < 1 || s.LowestWatts > s.MinWatts) throw new ArgumentException("Not a lowest limit: " + s.LowestWatts, nameof(s));
            string floor = s.FanFloor == null ? "" : string.Join(",", s.FanFloor);
            string temps = string.Join(",", LegionFanTable.Temperatures);
            return $$"""
                {{LegionHelperProtocol.Marker}}{{LegionHelperProtocol.Version}}
                # Written by Scarlett's device-control handoff, started elevated by the {{HelperTask}} task. Serves
                # \\.\pipe\{{s.PipeName}} to the signed-in user, takes only the requests below, checks every value itself.
                $ErrorActionPreference = 'Stop'
                # Rare, short work that must never wait behind a game for the processor (at a 7 W limit a game takes all of it).
                try { [System.Diagnostics.Process]::GetCurrentProcess().PriorityClass = [System.Diagnostics.ProcessPriorityClass]::AboveNormal } catch { }
                $pipeName = '{{s.PipeName}}'
                $userSid = '{{s.UserSid}}'
                $minWatts = {{s.MinWatts}}
                $lowestWatts = {{s.LowestWatts}}
                $maxWatts = {{s.MaxWatts}}
                $fanFloor = @({{floor}})
                $idleSeconds = {{s.IdleSeconds}}
                $self = $PSCommandPath
                $stamp = $null
                if ($self) { $stamp = (Get-Item -LiteralPath $self).LastWriteTimeUtc }

                # Feature ids are named apart from the values written to them: PowerShell's variable names ignore case.
                $IdSpl = [uint32]0x{{LenovoFirmware.SustainedLimit:X8}}
                $IdSppt = [uint32]0x{{LenovoFirmware.SlowBoostLimit:X8}}
                $IdFppt = [uint32]0x{{LenovoFirmware.FastBoostLimit:X8}}
                $FullFan = [uint32]0x{{LenovoFirmware.FanFullSpeed:X8}}
                $Charge = [uint32]0x{{LenovoFirmware.ChargeLongLife:X8}}
                $ApuTemp = [uint32]0x{{LenovoFirmware.ApuTemperature:X8}}
                $FanSpeed = [uint32]0x{{LenovoFirmware.FanSpeed:X8}}
                $UmaFrame = [uint32]0x{{LenovoFirmware.UmaFrameBufferSize:X8}}
                $Custom = [uint32]{{LenovoFirmware.ModeCustom}}

                # One firmware object per class, kept for the life of the helper: fetching one is the slow part of a call.
                # A call on a kept object that throws drops it, fetches it again and is tried once more.
                $ZoneClass = 'LENOVO_GAMEZONE_DATA'
                $OtherClass = 'LENOVO_OTHER_METHOD'
                $FanClass = 'LENOVO_FAN_METHOD'
                function Lenovo([string]$class) { Get-WmiObject -Namespace root\WMI -Class $class | Select-Object -First 1 }
                $objects = @{}
                function Firmware([string]$class) {
                    $o = $script:objects[$class]
                    if (-not $o) {
                        $o = Lenovo $class
                        if ($o) { $script:objects[$class] = $o }
                    }
                    $o
                }
                function Forget([string]$class) { $script:objects.Remove($class) }
                try { $null = Firmware $ZoneClass; $null = Firmware $OtherClass } catch { }
                if (-not $objects[$ZoneClass] -or -not $objects[$OtherClass]) { exit 3 }
                try { $null = Firmware $FanClass } catch { }

                function Get-Feature([uint32]$id) {
                    try { [uint32]((Firmware $OtherClass).GetFeatureValue($id).value) }
                    catch { Forget $OtherClass; [uint32]((Firmware $OtherClass).GetFeatureValue($id).value) }
                }
                function Set-Feature([uint32]$id, [uint32]$value) {
                    try { $null = (Firmware $OtherClass).SetFeatureValue($id, $value) }
                    catch { Forget $OtherClass; $null = (Firmware $OtherClass).SetFeatureValue($id, $value) }
                }
                # Optional readings: no second try, so a feature this model lacks never costs a fetch on every poll.
                function Try-Feature([uint32]$id) { try { [string][uint32]((Firmware $OtherClass).GetFeatureValue($id).value) } catch { '-' } }
                function Get-Mode {
                    try { [uint32]((Firmware $ZoneClass).GetSmartFanMode().Data) }
                    catch { Forget $ZoneClass; [uint32]((Firmware $ZoneClass).GetSmartFanMode().Data) }
                }
                function Set-Mode([uint32]$mode) {
                    try { $null = (Firmware $ZoneClass).SetSmartFanMode($mode) }
                    catch { Forget $ZoneClass; $null = (Firmware $ZoneClass).SetSmartFanMode($mode) }
                }

                # The firmware's capability table (its ranges differ on battery and plugged in): read again after 60 s, and
                # at once on 'caps', which Scarlett sends whenever the power source changes.
                $caps = $null
                $capsAt = [DateTime]::MinValue
                function Read-Caps {
                    if ($script:caps -and ([DateTime]::UtcNow - $script:capsAt).TotalSeconds -lt 60) { return $script:caps }
                    $rows = @{}
                    foreach ($row in @(Get-WmiObject -Namespace root\WMI -Class LENOVO_CAPABILITY_DATA_01)) { $rows[[uint32]$row.IDs] = $row }
                    $script:caps = $rows
                    $script:capsAt = [DateTime]::UtcNow
                    return $rows
                }
                # A limit inside this model's range, narrowed (never widened) by the firmware's range for it.
                function Fit([int]$watts, [uint32]$id) {
                    $low = $minWatts; $high = $maxWatts
                    $row = (Read-Caps)[$id]
                    if ($row -and [int]$row.MaxValue -ge [int]$row.MinValue -and [int]$row.MaxValue -ge $minWatts) {
                        if ([int]$row.MaxValue -lt $high) { $high = [int]$row.MaxValue }
                        if ([int]$row.MinValue -gt $low -and [int]$row.MinValue -le $high) { $low = [int]$row.MinValue }
                        # Only the firmware's own range opens limits below the standard lowest, and never past the model's.
                        if ([int]$row.MinValue -lt $minWatts) { $low = [Math]::Max($lowestWatts, [int]$row.MinValue) }
                    }
                    [Math]::Min($high, [Math]::Max($low, $watts))
                }
                function Cap-Row([uint32]$id, [string]$field) {
                    $row = (Read-Caps)[$id]
                    if ($row) { [string][uint32]$row.$field } else { '-' }
                }

                function Set-Watts([int]$watts) {
                    $spl = Fit $watts $IdSpl
                    $sppt = Fit ([Math]::Max($watts, $spl)) $IdSppt
                    $fppt = Fit ([Math]::Max($watts, $sppt)) $IdFppt
                    if ($sppt -lt $spl) { $spl = $sppt }
                    if ($fppt -lt $sppt) { $sppt = $fppt; if ($spl -gt $sppt) { $spl = $sppt } }
                    $before = Get-Mode
                    if ($before -ne $Custom) { Set-Mode $Custom }
                    # Raising: the highest limit first; lowering: the lowest first. A lower limit is never above a higher one.
                    if ($spl -gt (Get-Feature $IdSpl)) { Set-Feature $IdFppt $fppt; Set-Feature $IdSppt $sppt; Set-Feature $IdSpl $spl }
                    else { Set-Feature $IdSpl $spl; Set-Feature $IdSppt $sppt; Set-Feature $IdFppt $fppt }
                    "ok watts asked $watts was $before spl $(Get-Feature $IdSpl) sppt $(Get-Feature $IdSppt) fppt $(Get-Feature $IdFppt)"
                }

                # GoPilot's Fan_Set_Table layout (verified on a Go S): FSTM 0, FSID 0, FSTL 10 (u32), ten speeds (u16), SSID 0,
                # STL 10 (u32), ten temperatures (u16), 0. 52 bytes; the Go 2's firmware takes it only zero-padded to 64
                # ("Invalid parameter" otherwise), so a refused table is sent again padded, and padded from then on.
                $fanPad = $false
                function Set-FanTable([int[]]$speeds) {
                    $bytes = New-Object 'System.Collections.Generic.List[byte]'
                    foreach ($b in 0, 0, 10, 0, 0, 0) { $bytes.Add([byte]$b) }
                    foreach ($speed in $speeds) { $bytes.Add([byte]$speed); $bytes.Add([byte]0) }
                    foreach ($b in 0, 10, 0, 0, 0) { $bytes.Add([byte]$b) }
                    foreach ($t in @({{temps}})) { $bytes.Add([byte]$t); $bytes.Add([byte]0) }
                    $bytes.Add([byte]0)
                    $table = [byte[]]$bytes.ToArray()
                    $padded = [byte[]]($table + (New-Object byte[] ({{LegionFanTable.PaddedLength}} - $table.Length)))
                    if ($script:fanPad) { try { Send-FanTable $padded } catch { Forget $FanClass; Send-FanTable $padded }; return }
                    try { Send-FanTable $table } catch {
                        Forget $FanClass
                        try { Send-FanTable $table } catch { Send-FanTable $padded; $script:fanPad = $true }
                    }
                }
                function Send-FanTable([byte[]]$table) {
                    $f = Firmware $FanClass
                    $in = $f.PSBase.GetMethodParameters('Fan_Set_Table')
                    $in['FanTable'] = $table
                    $null = $f.PSBase.InvokeMethod('Fan_Set_Table', $in, $null)
                }
                function Get-FanTable {
                    $f = Firmware $FanClass
                    $in = $f.PSBase.GetMethodParameters('Fan_Get_Table')
                    $in['FanID'] = [byte]0
                    $in['SensorID'] = [byte]0
                    (@($f.PSBase.InvokeMethod('Fan_Get_Table', $in, $null)['FanTable']) | ForEach-Object { [string][uint32]$_ }) -join ','
                }
                function Has-Fan { try { [bool](Firmware $FanClass) } catch { $false } }

                # The power button light, as Legion Space switches it: Lighting_ID {{LegionLight.PowerButtonId}}, state 1 on or 0 off, the
                # brightness written back as read (the firmware ignores it for this light). Fetched on first use only.
                $LightClass = '{{LegionLight.Class}}'
                $PowerLightId = [byte]{{LegionLight.PowerButtonId}}
                function Light-Object {
                    $f = $null
                    try { $f = Firmware $LightClass } catch { }
                    if (-not $f) { throw '{{LegionLight.NoInterface}}' }
                    $f
                }
                function Read-Light {
                    $f = Light-Object
                    $in = $f.PSBase.GetMethodParameters('Get_Lighting_Current_Status')
                    $in['Lighting_ID'] = $PowerLightId
                    $out = $f.PSBase.InvokeMethod('Get_Lighting_Current_Status', $in, $null)
                    @([uint32]$out['Current_Brightness_Level'], [uint32]$out['Current_State_Type'])
                }
                function Write-Light([uint32]$brightness, [uint32]$state) {
                    $f = Light-Object
                    $in = $f.PSBase.GetMethodParameters('Set_Lighting_Current_Status')
                    $in['Current_Brightness_Level'] = [byte]$brightness
                    $in['Current_State_Type'] = [byte]$state
                    $in['Lighting_ID'] = $PowerLightId
                    $null = $f.PSBase.InvokeMethod('Set_Lighting_Current_Status', $in, $null)
                }
                function Get-Light { try { Read-Light } catch { Forget $LightClass; Read-Light } }
                function Set-Light([uint32]$brightness, [uint32]$state) {
                    try { Write-Light $brightness $state } catch { Forget $LightClass; Write-Light $brightness $state }
                }

                # Video memory, as Legion Space sets it: the BIOS's UMA frame buffer size, stored as an index into the sizes its
                # {{LegionVideoMemory.ListClass}} row lists (MB), applied at the next start. Only an index of that row,
                # read from the firmware for each request, is ever written; the restart is Scarlett's to offer, never done here.
                function Uma-Row {
                    $row = $null
                    try { $row = Get-WmiObject -Namespace root\WMI -Query 'SELECT * FROM {{LegionVideoMemory.ListClass}} WHERE Setup_ID = {{LenovoFirmware.UmaFrameBufferSize}}' | Select-Object -First 1 } catch { }
                    if (-not $row -or $null -eq $row.Option_value -or @($row.Option_value).Count -lt 1) { throw '{{LegionVideoMemory.NoSetting}}' }
                    $row
                }
                function Uma-Sizes($row) { (@($row.Option_value) | ForEach-Object { [string][uint32]$_ }) -join ',' }

                function Check([bool]$ok) { if (-not $ok) { throw 'bad request' } }

                function Answer([string]$line) {
                    if ($line.Length -gt {{LegionHelperProtocol.MaxLine}}) { return '0 error bad request' }
                    $all = @($line.Trim() -split ' ')
                    if ($all.Count -lt 2 -or $all[0] -notmatch '^\d{1,9}$') { return '0 error bad request' }
                    $id = $all[0]
                    $words = @($all[1..($all.Count - 1)])
                    $n = $words.Count
                    try {
                        $text = switch -CaseSensitive -Exact ($words[0]) {
                            'version' { Check ($n -eq 1); "ok version is {{LegionHelperProtocol.Version}}" }
                            'state' {
                                Check ($n -eq 1)
                                "ok state mode $(Get-Mode) spl $(Get-Feature $IdSpl) sppt $(Get-Feature $IdSppt) fppt $(Get-Feature $IdFppt) full $(Try-Feature $FullFan)"
                            }
                            'caps' {
                                Check ($n -eq 1)
                                $script:capsAt = [DateTime]::MinValue
                                $q = [uint32]0x{{LenovoFirmware.LimitInMode(LenovoFirmware.SustainedLimit, LenovoFirmware.ModeQuiet):X8}}
                                $b = [uint32]0x{{LenovoFirmware.LimitInMode(LenovoFirmware.SustainedLimit, LenovoFirmware.ModeBalanced):X8}}
                                $p = [uint32]0x{{LenovoFirmware.LimitInMode(LenovoFirmware.SustainedLimit, LenovoFirmware.ModePerformance):X8}}
                                "ok caps splmin $(Cap-Row $IdSpl 'MinValue') splmax $(Cap-Row $IdSpl 'MaxValue') quiet $(Cap-Row $q 'DefaultValue') balanced $(Cap-Row $b 'DefaultValue') performance $(Cap-Row $p 'DefaultValue')"
                            }
                            'mode' {
                                Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^[123]$'))
                                if ($n -eq 2) { Set-Mode ([uint32]$words[1]) }
                                "ok mode now $(Get-Mode)"
                            }
                            'watts' {
                                Check ($n -eq 2 -and $words[1] -match '^\d{1,2}$')
                                Check ([int]$words[1] -ge $lowestWatts -and [int]$words[1] -le $maxWatts)
                                Set-Watts ([int]$words[1])
                            }
                            'fanfull' {
                                Check ($n -eq 2 -and $words[1] -match '^[01]$')
                                $was = Try-Feature $FullFan
                                Set-Feature $FullFan ([uint32]$words[1])
                                "ok fanfull to $($words[1]) was $was reads $(Try-Feature $FullFan)"
                            }
                            'fanget' {
                                Check ($n -eq 1)
                                $table = '-'
                                if (Has-Fan) { try { $table = Get-FanTable } catch { } }
                                "ok fanget full $(Try-Feature $FullFan) table $table"
                            }
                            'fantable' {
                                if ($fanFloor.Count -ne {{LegionFanTable.Points}}) { throw 'fan tables are not written on this model' }
                                Check ($n -eq 2 -and $words[1] -match '^\d{1,3}(,\d{1,3}){{{LegionFanTable.Points - 1}}}$')
                                $speeds = @($words[1] -split ',' | ForEach-Object { [int]$_ })
                                for ($i = 0; $i -lt {{LegionFanTable.Points}}; $i++) {
                                    Check ($speeds[$i] -ge $fanFloor[$i] -and $speeds[$i] -le 100)
                                    if ($i -gt 0) { Check ($speeds[$i] -ge $speeds[$i - 1]) }
                                }
                                if (-not (Has-Fan)) { throw 'LENOVO_FAN_METHOD not found' }
                                if ((Get-Mode) -ne $Custom) { throw 'not in Custom mode' }
                                Set-FanTable $speeds
                                "ok fantable to $($words[1])"
                            }
                            'fanreset' {
                                # Entering Custom mode again puts the factory curve back (GoPilot's FanCurve.Set).
                                if ($fanFloor.Count -ne {{LegionFanTable.Points}}) { throw 'fan tables are not written on this model' }
                                Check ($n -eq 1)
                                if ((Get-Mode) -ne $Custom) { throw 'not in Custom mode' }
                                Set-Mode $Custom
                                'ok fanreset'
                            }
                            'charge' {
                                Check ($n -eq 2 -and $words[1] -match '^[01]$')
                                $was = Try-Feature $Charge
                                Set-Feature $Charge ([uint32]$words[1])
                                "ok charge to $($words[1]) was $was reads $(Try-Feature $Charge)"
                            }
                            'light' {
                                Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^[01]$'))
                                $light = @(Get-Light)
                                if ($n -eq 1) { "ok light power $($light[1])" }
                                else {
                                    Set-Light $light[0] ([uint32]$words[1])
                                    $now = '-'
                                    try { $after = @(Get-Light); $now = [string]$after[1] } catch { }
                                    "ok light power $now was $($light[1])"
                                }
                            }
                            'vram' {
                                Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^\d{1,2}$'))
                                $uma = Uma-Row
                                $sizes = Uma-Sizes $uma
                                if ($n -eq 1) { "ok vram index $(Try-Feature $UmaFrame) sizes $sizes" }
                                else {
                                    $index = [int]$words[1]
                                    Check ($index -lt @($uma.Option_value).Count -and $index -ge [int]$uma.Min_Value -and $index -le [int]$uma.Max_Value)
                                    $was = Get-Feature $UmaFrame
                                    Set-Feature $UmaFrame ([uint32]$index)
                                    "ok vram index $(Try-Feature $UmaFrame) was $was sizes $sizes"
                                }
                            }
                            'sensors' { Check ($n -eq 1); "ok sensors apu $(Try-Feature $ApuTemp) fan $(Try-Feature $FanSpeed)" }
                            'quit' { Check ($n -eq 1); $script:quit = $true; 'ok quit' }
                            default { throw 'bad request' }
                        }
                        "$id $text"
                    } catch { "$id error $($_.Exception.Message -replace '[\r\n]+', ' ')" }
                }

                # Firmware mode changes (Legion L + Y cycles them) and resume from sleep, passed on to Scarlett.
                $lastResume = [DateTime]::MinValue
                try { Register-WmiEvent -Namespace root\WMI -Query 'SELECT * FROM LENOVO_GAMEZONE_THERMAL_MODE_EVENT' -SourceIdentifier 'ScarlettLegionMode' } catch { }
                try { Register-WmiEvent -Query 'SELECT * FROM Win32_PowerManagementEvent' -SourceIdentifier 'ScarlettLegionPower' } catch { }
                function Pending-Events {
                    foreach ($e in @(Get-Event -ErrorAction SilentlyContinue)) {
                        Remove-Event -EventIdentifier $e.EventIdentifier -ErrorAction SilentlyContinue
                        try {
                            if ($e.SourceIdentifier -eq 'ScarlettLegionMode') { "event mode $([uint32]$e.SourceEventArgs.NewEvent.mode)" }
                            elseif ($e.SourceIdentifier -eq 'ScarlettLegionPower') {
                                $type = [int]$e.SourceEventArgs.NewEvent.EventType
                                if (($type -eq 7 -or $type -eq 18) -and ([DateTime]::UtcNow - $script:lastResume).TotalSeconds -gt 10) {
                                    $script:lastResume = [DateTime]::UtcNow
                                    'event resume'
                                }
                            }
                        } catch { }
                    }
                }

                # Ends when asked to, or when the handoff renewed or removed this file.
                $quit = $false
                $checked = [DateTime]::UtcNow
                function Should-End {
                    if ($script:quit) { return $true }
                    if (([DateTime]::UtcNow - $script:checked).TotalSeconds -lt 2) { return $false }
                    $script:checked = [DateTime]::UtcNow
                    if (-not $self) { return $false }
                    if (-not (Test-Path -LiteralPath $self)) { return $true }
                    (Get-Item -LiteralPath $self).LastWriteTimeUtc -ne $stamp
                }

                function Rule([string]$sid, [string]$rights, [string]$type) {
                    New-Object System.IO.Pipes.PipeAccessRule((New-Object System.Security.Principal.SecurityIdentifier($sid)),
                        [System.IO.Pipes.PipeAccessRights]$rights, [System.Security.AccessControl.AccessControlType]$type)
                }
                $security = New-Object System.IO.Pipes.PipeSecurity
                $security.AddAccessRule((Rule 'S-1-5-2' 'FullControl' 'Deny'))
                $security.AddAccessRule((Rule 'S-1-5-18' 'FullControl' 'Allow'))
                $security.AddAccessRule((Rule 'S-1-5-32-544' 'FullControl' 'Allow'))
                $security.AddAccessRule((Rule $userSid 'ReadWrite, Synchronize' 'Allow'))
                $security.SetOwner((New-Object System.Security.Principal.SecurityIdentifier('S-1-5-32-544')))
                try {
                    $server = New-Object System.IO.Pipes.NamedPipeServerStream($pipeName, [System.IO.Pipes.PipeDirection]::InOut, 1,
                        [System.IO.Pipes.PipeTransmissionMode]::Byte, [System.IO.Pipes.PipeOptions]::Asynchronous, 4096, 4096, $security)
                } catch { exit 2 }

                $utf8 = New-Object System.Text.UTF8Encoding($false)
                $idleSince = [DateTime]::UtcNow
                while (-not $quit) {
                    $connect = $server.WaitForConnectionAsync()
                    while (-not $connect.Wait(500)) {
                        $null = @(Pending-Events)
                        if (([DateTime]::UtcNow - $idleSince).TotalSeconds -ge $idleSeconds -or (Should-End)) {
                            if (-not $connect.IsCompleted) { $quit = $true; break }
                        }
                    }
                    if ($quit) { break }
                    $reader = New-Object System.IO.StreamReader($server, $utf8, $false, 1024, $true)
                    $writer = New-Object System.IO.StreamWriter($server, $utf8, 1024, $true)
                    $writer.AutoFlush = $true
                    $writer.NewLine = "`n"
                    try {
                        $writer.WriteLine('{{LegionHelperProtocol.Greeting}}{{LegionHelperProtocol.Version}}')
                        $read = $reader.ReadLineAsync()
                        while ($true) {
                            if ($read.Wait(100)) {
                                $line = $read.Result
                                if ($null -eq $line) { break }
                                $writer.WriteLine((Answer $line))
                                if ($quit) { break }
                                $read = $reader.ReadLineAsync()
                            }
                            foreach ($note in @(Pending-Events)) { $writer.WriteLine($note) }
                            if (Should-End) { $quit = $true; break }
                        }
                    } catch { }
                    try { $server.Disconnect() } catch { }
                    $idleSince = [DateTime]::UtcNow
                }
                Unregister-Event -SourceIdentifier 'ScarlettLegionMode' -ErrorAction SilentlyContinue
                Unregister-Event -SourceIdentifier 'ScarlettLegionPower' -ErrorAction SilentlyContinue
                $server.Dispose()
                exit 0
                """;
        }

        /// <param name="enabled">True hands power back to Legion Space; false switches it off and installs (or renews) the helper.</param>
        /// <param name="user">The signed-in user (DOMAIN\name): the helper task runs as them, elevated.</param>
        /// <param name="helperPath">Where the helper script is kept: a folder only administrators can write to.</param>
        /// <param name="slotScript">Puts Scarlett's widget in Game Bar's device slot, or what was there before back.</param>
        /// <param name="others">Runs after Legion Space's own change, inside the same rollback, as on the Allys
        /// (ArmouryCrateScripts.ChangeScript): what Scarlett adds when it takes the device.</param>
        /// <param name="fullFanOff">Handing back: Scarlett had the fan at full speed, so it goes back to its curve first.</param>
        /// <remarks>
        /// Legion Space's services are switched with <see cref="ServiceScripts"/>, which never waits on their cooperation
        /// (as for Armoury Crate); its programs are ended with them when switching off. A helper that is running is stopped
        /// first either way: taking over puts the new one in its place, handing back removes it.
        /// </remarks>
        internal static string ChangeScript(bool enabled, string user, string helperPath, string helperScript, string slotScript,
            string others = "", bool fullFanOff = false)
        {
            return $$"""
                $ErrorActionPreference = 'Stop'
                {{ServiceScripts.Setup(Services, Processes)}}
                $enable = {{(enabled ? "$true" : "$false")}}
                $helper = '{{Quote(helperPath)}}'
                try {
                    if ($enable) {
                        {{ServiceScripts.Start("Legion Space did not start")}}
                    } else {
                        {{ServiceScripts.Stop}}
                    }
                    # The helper that runs now (an older one, or this one) ends here; it also ends by itself once its file changes.
                    Stop-ScheduledTask -TaskName '{{HelperTask}}' -ErrorAction SilentlyContinue
                    if ($enable) {
                        Unregister-ScheduledTask -TaskName '{{HelperTask}}' -Confirm:$false -ErrorAction SilentlyContinue
                        Remove-Item -LiteralPath $helper -Force -ErrorAction SilentlyContinue
                        # Leave Custom mode, so the firmware's own limits apply again until Legion Space sets its mode.
                        try { (Get-WmiObject -Namespace root\WMI -Class LENOVO_GAMEZONE_DATA | Select-Object -First 1).SetSmartFanMode([uint32]{{LenovoFirmware.ModeBalanced}}) | Out-Null } catch { }
                        {{(fullFanOff ? $"try {{ (Get-WmiObject -Namespace root\\WMI -Class LENOVO_OTHER_METHOD | Select-Object -First 1).SetFeatureValue([uint32]0x{LenovoFirmware.FanFullSpeed:X8}, [uint32]0) | Out-Null }} catch {{ }}" : "")}}
                    } else {
                        New-Item -ItemType Directory -Force (Split-Path $helper) | Out-Null
                        Set-Content -LiteralPath $helper -Encoding UTF8 -Value @'
                {{helperScript}}
                '@
                        # conhost --headless: no console window flashes over the game when the helper starts.
                        $action = New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File `"$helper`""
                        $principal = New-ScheduledTaskPrincipal -UserId '{{Quote(user)}}' -LogonType Interactive -RunLevel Highest
                        # The helper stays running while Scarlett is (it ends by itself a minute after Scarlett): no time limit,
                        # and a start while it runs is ignored. Priority 4 is normal CPU, I/O and memory priority; the default,
                        # 7, is below normal for all three, and a game at a low power limit then starves the helper.
                        $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit ([TimeSpan]::Zero) -Priority 4
                        Register-ScheduledTask -TaskName '{{HelperTask}}' -Action $action -Principal $principal -Settings $settings -Force | Out-Null
                    }
                    {{others}}
                } catch {
                    {{ServiceScripts.Rollback}}
                    exit 1
                }
                # The Game Bar slot is a nicety: not every Legion has the setting, and it can't undo the handoff.
                try { {{slotScript}} } catch { }
                Get-Process -Name GameBar -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                exit 0
                """;
        }

        /// <summary>A value inside a single-quoted PowerShell string.</summary>
        private static string Quote(string value) => value.Replace("'", "''");
    }
}
