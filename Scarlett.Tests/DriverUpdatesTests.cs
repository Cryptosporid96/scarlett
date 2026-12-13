using Scarlett.Services.Drivers;
using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Settings → Updates and about → Drivers: reading ASUS's and Lenovo's catalogs (shapes taken from their answers for
    /// the ROG Xbox Ally X, RC73XA, and the Legion Go 2, 83N0, on 2026-12-12), matching drivers to devices, the install
    /// rules and the elevated scripts.
    /// </summary>
    public class DriverUpdatesTests
    {
        private const string Sha = "01B051D78847E376D587B0B4245BE00EE335758A1D817198B344ED92C7DC8E62";
        private const string Sha2 = "49298CF3CED48EBFD84A2E76A5F38B0D0230D0EA3D4839AC2C5D6894DDB8B0A9";

        private static string AsusFile(string version, string date, string host = "dlcdnets.asus.com", string hw = @"PCI\\VEN_1002&DEV_150E&REV_C7", string args = "/SUPPRESSMSGBOXES /VERYSILENT /NORESTART", string sha = Sha) =>
            $$"""
            { "Version": "V{{version}}", "Title": "AMD Graphics Driver", "FileSize": "828.92 MB", "ReleaseDate": "{{date}}", "IsRelease": "1",
              "DownloadUrl": { "Global": "https://{{host}}/pub/ASUS/IOTHMD/Image/Driver/Graphics/53087/AMD_Graphic_DriverOnly_ROG_AMD_Z_V{{version}}_53087.exe?model=RC73XA", "China": "" },
              "ExeModule": "AMD_Graphic_DriverOnly_ROG_AMD_Z_V{{version}}_53087.exe%%{{args}}", "Reboot": "1", "sha256": "{{sha}}",
              "HardwareInfoList": [ { "hardwareid": "{{hw}}", "date": null, "version": null } ] }
            """;

        private static string Asus(params (string Group, string Files)[] groups) =>
            "{ \"Result\": { \"Obj\": [" + string.Join(",", groups.Select(g => $"{{ \"Name\": \"{g.Group}\", \"Files\": [{g.Files}] }}")) + "] }, \"Status\": \"SUCCESS\" }";

        [Fact]
        public void AsusGivesTheNewestGraphicsDriverWithItsSilentSwitches()
        {
            var drivers = AsusCatalog.Parse(Asus(("Graphics", AsusFile("32.0.32029.2010", "2026/12/07") + "," + AsusFile("32.0.32015.7029", "2026/11/06"))));
            var d = Assert.Single(drivers);
            Assert.Equal(DriverSource.Asus, d.Source);
            Assert.Equal(DriverKind.Graphics, d.Kind);
            Assert.Equal("32.0.32029.2010", d.Version);
            Assert.Equal("/SUPPRESSMSGBOXES /VERYSILENT /NORESTART", d.Arguments);
            Assert.Equal(Sha, d.Sha256);
            Assert.True(d.NeedsRestart);
            Assert.Equal(new[] { @"PCI\VEN_1002&DEV_150E&REV_C7" }, d.HardwareIds);
            Assert.Equal(new DateTime(2026, 12, 7), d.Released);
            Assert.StartsWith("https://dlcdnets.asus.com/", d.Url);
        }

        [Fact]
        public void AsusSkipsOtherHostsOddSwitchesMissingHashesAndOtherCategories()
        {
            Assert.Empty(AsusCatalog.Parse(Asus(("Graphics", AsusFile("32.0.1.1", "2026/12/07", host: "example.com")))));
            Assert.Empty(AsusCatalog.Parse(Asus(("Graphics", AsusFile("32.0.1.1", "2026/12/07", args: "/S & calc.exe")))));
            Assert.Empty(AsusCatalog.Parse(Asus(("Graphics", AsusFile("32.0.1.1", "2026/12/07", sha: "abc")))));
            Assert.Empty(AsusCatalog.Parse(Asus(("Graphics", AsusFile("32.0.1.1", "2026/12/07", hw: "")))));
            Assert.Empty(AsusCatalog.Parse(Asus(("Card Reader", AsusFile("32.0.1.1", "2026/12/07")))));
            Assert.Empty(AsusCatalog.Parse("{ \"Result\": \"\", \"Status\": \"SUCCESS\" }"));
        }

        [Fact]
        public void AsusBiosIsOfferedOnlyWhenNewer()
        {
            string json = Asus(("BIOS Update(Windows)", """{ "Title": "BIOS Update for Windows", "Version": "319", "ReleaseDate": "2026/10/14" }"""));
            var offer = AsusCatalog.Bios(json, "RC73XA.318");
            Assert.NotNull(offer);
            Assert.Equal("319", offer!.Version);
            Assert.Equal("318", offer.Installed);
            Assert.Null(AsusCatalog.Bios(json, "RC73XA.319"));
            Assert.Null(AsusCatalog.Bios(json, "garbled"));
        }

        private static string LenovoItem(string title, string version, string type = "EXE", string host = "download.lenovo.com", string os = "Windows 11 (64-bit)") =>
            $$"""
            { "Title": "{{title}}", "DocId": "DS577405", "OperatingSystemKeys": ["{{os}}"],
              "Files": [ { "Name": "x", "Version": "{{version}}", "TypeString": "{{type}}", "Size": "402.93 MB",
                "URL": "https://{{host}}/consumer/mobiles/xfvg077fvy5wxkh0.exe", "SHA256": "{{Sha2.ToLowerInvariant()}}", "Date": { "Unix": 1796637780000 } } ] }
            """;

        private static string Lenovo(params string[] items) => "{ \"message\": \"succeed\", \"body\": { \"DownloadItems\": [" + string.Join(",", items) + "] } }";

        [Fact]
        public void LenovoGivesItsDriversByTitleAndItsBiosForALink()
        {
            var (drivers, bios) = LenovoCatalog.Parse(Lenovo(
                LenovoItem("AMD VGA Driver for Windows 11 (64-bit) - Legion Go 8ASP2, Legion Go 8AHP2", "AMD_32.0.23033.5002"),
                LenovoItem("BIOS Update for Windows 11 (64-bit) - Legion Go 8ASP2", "RRCN17WW"),
                LenovoItem("Legion Space Application for Windows 11 (64-bit)", "1.4.4.21"),
                LenovoItem("AMD Chipset Driver for Windows 10", "AMD_8.07.16.2041_PSP_5.46.0.0", os: "Windows 10 (64-bit)"),
                LenovoItem("Realtek Audio Driver for Windows 11 (64-bit)", "RTK_6.0.10016.1;Nahimic_5.0.7.1", host: "evil.example")));
            var vga = Assert.Single(drivers);
            Assert.Equal("AMD VGA Driver", vga.Title);
            Assert.Equal(DriverKind.Graphics, vga.Kind);
            Assert.Equal(Sha2, vga.Sha256);
            Assert.Equal(LenovoCatalog.SilentArguments, vga.Arguments);
            Assert.Empty(vga.HardwareIds);
            Assert.Equal("https://pcsupport.lenovo.com/us/en/downloads/DS577405", vga.Page);
            Assert.NotNull(bios);
            Assert.Equal("RRCN17WW", LenovoCatalog.Bios(bios, "RRCN16WW")!.Version);
            Assert.Null(LenovoCatalog.Bios(bios, "RRCN17WW"));
            Assert.Null(LenovoCatalog.Bios(bios, "N3CN29WW")); // another family is never compared
        }

        [Theory]
        [InlineData("V32.0.32029.2010", null, "32.0.32029.2010")]
        [InlineData("AMD_32.0.23033.5002", null, "32.0.23033.5002")]
        [InlineData("AMD_8.07.16.2041_I2C_1.2.0.130_PSP_5.46.0.0", "PSP", "5.46.0.0")]
        [InlineData("V3.6.2.1438Sub1", null, "3.6.2.1438")]
        [InlineData("RTK_6.0.10016.1;Nahimic_5.0.7.1", "RTK", "6.0.10016.1")]
        public void VersionsAreReadFromTheCatalogsWritings(string text, string? label, string expected) =>
            Assert.Equal(Version.Parse(expected), DriverVersion.Parse(text, label));

        [Fact]
        public void MissingVersionPartsCountAsZero()
        {
            Assert.False(DriverVersion.IsNewer(new Version(32, 0, 23033), new Version(32, 0, 23033, 0)));
            Assert.True(DriverVersion.IsNewer(new Version(32, 0, 32029, 2010), new Version(32, 0, 23033, 5002)));
        }

        private static InstalledDevice Gpu(string version) => new(@"PCI\VEN_1002&DEV_150E&SUBSYS_19541043&REV_C7\4&1", "AMD Radeon(TM) Graphics", "DISPLAY", version,
            new[] { @"PCI\VEN_1002&DEV_150E&SUBSYS_19541043&REV_C7", @"PCI\VEN_1002&DEV_150E&REV_C7", @"PCI\VEN_1002&DEV_150E&CC_030000" });

        private static DriverPackage Package(DriverSource source, string version, params string[] ids) =>
            new(source, DriverKind.Graphics, source == DriverSource.Lenovo ? "AMD VGA Driver for Windows 11" : "AMD Graphics Driver", version, null,
                "https://x/y.exe", Sha, 1, "/S", true, ids);

        [Fact]
        public void AsusDriversMatchByHardwareIdAndOnlyWhenNewer()
        {
            var newer = Package(DriverSource.Asus, "32.0.32029.2010", @"PCI\VEN_1002&DEV_150E&REV_C7");
            Assert.Single(DriverMatching.Match(new[] { newer }, new[] { Gpu("32.0.23033.5002") }));
            Assert.Empty(DriverMatching.Match(new[] { newer }, new[] { Gpu("32.0.32029.2010") }));
            Assert.Empty(DriverMatching.Match(new[] { Package(DriverSource.Asus, "32.0.40000.1", @"PCI\VEN_1002&DEV_1681") }, new[] { Gpu("32.0.23033.5002") }));
        }

        [Fact]
        public void LenovoDriversMatchByRuleAndOnlyInTheSameNumbering()
        {
            Assert.Single(DriverMatching.Match(new[] { Package(DriverSource.Lenovo, "AMD_32.0.23033.5002") }, new[] { Gpu("32.0.21001.9024") }));
            Assert.Empty(DriverMatching.Match(new[] { Package(DriverSource.Lenovo, "AMD_32.0.23033.5002") }, new[] { Gpu("32.0.23033.5002") }));
            var wifi = new DriverPackage(DriverSource.Lenovo, DriverKind.Network, "Mediatek WLAN Driver for Windows 11", "MTK_26.40.2.589", null, "https://x/y.exe", Sha, 1, "/S", true, Array.Empty<string>());
            var card = new InstalledDevice(@"PCI\VEN_14C3&DEV_7925\1", "MediaTek Wi-Fi 7", "NET", "3.4.2.1304", new[] { @"PCI\VEN_14C3&DEV_7925" });
            Assert.Empty(DriverMatching.Match(new[] { wifi }, new[] { card })); // 26.x against 3.x: not the same series
        }

        [Fact]
        public void OneDriverPerDeviceTheNewerAndTheMakersOnATie()
        {
            var gpu = Gpu("32.0.1.1");
            var maker = new DriverOffer(Package(DriverSource.Asus, "32.0.32029.2010"), gpu);
            var windowsSame = new DriverOffer(Package(DriverSource.WindowsUpdate, "32.0.32029.2010") with { Title = "AMD - Display" }, gpu);
            var windowsNewer = new DriverOffer(Package(DriverSource.WindowsUpdate, "32.0.40000.1") with { Title = "AMD - Display" }, gpu);
            Assert.Equal(DriverSource.Asus, Assert.Single(DriverMatching.OnePerDevice(new[] { windowsSame, maker })).Package.Source);
            Assert.Equal(DriverSource.WindowsUpdate, Assert.Single(DriverMatching.OnePerDevice(new[] { maker, windowsNewer })).Package.Source);
        }

        [Fact]
        public void InstallsWaitForNoGameTheChargerAndThirtyPercent()
        {
            Assert.Equal(DriverInstallBlock.None, DriverMatching.Block(false, false, true, 30, false, false));
            Assert.Equal(DriverInstallBlock.None, DriverMatching.Block(false, false, true, null, false, false));
            Assert.Equal(DriverInstallBlock.GameRunning, DriverMatching.Block(true, true, false, 5, true, false));
            Assert.Equal(DriverInstallBlock.GameFrozen, DriverMatching.Block(false, true, true, 90, false, false));
            Assert.Equal(DriverInstallBlock.OnBattery, DriverMatching.Block(false, false, false, 90, false, false));
            Assert.Equal(DriverInstallBlock.BatteryLow, DriverMatching.Block(false, false, true, 29, false, false));
            Assert.Equal(DriverInstallBlock.Downloading, DriverMatching.Block(false, false, true, 80, true, false));
            Assert.Equal(DriverInstallBlock.Busy, DriverMatching.Block(false, false, true, 80, false, true));
        }

        [Theory]
        // As a Legion Go 2 was offered them on 2026-12-12.
        [InlineData("Advanced Micro Devices, Inc. Sensor Driver Update (1.1.0.37)", "1.1.0.37", "Advanced Micro Devices, Inc. Sensor Driver Update")]
        [InlineData("Realtek SoftwareComponent Driver Update (1.0.1018.0)", "1.0.1018.0", "Realtek SoftwareComponent Driver Update")]
        [InlineData("ASIX - Net - 10/26/2018 12:00:00 AM - 3.20.1.0", "3.20.1.0", "ASIX - Net - 10/26/2018 12:00:00 AM")]
        [InlineData("Advanced Micro Devices, Inc. - Display - 32.0.23033.5002", "32.0.23033.5002", "Advanced Micro Devices, Inc. - Display")]
        [InlineData("Lenovo - Firmware - RRCN17WW", null, "Lenovo - Firmware - RRCN17WW")]
        [InlineData("Some Driver Update (Beta)", null, "Some Driver Update (Beta)")]
        public void WindowsUpdateTitlesGiveTheVersionAndTheName(string title, string? version, string name)
        {
            Assert.Equal(version, DriverMatching.WindowsUpdateVersion(title));
            Assert.Equal(name, DriverMatching.WindowsUpdateName(title));
        }

        [Fact]
        public void WindowsUpdateClassesGiveTheKindAndFirmwareIsLeftOut()
        {
            Assert.Null(DriverMatching.WindowsUpdateKind("Firmware"));
            Assert.Equal(DriverKind.Graphics, DriverMatching.WindowsUpdateKind("Display"));
            Assert.Equal(DriverKind.Network, DriverMatching.WindowsUpdateKind("Networking"));
            Assert.Equal(DriverKind.Audio, DriverMatching.WindowsUpdateKind("Sound"));
            Assert.Equal(DriverKind.Other, DriverMatching.WindowsUpdateKind("OtherHardware"));
        }

        [Fact]
        public void ADriverWithoutAVersionIsNotListed()
        {
            var sensor = new InstalledDevice(@"ACPI\AMDI0080\0", "AMD Sensor Fusion Hub", "SENSOR", "1.1.0.30", new[] { @"ACPI\AMDI0080" });
            var versionless = new DriverPackage(DriverSource.WindowsUpdate, DriverKind.Other, "Some Driver Update (Beta)", "", null, null, null, 1, "", false, new[] { @"acpi\amdi0080" }, UpdateId: Guid.Empty.ToString());
            Assert.Empty(DriverMatching.Match(new[] { versionless }, new[] { sensor }));
            var dated = versionless with { Version = "1.1.0.37" };
            Assert.Single(DriverMatching.Match(new[] { dated }, new[] { sensor })); // hardware IDs match whatever their case
        }

        [Fact]
        public void LenovoVersionsAreShownAsCompared()
        {
            var audio = new DriverPackage(DriverSource.Lenovo, DriverKind.Audio, "Realtek Audio Driver", "RTK_6.0.10016.1;Nahimic_5.0.7.1", null, "https://x/y.exe", Sha, 1, "/S", true, Array.Empty<string>());
            Assert.Equal("6.0.10016.1", DriverMatching.ShownVersion(audio));
            Assert.Equal("1.1.0.37", DriverMatching.ShownVersion(audio with { Source = DriverSource.WindowsUpdate, Version = "1.1.0.37" }));
        }

        [Fact]
        public void TheGraphicsDeviceIsTheAmdAdapterNotAVirtualDisplay()
        {
            var virtualDisplay = new InstalledDevice(@"ROOT\DISPLAY\0000", "Virtual Display Driver", "DISPLAY", "26.12.3.103", new[] { @"Root\MttVDD" });
            Assert.Equal("32.0.23033.5002", DriverMatching.GraphicsDevice(new[] { virtualDisplay, Gpu("32.0.23033.5002") })?.Version);
        }

        [Fact]
        public void SignersAreTheMakerAndForGraphicsAmd()
        {
            Assert.Equal("ASUSTeK COMPUTER INC.", DriverScripts.Organisation("CN=ASUSTeK COMPUTER INC., O=ASUSTeK COMPUTER INC., L=Taipei, C=TW"));
            Assert.Equal("Lenovo (Beijing) Limited", DriverScripts.Organisation("CN=x, O=\"Lenovo (Beijing) Limited\", C=CN"));
            Assert.True(DriverScripts.SignerAllowed("CN=a, O=ASUSTeK COMPUTER INC., C=TW", DriverSource.Asus, DriverKind.Audio));
            Assert.False(DriverScripts.SignerAllowed("CN=a, O=ASUSTeK COMPUTER INC., C=TW", DriverSource.Lenovo, DriverKind.Graphics));
            Assert.True(DriverScripts.SignerAllowed("CN=a, O=Advanced Micro Devices Inc., C=US", DriverSource.Lenovo, DriverKind.Graphics));
            Assert.False(DriverScripts.SignerAllowed("CN=a, O=Advanced Micro Devices Inc., C=US", DriverSource.Lenovo, DriverKind.Audio));
            Assert.False(DriverScripts.SignerAllowed("CN=ASUSTeK, C=TW", DriverSource.Asus, DriverKind.Graphics)); // no O=
        }

        [Fact]
        public void TheInstallScriptChecksItsOwnCopyAndRefusesUnsafeValues()
        {
            var offer = new DriverOffer(Package(DriverSource.Asus, "32.0.32029.2010", @"PCI\VEN_1002&DEV_150E&REV_C7") with { Arguments = "/SUPPRESSMSGBOXES /VERYSILENT /NORESTART" }, Gpu("32.0.1.1"));
            string? Install(DriverOffer o, string file) => DriverScripts.InstallBatch(new[] { new DriverBatchItem(o, file) }, Guid.Empty, null);
            var script = Install(offer, @"C:\Users\me\AppData\Local\Packages\Scarlett_x\TempState\Drivers\a.exe");
            Assert.NotNull(script);
            Assert.Contains($"$hash = '{Sha}'", script);
            Assert.Contains("Get-AuthenticodeSignature", script);
            Assert.Contains("Checkpoint-Computer", script);
            Assert.Contains("pnputil.exe /export-driver", script);
            Assert.Contains("'ASUSTeK Computer'", script);
            Assert.Null(Install(offer, @"C:\Users\o'brien\a.exe"));
            Assert.Null(Install(offer with { Device = offer.Device with { InstanceId = "PCI\\X'; calc" } }, @"C:\a.exe"));
            Assert.Null(Install(offer with { Package = offer.Package with { Arguments = "/S \"x\"" } }, @"C:\a.exe"));
            Assert.Null(DriverScripts.ItemScript(new DriverBatchItem(offer, null))); // a maker's package needs its checked download
            Assert.Null(DriverScripts.RollBack(@"..\..\Windows", Guid.Empty));
            Assert.NotNull(DriverScripts.RollBack("20261212-181500-0a1b2c3d", Guid.Empty));
        }

        [Fact]
        public void ABatchRunsEachDriverInItsOwnBlockUnderOnePrompt()
        {
            var gpu = new DriverOffer(Package(DriverSource.Asus, "32.0.32029.2010", @"PCI\VEN_1002&DEV_150E&REV_C7") with { Arguments = "/VERYSILENT" }, Gpu("32.0.1.1"));
            var wifi = gpu with { Package = gpu.Package with { Source = DriverSource.WindowsUpdate, UpdateId = Guid.NewGuid().ToString() } };
            var script = DriverScripts.InstallBatch(new[] { new DriverBatchItem(wifi, null), new DriverBatchItem(gpu, @"C:\a.exe") }, Guid.Empty, @"C:\Users\me\TempState\Drivers\hold-x.txt");
            Assert.NotNull(script);
            Assert.Contains("RunItem 0 {", script);
            Assert.Contains("RunItem 1 {", script);
            Assert.Contains("$hold = 'C:\\Users\\me\\TempState\\Drivers\\hold-x.txt'", script);
            Assert.Contains("'Scarlett: before driver updates'", script);
            // A failure ends its own driver, not the script: no exit inside a driver's block.
            int blocks = script!.IndexOf("RunItem 0 {", StringComparison.Ordinal);
            Assert.DoesNotContain("exit ", script.Substring(blocks, script.LastIndexOf("exit 0", StringComparison.Ordinal) - blocks));
            Assert.Null(DriverScripts.InstallBatch(new[] { new DriverBatchItem(gpu, @"C:\a.exe") }, Guid.Empty, @"C:\Users\o'brien\hold.txt"));
            Assert.Null(DriverScripts.InstallBatch(Array.Empty<DriverBatchItem>(), Guid.Empty, null));
        }

        [Fact]
        public void EachDriverOfABatchIsReadFromTheResultFile()
        {
            var lines = DriverScripts.ReadResult(new[] { "0=start", "0.signer=ASUSTeK COMPUTER INC.", "0=3010", "1=start", "2=held" });
            Assert.Equal(new DriverItemState(true, false, DriverScriptResult.InstalledNeedsRestart), DriverScripts.ItemState(lines, 0));
            Assert.Equal(new DriverItemState(true, false, null), DriverScripts.ItemState(lines, 1));
            Assert.Equal(new DriverItemState(false, true, null), DriverScripts.ItemState(lines, 2));
            Assert.Equal(new DriverItemState(false, false, null), DriverScripts.ItemState(lines, 3));
            Assert.Equal(DriverScriptResult.WrongSigner, DriverScripts.ItemState(DriverScripts.ReadResult(new[] { "4=14" }), 4).Result);
        }

        [Fact]
        public void ExitCodesBecomeResults()
        {
            Assert.Equal(DriverScriptResult.Declined, DriverScripts.ResultOf(1223, null));
            Assert.Equal(DriverScriptResult.Installed, DriverScripts.ResultOf(null, 0));
            Assert.Equal(DriverScriptResult.InstalledNeedsRestart, DriverScripts.ResultOf(null, 3010));
            Assert.Equal(DriverScriptResult.HashMismatch, DriverScripts.ResultOf(null, 12));
            Assert.Equal(DriverScriptResult.WrongSigner, DriverScripts.ResultOf(null, 14));
            Assert.Equal(DriverScriptResult.Failed, DriverScripts.ResultOf(null, 1));
            var lines = DriverScripts.ReadResult(new[] { "restore=made", "backup=C:\\x", "installer=0", "junk" });
            Assert.Equal("made", lines["restore"]);
            Assert.Equal(3, lines.Count);
        }
    }
}
