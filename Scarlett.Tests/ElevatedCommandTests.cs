using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Services.Sleep;
using Scarlett.Services.Devices;
using System;
using System.Diagnostics;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Scripts run as administrator go on powershell.exe's command line compressed. 0.2.1 sent the handoff to Scarlett
    /// as plain -EncodedCommand, which on an Ally without an Xbox button came to more than Windows' 32,767 characters:
    /// PowerShell never started and the admin prompt never showed. 0.2.6's Legion handoff, with the helper inside, came
    /// over again even compressed (the bootstrap went in as -EncodedCommand): the same silence on a Legion Go.
    /// </summary>
    public sealed class ElevatedCommandTests
    {
        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        private const string Family = "ScarlettWidget_33vtajdqryaqa";

        /// <summary>The longest handoff there is: to Scarlett, G-Helper switched off, and all the access Enhanced sleep asks for.</summary>
        private static string LongestHandoff() =>
            // Stands in for ArmouryCrateServices.StepPrologue, which isn't in the test project (about 330 characters).
            new string('#', 400) + "\n"
            + ArmouryCrateScripts.ChangeScript(false, ArmouryCrateScripts.SlotScript(true, widgetInstalled: true, Family),
                GHelperScripts.Off(Sid) + "\n" + PowerButtonAccess.HandoffScript(Sid, grant: true));

        /// <summary>
        /// The handoff to Scarlett on a Legion Go 2, put together as LegionSpace.SetEnabledAsync does: the helper with the
        /// Go 2's settings, the Game Bar slot change, and the longest ride-along (G-Helper switched off, the frame counter's
        /// access, Performance Log Users and the power button permission), under a long account name. The prologue stands
        /// in for ArmouryCrateServices.StepPrologue (not in the test project) with the longest nonce.
        /// </summary>
        private static string LegionHandoff()
        {
            const string prologue = """
                function Step($s) {
                    try {
                        if (-not (Test-Path 'HKLM:\SOFTWARE\Scarlett')) { New-Item 'HKLM:\SOFTWARE\Scarlett' -Force -ErrorAction Stop | Out-Null }
                        Set-ItemProperty 'HKLM:\SOFTWARE\Scarlett' ControlSwitchStep "9223372036854775806 $s" -ErrorAction Stop
                    } catch { }
                }
                Step 'approved'

                """;
            var go2 = LegionModel.Models.Single(m => m.Id == "legion-go-2");
            string helper = LegionScripts.HelperScript(new LegionScripts.HelperSettings(
                LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, go2.MaxWatts, go2.FanCurveFloor));
            string others = GHelperScripts.Off(Sid) + "\n" + PowerButtonAccess.HandoffScript(Sid, grant: true);
            string change = LegionScripts.ChangeScript(false, @"LEGIONGO2-HOME\averylongusername2026x",
                @"C:\Program Files\Scarlett\legion-power.ps1", helper,
                "Step 'widget'; " + ArmouryCrateScripts.SlotScript(true, widgetInstalled: true, Family, makersWidget: null), others);
            return prologue + "Step 'maker-off'\n" + change;
        }

        [Fact]
        public void TheLegionHandoffFitsWithRoomToSpare()
        {
            string script = LegionHandoff();
            string? arguments = ElevatedCommand.Arguments(script);
            Assert.NotNull(arguments);
            Assert.True(arguments!.Length < ElevatedCommand.MaxArguments / 2, $"{script.Length} characters of script, {arguments.Length} on the command line");
            Assert.Equal(script, ElevatedCommand.Unpack(arguments));
        }

        [Fact]
        public void TheArgumentsAreOneQuotedCommandWithNothingACommandLineChanges()
        {
            string arguments = ElevatedCommand.Arguments("Write-Output \"a \\\" b\" $env:TEMP 'é'")!;
            int start = arguments.IndexOf('"');
            Assert.EndsWith("-Command ", arguments.Substring(0, start), StringComparison.Ordinal);
            Assert.EndsWith("\"", arguments, StringComparison.Ordinal);
            string inside = arguments.Substring(start + 1, arguments.Length - start - 2);
            Assert.DoesNotContain('"', inside);
            Assert.DoesNotContain('\\', inside);
            Assert.All(inside, c => Assert.True(c is >= ' ' and <= '~', $"character {(int)c}"));
        }

        [Fact]
        public void TheScriptComesBackUnchanged()
        {
            string script = "Step 'approved'\r\n# Ünïcödé → kept\n" + LongestHandoff();
            Assert.Equal(script, ElevatedCommand.Unpack(ElevatedCommand.Arguments(script)!));
        }

        [Fact]
        public void TheLongestHandoffFitsWithRoomToSpare()
        {
            string? arguments = ElevatedCommand.Arguments(LongestHandoff());
            Assert.NotNull(arguments);
            Assert.True(arguments!.Length < ElevatedCommand.MaxArguments / 2, $"{arguments.Length} characters");
        }

        [Fact]
        public void TheSetupScriptFits()
        {
            Assert.NotNull(ElevatedCommand.Arguments(PowerButtonAccess.SetupScript(Sid, grant: true)));
            Assert.NotNull(ElevatedCommand.Arguments(PowerButtonAccess.SetupScript(Sid, grant: false)));
        }

        [Fact]
        public void TooLongEvenCompressedIsRefused()
        {
            // Random text doesn't compress.
            var random = new Random(7);
            var bytes = new byte[40000];
            random.NextBytes(bytes);
            Assert.Null(ElevatedCommand.Arguments(Convert.ToBase64String(bytes)));
        }

        [Fact]
        public void TheBootstrapParses()
        {
            if (!OperatingSystem.IsWindows()) return;
            Assert.Equal("", LegionScriptsTests.ParseErrors(ElevatedCommand.Bootstrap(ElevatedCommand.Pack("exit 0"))));
        }

        /// <summary>
        /// Run (not elevated): functions the script defines are there for the rest of it, its preference variables hold,
        /// and its exit code is PowerShell's, as the callers read it. With its streams redirected, Windows PowerShell writes
        /// anything besides output (such as progress while it prepares modules on a fresh machine) to stderr as CLIXML:
        /// only error records there fail the test.
        /// </summary>
        [Fact]
        public void PowerShellRunsTheScriptAndKeepsItsExitCode()
        {
            if (!OperatingSystem.IsWindows()) return;
            const string script = """
                $ErrorActionPreference = 'Stop'
                function Step($s) { [Console]::Out.Write("step $s;") }
                Step 'one'
                try { throw 'stop' } catch { Step 'caught' }
                if ($ErrorActionPreference -ne 'Stop') { exit 9 }
                exit 7
                """;
            using var process = Process.Start(new ProcessStartInfo("powershell.exe", ElevatedCommand.Arguments(script)!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            })!;
            // Both streams at once: reading one to the end first could leave PowerShell stuck writing the other.
            var error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            string errors = error.Result;
            Assert.True(!errors.Contains("S=\"Error\"", StringComparison.Ordinal), "PowerShell reported an error:\n" + errors);
            Assert.Equal("step one;step caught;", output.Trim());
            Assert.True(process.ExitCode == 7, $"exit code {process.ExitCode}, stderr:\n{errors}");
        }

        /// <summary>
        /// Run (not elevated): a script with both kinds of quote, a backslash before a quote, <c>$</c> that must not be
        /// expanded early, and text outside ASCII comes through as written, and its <c>exit 7</c> is PowerShell's code.
        /// </summary>
        [Fact]
        public void QuotesDollarsAndNonAsciiSurviveAndTheExitCodeReturns()
        {
            if (!OperatingSystem.IsWindows()) return;
            const string script = """
                $name = 'Zoë "quoted" \" end'
                $literal = '$notExpanded'
                $both = "it's $name; `$escaped"
                [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
                [Console]::Out.Write(($name, $literal, $both, 'Ünïcödé → ✓') -join '|')
                exit 7
                """;
            using var process = Process.Start(new ProcessStartInfo("powershell.exe", ElevatedCommand.Arguments(script)!)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new System.Text.UTF8Encoding(false),
            })!;
            var error = process.StandardError.ReadToEndAsync();
            string output = process.StandardOutput.ReadToEnd();
            process.WaitForExit();
            string errors = error.Result;
            Assert.True(!errors.Contains("S=\"Error\"", StringComparison.Ordinal), "PowerShell reported an error:\n" + errors);
            Assert.Equal("Zoë \"quoted\" \\\" end|$notExpanded|it's Zoë \"quoted\" \\\" end; $escaped|Ünïcödé → ✓", output.Trim());
            Assert.True(process.ExitCode == 7, $"exit code {process.ExitCode}, stderr:\n{errors}");
        }
    }
}
