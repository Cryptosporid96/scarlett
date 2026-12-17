using Scarlett.Services;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class DiscordRulesTests
    {
        [Fact]
        public void TheTilesPressF18ToF20OneKeyEach()
        {
            Assert.Equal("F18", DiscordRules.KeyName(DiscordRules.MuteKey));
            Assert.Equal("F19", DiscordRules.KeyName(DiscordRules.DeafenKey));
            Assert.Equal("F20", DiscordRules.KeyName(DiscordRules.OverlayKey));
            var keys = new[] { DiscordRules.MuteKey, DiscordRules.DeafenKey, DiscordRules.OverlayKey };
            Assert.Equal(3, keys.Distinct().Count());
            // Not keys Scarlett's own hardware types: a back paddle's stand-in F13 / F14, the Ally's held buttons F21 / F22.
            Assert.DoesNotContain(keys, k => k is 0x7C or 0x7D or 0x84 or 0x85);
        }

        [Fact]
        public void KeysAreNamedAsDiscordShowsThem()
        {
            Assert.Equal("F1", DiscordRules.KeyName(0x70));
            Assert.Equal("F24", DiscordRules.KeyName(0x87));
            Assert.Equal("0x41", DiscordRules.KeyName(0x41));
        }

        [Fact]
        public void KeysCarryTheScanCodesOfAKeyboardsOwnF13ToF24()
        {
            Assert.Equal(0x69, DiscordRules.ScanCode(DiscordRules.MuteKey));
            Assert.Equal(0x6A, DiscordRules.ScanCode(DiscordRules.DeafenKey));
            Assert.Equal(0x6B, DiscordRules.ScanCode(DiscordRules.OverlayKey));
            Assert.Equal(0x64, DiscordRules.ScanCode(0x7C)); // F13
            Assert.Equal(0x6E, DiscordRules.ScanCode(0x86)); // F23
            Assert.Equal(0x76, DiscordRules.ScanCode(0x87)); // F24 is out of the run
            Assert.Equal(0, DiscordRules.ScanCode(0x41));
        }

        [Theory]
        // Discord not running wins: nothing would hear the key, whatever else holds.
        [InlineData(false, false, false, nameof(DiscordRules.PressStep.NotRunning))]
        [InlineData(false, true, true, nameof(DiscordRules.PressStep.NotRunning))]
        // The first press ever says which key to set in Discord instead of pressing it, even over a game that refuses keys.
        [InlineData(true, false, false, nameof(DiscordRules.PressStep.Explain))]
        [InlineData(true, false, true, nameof(DiscordRules.PressStep.Explain))]
        // After that: a game running as administrator is said, anything else is pressed.
        [InlineData(true, true, true, nameof(DiscordRules.PressStep.Blocked))]
        [InlineData(true, true, false, nameof(DiscordRules.PressStep.Press))]
        // The step by name: the enum is internal, and a theory's parameters must be public.
        public void APressSaysWhyWhenItCouldReachNothing(bool running, bool explained, bool blocked, string step) =>
            Assert.Equal(step, DiscordRules.Press(running, explained, blocked).ToString());

        [Fact]
        public void TheNewestAppFolderIsFoundByVersionNotByName()
        {
            // An update leaves the old folder until Discord's next start; "1.0.10000" sorts before "1.0.9188" as text.
            Assert.Equal("app-1.0.10000", DiscordRules.NewestAppFolder(new[] { "app-1.0.9188", "app-1.0.10000", "packages" }));
            Assert.Equal("app-1.0.9188", DiscordRules.NewestAppFolder(new[] { "packages", "app-1.0.9188", "Update.exe" }));
            // Folders that aren't an app folder, or whose version can't be read, are passed over.
            Assert.Null(DiscordRules.NewestAppFolder(new[] { "packages", "app-", "app-latest", "SquirrelTemp" }));
            Assert.Null(DiscordRules.NewestAppFolder(System.Array.Empty<string>()));
        }

        [Fact]
        public void OnlyDiscordsAppWindowIsBroughtUpNotItsOverlay()
        {
            Assert.True(DiscordRules.IsAppWindow(exStyle: 0x100 /* WS_EX_WINDOWEDGE */, titleLength: 7));
            // Untitled helper windows, and the overlay: a tool window, click-through, never taking the focus.
            Assert.False(DiscordRules.IsAppWindow(0, 0));
            Assert.False(DiscordRules.IsAppWindow(0x80 /* WS_EX_TOOLWINDOW */, 7));
            Assert.False(DiscordRules.IsAppWindow(0x20 /* WS_EX_TRANSPARENT */, 7));
            Assert.False(DiscordRules.IsAppWindow(0x08000000 /* WS_EX_NOACTIVATE */, 7));
        }

        [Fact]
        public void StableComesFirstThenPtbThenCanary()
        {
            Assert.Equal(new[] { "Discord", "DiscordPTB", "DiscordCanary" }, DiscordRules.Builds);
            Assert.True(DiscordRules.StartWaitMs > DiscordRules.StartPollMs);
        }
    }
}
