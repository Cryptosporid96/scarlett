using Scarlett.Services.Devices;
using Scarlett.Services.Power;
using System;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A Legion Go's video memory: the helper's "vram" request and answers, the sizes ↔ index mapping (the firmware stores an
    /// index into the BIOS's own list, never megabytes), and that the helper only ever writes an index of that list to the
    /// one feature, and never restarts anything.
    /// </summary>
    public sealed class LegionVideoMemoryTests
    {
        private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";

        /// <summary>What a Go 2 lists (BIOS RRCN16WW): 512 MB, 1 GB to 16 GB, 24 GB.</summary>
        private static readonly long[] Go2Sizes =
            new long[] { 512 }.Concat(Enumerable.Range(1, 16).Select(gb => gb * 1024L)).Append(24576).ToArray();

        private const string Go2List = "512,1024,2048,3072,4096,5120,6144,7168,8192,9216,10240,11264,12288,13312,14336,15360,16384,24576";

        private static string Helper => LegionScripts.HelperScript(new LegionScripts.HelperSettings(
            LegionHelperProtocol.PipeName, Sid, LegionModel.MinWatts, 30, null));

        [Fact]
        public void TheFeatureIsLegionSpacesDirectBiosId()
        {
            Assert.Equal(0x0D010201u, LenovoFirmware.UmaFrameBufferSize);
            Assert.Equal(218169857u, LenovoFirmware.UmaFrameBufferSize);
            Assert.Equal(18, Go2Sizes.Length);
        }

        [Fact]
        public void VideoMemoryCameWithProtocolSix()
        {
            Assert.Equal(6, LegionHelperProtocol.VideoMemoryVersion);
            Assert.True(LegionHelperProtocol.Version >= LegionHelperProtocol.VideoMemoryVersion);
            Assert.True(LegionHelperProtocol.VideoMemoryVersion > LegionHelperProtocol.LightVersion);
            Assert.True(LegionHelperProtocol.VideoMemoryVersion > LegionHelperProtocol.LowFloorVersion);
        }

        [Fact]
        public void RequestLines()
        {
            Assert.Equal("vram", LegionVideoMemory.Request(null));
            Assert.Equal("vram 12", LegionVideoMemory.Request(12));
            Assert.Equal("vram 0", LegionVideoMemory.Request(0));
            Assert.Equal("7 vram 11", LegionHelperProtocol.Request(7, LegionVideoMemory.Request(11)));
        }

        [Fact]
        public void AnswersAsTheHelperWritesThem()
        {
            Assert.Equal("ok vram index 12 sizes " + Go2List, LegionVideoMemory.ReadAnswer(12, Go2Sizes));
            Assert.Equal("ok vram index - sizes " + Go2List, LegionVideoMemory.ReadAnswer(null, Go2Sizes));
            Assert.Equal("ok vram index 11 was 12 sizes " + Go2List, LegionVideoMemory.SetAnswer(11, 12, Go2Sizes));
            Assert.Equal("ok vram index - was 12 sizes " + Go2List, LegionVideoMemory.SetAnswer(null, 12, Go2Sizes));
            Assert.Equal("ok vram index 0 sizes -", LegionVideoMemory.ReadAnswer(0, Array.Empty<long>()));
        }

        [Fact]
        public void ReadsAnAnswer()
        {
            var read = LegionVideoMemory.Parse("ok vram index 12 sizes " + Go2List);
            Assert.NotNull(read);
            Assert.Equal(12u, read!.Index);
            Assert.Equal(Go2Sizes, read.Megabytes);
            Assert.Null(read.Was);

            var written = LegionVideoMemory.Parse("ok vram index 11 was 12 sizes " + Go2List);
            Assert.Equal(11u, written!.Index);
            Assert.Equal(12u, written.Was);
            Assert.Equal(Go2Sizes, written.Megabytes);

            // An index that couldn't be read.
            var unread = LegionVideoMemory.Parse("ok vram index - sizes " + Go2List);
            Assert.Null(unread!.Index);
            Assert.Equal(18, unread.Megabytes.Count);
        }

        [Theory]
        [InlineData("ok vram index 12 sizes -")]
        [InlineData("ok vram index 12 sizes 512,x,2048")]
        [InlineData("ok vram index 12 sizes 512,0,2048")]
        [InlineData("ok vram index 12 sizes 512,,2048")]
        [InlineData("ok vram index 12 sizes -512")]
        [InlineData("ok vram index 12")]
        public void SizesThatDontReadAreNone(string answer) => Assert.Empty(LegionVideoMemory.Parse(answer)!.Megabytes);

        [Theory]
        [InlineData(null)]
        [InlineData("error no video memory setting")]
        [InlineData("error bad request")] // an older helper
        [InlineData("ok light power 1")]
        [InlineData("ok vramx index 1 sizes 512")]
        public void AnythingElseIsNoReading(string? answer) => Assert.Null(LegionVideoMemory.Parse(answer));

        [Fact]
        public void NoSettingIsTold()
        {
            Assert.True(LegionVideoMemory.Missing("error no video memory setting"));
            Assert.False(LegionVideoMemory.Missing("error bad request"));
            Assert.False(LegionVideoMemory.Missing(null));
        }

        [Fact]
        public void TheHelpersAnswersRoundTrip()
        {
            var read = LegionVideoMemory.Parse(LegionVideoMemory.SetAnswer(3, 12, Go2Sizes))!;
            Assert.Equal((3u, 12u), (read.Index!.Value, read.Was!.Value));
            Assert.Equal(Go2Sizes, read.Megabytes);
        }

        [Fact]
        public void StoredIndexIsASizeOfTheList()
        {
            Assert.Equal(12288, LegionVideoMemory.MegabytesAt(Go2Sizes, 12));
            Assert.Equal(512, LegionVideoMemory.MegabytesAt(Go2Sizes, 0));
            Assert.Equal(24576, LegionVideoMemory.MegabytesAt(Go2Sizes, 17));
            Assert.Null(LegionVideoMemory.MegabytesAt(Go2Sizes, 18));
            Assert.Null(LegionVideoMemory.MegabytesAt(Go2Sizes, null));
            Assert.Null(LegionVideoMemory.MegabytesAt(Array.Empty<long>(), 0));
        }

        [Fact]
        public void SizeMapsToItsIndexOnlyWhenListed()
        {
            Assert.Equal(12, LegionVideoMemory.IndexFor(Go2Sizes, 12288));
            Assert.Equal(0, LegionVideoMemory.IndexFor(Go2Sizes, 512));
            Assert.Equal(17, LegionVideoMemory.IndexFor(Go2Sizes, 24576));
            Assert.Null(LegionVideoMemory.IndexFor(Go2Sizes, 0)); // no Auto on this BIOS
            Assert.Null(LegionVideoMemory.IndexFor(Go2Sizes, 12000));
            Assert.Null(LegionVideoMemory.IndexFor(Go2Sizes, 20480));
            Assert.Null(LegionVideoMemory.IndexFor(Array.Empty<long>(), 512));
        }

        [Fact]
        public void IndexMustBeOneOfTheRowsInsideItsRange()
        {
            Assert.True(LegionVideoMemory.ValidIndex(12, 18, 0, 17));
            Assert.True(LegionVideoMemory.ValidIndex(0, 18, 0, 17));
            Assert.True(LegionVideoMemory.ValidIndex(17, 18, 0, 17));
            Assert.False(LegionVideoMemory.ValidIndex(18, 18, 0, 17));
            Assert.False(LegionVideoMemory.ValidIndex(17, 18, 0, 16)); // past Max_Value
            Assert.False(LegionVideoMemory.ValidIndex(0, 18, 1, 17)); // below Min_Value
            Assert.False(LegionVideoMemory.ValidIndex(-1, 18, 0, 17));
            Assert.False(LegionVideoMemory.ValidIndex(100, 200, 0, 200)); // more than a request carries
        }

        [Fact]
        public void HelperReadsTheListFromTheFirmware()
        {
            Assert.Contains("$UmaFrame = [uint32]0x0D010201", Helper);
            Assert.Contains("-Query 'SELECT * FROM LENOVO_REPORT_DIRECT_BIOS_DATA WHERE Setup_ID = 218169857'", Helper);
            Assert.Contains("throw 'no video memory setting'", Helper);
            // The words LegionVideoMemory reads, the same as LegionDirect's.
            Assert.Contains("\"ok vram index $(Try-Feature $UmaFrame) sizes $sizes\"", Helper);
            Assert.Contains("\"ok vram index $(Try-Feature $UmaFrame) was $was sizes $sizes\"", Helper);
        }

        [Fact]
        public void HelperWritesOnlyAnIndexOfTheFirmwaresList()
        {
            Assert.Contains("Check ($n -eq 1 -or ($n -eq 2 -and $words[1] -match '^\\d{1,2}$'))", Helper);
            Assert.Contains("Check ($index -lt @($uma.Option_value).Count -and $index -ge [int]$uma.Min_Value -and $index -le [int]$uma.Max_Value)", Helper);
            // The list is read from the firmware before the check, for every request.
            int read = Helper.IndexOf("$uma = Uma-Row", StringComparison.Ordinal);
            int check = Helper.IndexOf("Check ($index -lt", StringComparison.Ordinal);
            int write = Helper.IndexOf("Set-Feature $UmaFrame ([uint32]$index)", StringComparison.Ordinal);
            Assert.True(read > 0 && read < check && check < write, $"read {read}, check {check}, write {write}");
            // The one write to video memory, and SetFeatureValue only inside Set-Feature.
            Assert.Single(Regex.Matches(Helper, Regex.Escape("Set-Feature $UmaFrame")));
            Assert.Equal(2, Regex.Matches(Helper, "SetFeatureValue").Count);
            Assert.Contains("catch { Forget $OtherClass; $null = (Firmware $OtherClass).SetFeatureValue($id, $value) }", Helper);
        }

        [Fact]
        public void HelperNeverRestartsTheDevice()
        {
            Assert.DoesNotContain("shutdown", Helper, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Restart-Computer", Helper, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Stop-Computer", Helper, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Win32Shutdown", Helper, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// On a Go 2 in Scarlett's control with a helper that takes "vram", a read that came back without the sizes (an
        /// error, no answer, or the BIOS's row not found) greys the row with a reason instead of leaving it out.
        /// </summary>
        [Fact]
        public void AGo2WhoseFirmwareGaveNoSizesSaysSo()
        {
            Assert.Equal("VideoMemoryNotReadable",
                LegionVideoMemory.UnavailableReason(knownToHave: true, preview: false, scarlettControl: true, helperNeeded: null, available: false, readFailed: true));
        }

        [Fact]
        public void TheGo2sOtherReasonsComeFirst()
        {
            Assert.Equal("NeedsScarlettPerformanceControl",
                LegionVideoMemory.UnavailableReason(true, false, scarlettControl: false, helperNeeded: "LegionHelperNeeded", available: false, readFailed: true));
            Assert.Equal("LegionHelperNeeded",
                LegionVideoMemory.UnavailableReason(true, false, scarlettControl: true, helperNeeded: "LegionHelperNeeded", available: false, readFailed: true));
        }

        [Theory]
        [InlineData(false, false, false, true)] // a Legion not known to have the setting: hidden when its firmware has none
        [InlineData(true, true, false, true)]   // a preview never asks the firmware
        [InlineData(true, false, true, true)]   // read: the row is usable, no reason
        [InlineData(true, false, false, false)] // no answer yet: nothing to say until it comes
        public void NoReasonOtherwise(bool knownToHave, bool preview, bool available, bool readFailed) =>
            Assert.Null(LegionVideoMemory.UnavailableReason(knownToHave, preview, scarlettControl: true, helperNeeded: null, available, readFailed));

        [Fact]
        public void TheReasonIsAStringInEveryLanguage()
        {
            string strings = System.IO.Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Strings");
            foreach (var file in System.IO.Directory.GetFiles(strings, "Resources.resw", System.IO.SearchOption.AllDirectories))
                Assert.Contains($"<data name=\"{LegionVideoMemory.NotReadableKey}\"", System.IO.File.ReadAllText(file));
        }

        [Fact]
        public void AnswersFitWellInsideALine()
        {
            Assert.True(LegionVideoMemory.SetAnswer(17, 12, Go2Sizes).Length < 200);
            // Only requests are limited; a request is short.
            Assert.True(LegionHelperProtocol.Request(999_999_999, LegionVideoMemory.Request(99)).Length < LegionHelperProtocol.MaxLine);
        }
    }
}
