using Scarlett.Services;
using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Enhanced sleep on the Legion Go line-up: which device GamepadRestart switches (GamepadInterfaceIds and its setup
    /// script, the Ally's unchanged), where each model's power button hint goes (LegionSleepFacts), and the power button
    /// each handheld family offers (LegionPowerButton, AllyPowerButton).
    /// </summary>
    public sealed class LegionSleepTests
    {
        private static LegionModel Legion(string id) => LegionModel.Models.Single(model => model.Id == id);

        private static GamepadInterfaceIds Go => LegionSleepFacts.Gamepad(LegionControllerKind.Detachable);
        private static GamepadInterfaceIds GoS => LegionSleepFacts.Gamepad(LegionControllerKind.BuiltIn);

        // ── The Ally, unchanged ─────────────────────────────────────────

        [Fact]
        public void TheAllysPatternsAreTheOnesTheSetupAlwaysUsed()
        {
            Assert.Equal(@"^HID\\VID_0B05&PID_(1B4C|1ABE)&MI_[0-9A-F]{2}&IG_", GamepadInterfaceIds.Ally.HidPattern);
            Assert.Equal(@"^USB\\VID_0B05&PID_(1B4C|1ABE)&MI_", GamepadInterfaceIds.Ally.UsbPattern);
            Assert.Null(GamepadInterfaceIds.Ally.KeepPattern);
            Assert.Equal(1, GamepadInterfaceIds.Ally.ParentHops);
        }

        [Fact]
        public void TheAllysSetupScriptIsTheOneItAlwaysWas()
        {
            // GamepadRestart's setup script before it took the device from the handheld, character for character.
            const string before = """
                $ErrorActionPreference = 'Stop'
                Step 'find'
                $pad = Get-PnpDevice -PresentOnly | Where-Object { $_.InstanceId -match '^HID\\VID_0B05&PID_(1B4C|1ABE)&MI_[0-9A-F]{2}&IG_' } | Select-Object -First 1
                if (-not $pad) { Step 'no-gamepad'; exit 2 }
                $parent = (Get-PnpDeviceProperty -InstanceId $pad.InstanceId -KeyName 'DEVPKEY_Device_Parent').Data
                if (-not $parent -or $parent -notmatch '^USB\\VID_0B05&PID_(1B4C|1ABE)&MI_') { Step 'no-gamepad'; exit 2 }
                Step "found $parent"
                $principal = New-ScheduledTaskPrincipal -UserId 'ALLY\o''brien' -LogonType Interactive -RunLevel Highest
                $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
                function Pnp($verb) { New-ScheduledTaskAction -Execute 'conhost.exe' -Argument "--headless pnputil.exe /$verb `"$parent`"" }
                Register-ScheduledTask -TaskName 'ScarlettRestartController' -Action (Pnp 'restart-device') -Principal $principal -Settings $settings -Force | Out-Null
                Register-ScheduledTask -TaskName 'ScarlettControllerOff' -Action (Pnp 'disable-device') -Principal $principal -Settings $settings -Force | Out-Null
                $logon = New-ScheduledTaskTrigger -AtLogOn -User 'ALLY\o''brien'
                Register-ScheduledTask -TaskName 'ScarlettControllerOn' -Action (Pnp 'enable-device') -Trigger $logon -Principal $principal -Settings $settings -Force | Out-Null
                exit 0
                """;
            string now = GamepadRestartScript.Setup(@"ALLY\o'brien", GamepadInterfaceIds.Ally, "ScarlettRestartController", "ScarlettControllerOff", "ScarlettControllerOn");
            Assert.Equal(before.Replace("\r\n", "\n"), now.Replace("\r\n", "\n"));
        }

        [Theory]
        [InlineData(@"HID\VID_0B05&PID_1B4C&MI_02&IG_00\8&2f3a1b&0&0000", true)]
        [InlineData(@"HID\VID_0B05&PID_1ABE&MI_02&IG_00\8&2f3a1b&0&0000", true)]
        [InlineData(@"hid\vid_0b05&pid_1abe&mi_02&ig_00\8&2f3a1b&0&0000", true)]   // -match ignores case
        [InlineData(@"HID\VID_0B05&PID_1ABE&MI_02&COL01\8&2f3a1b&0&0000", false)]  // a vendor collection, not the gamepad
        [InlineData(@"HID\VID_0B05&PID_1ABE&IG_00\8&2f3a1b&0&0000", false)]        // the Ally's names its interface
        [InlineData(@"HID\VID_17EF&PID_61EB&IG_02\9&1d2c3b4a&0&0000", false)]      // a Legion's
        public void TheAllysGamepadCollection(string instanceId, bool expected) =>
            Assert.Equal(expected, GamepadInterfaceIds.Ally.IsGamepadCollection(instanceId));

        [Fact]
        public void TheAllySwitchesTheCollectionsOwnParent()
        {
            Assert.Equal(@"USB\VID_0B05&PID_1B4C&MI_02\7&1a&0&0002",
                GamepadInterfaceIds.Ally.InterfaceToSwitch(new[] { @"USB\VID_0B05&PID_1B4C&MI_02\7&1a&0&0002", @"USB\VID_0B05&PID_1B4C\6&2b&0&1" }));
            // Only the direct parent counts, as the script always had it.
            Assert.Null(GamepadInterfaceIds.Ally.InterfaceToSwitch(new[] { @"USB\VID_0B05&PID_1B4C\6&2b&0&1", @"USB\VID_0B05&PID_1B4C&MI_02\7&1a&0&0002" }));
        }

        // ── Go and Go 2 ─────────────────────────────────────────────────

        [Theory]
        [InlineData(@"HID\VID_17EF&PID_61EB&IG_02\9&1d2c3b4a&0&0000", true)]        // Go 2, Xbox mode, as read on one
        [InlineData(@"HID\VID_17EF&PID_6182&IG_02\9&1d2c3b4a&0&0000", true)]        // Go, Xbox mode
        [InlineData(@"HID\VID_17EF&PID_61EB&MI_00&IG_00\8&1d2c3b4a&0&0000", true)]  // a collection naming its interface
        [InlineData(@"hid\vid_17ef&pid_61eb&ig_02\9&1d2c3b4a&0&0000", true)]
        [InlineData(@"HID\VID_17EF&PID_61EC&IG_00\9&1d2c3b4a&0&0000", false)]       // DirectInput mode has no XInput gamepad
        [InlineData(@"HID\VID_17EF&PID_61ED&IG_00\9&1d2c3b4a&0&0000", false)]
        [InlineData(@"HID\VID_17EF&PID_61EB&MI_02&COL01\8&1d2c3b4a&0&0000", false)] // the vendor collection Legion L / R come on
        [InlineData(@"HID\VID_17EF&PID_60A0&IG_00\9&1d2c3b4a&0&0000", false)]       // another Lenovo product
        [InlineData(@"HID\VID_1A86&PID_E310&IG_00\9&1d2c3b4a&0&0000", false)]       // the Go S's controls
        public void TheGosAndGo2sGamepadCollection(string instanceId, bool expected) =>
            Assert.Equal(expected, Go.IsGamepadCollection(instanceId));

        [Theory]
        [InlineData(@"USB\VID_17EF&PID_61EB&MI_00\8&2a1b3c4d&0&0000", true)]   // the gamepad's interface on a Go 2
        [InlineData(@"USB\VID_17EF&PID_6182&MI_00\8&2a1b3c4d&0&0000", true)]
        [InlineData(@"USB\VID_17EF&PID_61EB&MI_01\8&2a1b3c4d&0&0001", false)]  // keyboard, mouse, touchpad
        [InlineData(@"USB\VID_17EF&PID_61EB&MI_02\8&2a1b3c4d&0&0002", false)]  // Legion L / R, back buttons, the controller's commands
        [InlineData(@"USB\VID_17EF&PID_61EB&MI_03\8&2a1b3c4d&0&0003", false)]  // the LampArray
        [InlineData(@"USB\VID_17EF&PID_61EB&IG_02\9&3c4d5e6f&0&0000", false)]  // the device xusb22 adds, not an interface
        [InlineData(@"USB\VID_17EF&PID_61EB\7&1a2b3c&0&4", false)]             // the whole receiver, every interface with it
        [InlineData(@"USB\VID_17EF&PID_61ED&MI_00\8&2a1b3c4d&0&0000", false)]  // not Xbox mode
        [InlineData(@"USB\VID_1A86&PID_E310&MI_00\8&2a1b3c4d&0&0000", false)]
        public void TheGosAndGo2sSwitchableInterface(string instanceId, bool expected) =>
            Assert.Equal(expected, Go.IsSwitchableInterface(instanceId));

        [Fact]
        public void OnAGo2TheGamepadsOwnInterfaceIsSwitched()
        {
            // The Go 2's chain as Windows lists it: the HID collection, the xusb22 device, interface 0, the composite device.
            var parents = new[]
            {
                @"USB\VID_17EF&PID_61EB&IG_02\9&3c4d5e6f&0&0000",
                @"USB\VID_17EF&PID_61EB&MI_00\8&2a1b3c4d&0&0000",
                @"USB\VID_17EF&PID_61EB\7&1a2b3c&0&4",
            };
            Assert.Equal(@"USB\VID_17EF&PID_61EB&MI_00\8&2a1b3c4d&0&0000", Go.InterfaceToSwitch(parents));
            // The same on the original Go's ids.
            Assert.Equal(@"USB\VID_17EF&PID_6182&MI_00\8&2a1b3c4d&0&0000",
                Go.InterfaceToSwitch(parents.Select(p => p.Replace("61EB", "6182")).ToArray()));
        }

        [Fact]
        public void AnInterfaceKeptOnIsNeverSwitched()
        {
            Assert.Null(Go.InterfaceToSwitch(new[] { @"USB\VID_17EF&PID_61EB&IG_02\9&3c&0&0000", @"USB\VID_17EF&PID_61EB&MI_02\8&2a&0&0002" }));
            Assert.Null(Go.InterfaceToSwitch(new[] { @"USB\VID_17EF&PID_61EB\7&1a2b3c&0&4" }));
            // Further up than three parents isn't looked at.
            Assert.Null(Go.InterfaceToSwitch(new[] { "A", "B", "C", @"USB\VID_17EF&PID_61EB&MI_00\8&2a&0&0000" }));
        }

        [Fact]
        public void TheGosKeptInterfacesAreTheOnesScarlettUses()
        {
            Assert.Equal(new[] { 1, 2, 3 }, Go.KeepInterfaces);
            Assert.Equal(new[] { 3, 6 }, GoS.KeepInterfaces);
            Assert.Equal(@"&MI_(01|02|03)(\\|$)", Go.KeepPattern);
            Assert.True(Go.ThroughXusb);
            Assert.Equal(3, Go.ParentHops);
        }

        [Fact]
        public void TheLegionSetupScriptWalksUpAndRefusesTheKeptInterfaces()
        {
            string script = GamepadRestartScript.Setup(@"LEGION\player", Go, "R", "Off", "On");
            Assert.Contains($"-match '{Go.HidPattern}'", script);
            Assert.Contains("foreach ($hop in 1..3)", script);
            Assert.Contains($"if ($node -match '{Go.UsbPattern}') {{ $parent = $node; break }}", script);
            Assert.Contains($"if ($parent -match '{Go.KeepPattern}') {{ Step 'shared-interface'; exit 2 }}", script);
            Assert.Contains("pnputil.exe /$verb `\"$parent`\"", script);
            Assert.DoesNotContain("0B05", script);
        }

        // ── Go S ────────────────────────────────────────────────────────

        [Theory]
        [InlineData(@"HID\VID_1A86&PID_E310&IG_00\9&3c4d5e6f&0&0000", true)]
        [InlineData(@"HID\VID_1A86&PID_E311&MI_00&IG_00\8&3c4d5e6f&0&0000", true)]
        [InlineData(@"HID\VID_1A86&PID_E310&MI_06\8&3c4d5e6f&0&0000", false)]   // Legion L / R's collection
        [InlineData(@"HID\VID_1A86&PID_E312&IG_00\9&3c4d5e6f&0&0000", false)]
        public void TheGoSsGamepadCollection(string instanceId, bool expected) =>
            Assert.Equal(expected, GoS.IsGamepadCollection(instanceId));

        [Theory]
        [InlineData(@"USB\VID_1A86&PID_E310&MI_00\8&2a1b3c4d&0&0000", true)]
        [InlineData(@"USB\VID_1A86&PID_E310&MI_06\8&2a1b3c4d&0&0006", false)]  // Legion L / R
        [InlineData(@"USB\VID_1A86&PID_E311&MI_03\8&2a1b3c4d&0&0003", false)]  // the controller's settings
        [InlineData(@"USB\VID_1A86&PID_E310\7&1a2b3c&0&1", false)]
        public void TheGoSsSwitchableInterface(string instanceId, bool expected) =>
            Assert.Equal(expected, GoS.IsSwitchableInterface(instanceId));

        // ── Both ────────────────────────────────────────────────────────

        [Theory]
        [InlineData(0x17EF, 0x6182, true)]
        [InlineData(0x17EF, 0x61EB, true)]
        [InlineData(0x17EF, 0x61EC, false)]  // DirectInput mode: no XInput gamepad to wait for
        [InlineData(0x17EF, 0x61ED, false)]
        [InlineData(0x1A86, 0x6182, false)]
        [InlineData(0x0B05, 0x1B4C, false)]
        public void TheGosGamepadByItsUsbIds(int vendor, int product, bool expected) =>
            Assert.Equal(expected, Go.Matches((ushort)vendor, (ushort)product));

        [Fact]
        public void TheGamepadIdsAreTheBuiltInGamepadsOwn()
        {
            // Every id the switch looks for is one Scarlett already counts as the Legion's own controller.
            foreach (var ids in new[] { Go, GoS })
                foreach (var product in ids.ProductIds)
                    Assert.True(LegionButtons.IsBuiltInGamepad(ids.VendorId, product));
            Assert.Equal(new ushort[] { 0x6182, 0x61EB }, Go.ProductIds);
            Assert.Equal(new ushort[] { 0xE310, 0xE311 }, GoS.ProductIds);
        }

        // ── The power button ────────────────────────────────────────────

        [Theory]
        [InlineData("legion-go", false)]    // top edge, right
        [InlineData("legion-go-2", true)]   // top edge, left (Lenovo's user guide)
        [InlineData("legion-go-s", false)]  // top edge, right
        public void EachModelsPowerButtonSide(string id, bool left)
        {
            Assert.Equal(left, LegionSleepFacts.PowerButtonOnLeft(Legion(id)));
            Assert.Equal(left ? HintSide.Left : HintSide.Right, LegionPowerButton.For(Legion(id)).HintEdgeSide);
        }

        [Theory]
        [InlineData("legion-go", 0.034, 0.05)]     // just in from the right corner
        [InlineData("legion-go-2", 0.242, 0.061)]  // a quarter of the way in from the left
        [InlineData("legion-go-s", 0.048, 0.048)]  // just in from the right corner
        public void EachModelsRoundButtonWhereLenovosDrawingsPutIt(string id, double inset, double diameter)
        {
            IPowerButton button = LegionPowerButton.For(Legion(id));
            Assert.Equal(inset, button.HintInset);
            Assert.Equal(diameter, button.HintRoundDiameter);
        }

        [Fact]
        public void EveryLegionHasEnhancedSleepsPowerButton()
        {
            foreach (var model in LegionModel.Models)
            {
                IPowerButton button = LegionPowerButton.For(model);
                Assert.True(button.CanRun);
                Assert.True(button.NeedsTraceFamily);       // heard through Windows' power events, after the one-time grant
                Assert.Null(button.HasXboxButton);           // listens first, as for a model it doesn't know
                Assert.InRange(button.HintInset, 0.02, 0.3);
                Assert.InRange(button.HintRoundDiameter ?? 0, 0.03, 0.08);
                // Experimental on the original Legion Go and the Go S; the Legion Go 2 is fully supported.
                Assert.Equal(model.IsExperimental ? "EnhancedSleepExperimentalNote" : null, button.NoteKey);
                Assert.Equal("EnhancedSleepNeedsApprovalHandheld", button.NeedsApprovalKey);
                Assert.Equal("SetUpEnhancedSleepDescriptionHandheld", button.SetUpDescriptionKey);
            }
        }

        [Fact]
        public void TheAllysPowerButtonIsUnchanged()
        {
            foreach (var model in AllyModel.Models)
            {
                IPowerButton button = new AllyPowerButton(model, known: true);
                Assert.True(button.CanRun);
                Assert.True(button.NeedsTraceFamily);
                Assert.Equal(model.HasXboxButton, button.HasXboxButton);
                Assert.Equal(HintSide.Right, button.HintEdgeSide);
                Assert.Equal(model.BoardPrefix is "RC71L" or "RC72L" ? 0.09 : 0.058, button.HintInset);
                Assert.Null(button.NoteKey);
                Assert.Equal("EnhancedSleepNeedsApproval", button.NeedsApprovalKey);
                Assert.Equal("SetUpEnhancedSleepDescription", button.SetUpDescriptionKey);
            }
        }
    }
}
