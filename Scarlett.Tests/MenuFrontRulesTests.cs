using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests
{
    public class MenuFrontRulesTests
    {
        [Theory]
        // Game Bar, open or its closed frame (the frame counts as the app inside it).
        [InlineData("GameBar", "ApplicationFrameWindow", true)]
        [InlineData("XboxGameBarWidgets", "", true)]
        [InlineData("ScarlettWidget", "", true)]
        // Windows' passing surfaces and the taskbar.
        [InlineData("StartMenuExperienceHost", "Windows.UI.Core.CoreWindow", true)]
        [InlineData("SearchHost", "", true)]
        [InlineData("ShellExperienceHost", "", true)]
        [InlineData("TextInputHost", "", true)]
        [InlineData("explorer", "Shell_TrayWnd", true)]
        [InlineData("explorer", "Shell_SecondaryTrayWnd", true)]
        // What counts as itself: the desktop, File Explorer, Settings, apps, games.
        [InlineData("explorer", "Progman", false)]
        [InlineData("explorer", "CabinetWClass", false)]
        [InlineData("SystemSettings", "ApplicationFrameWindow", false)]
        [InlineData("chrome", "Chrome_WidgetWin_1", false)]
        [InlineData("Taskmgr", "TaskManagerWindow", false)]
        [InlineData(null, null, false)]
        public void TheMenuLooksUnderGameBarAndWindowsPassingSurfaces(string? process, string? windowClass, bool expected) =>
            Assert.Equal(expected, MenuFrontRules.LookUnder(process, windowClass));

        [Fact]
        public void APlainWindowOnScreenIsACandidate() =>
            Assert.True(Candidate());

        [Fact]
        public void HiddenToolOrOverlayWindowsAreNot()
        {
            Assert.False(Candidate(visible: false));
            Assert.False(Candidate(cloaked: true));
            Assert.False(Candidate(minimized: true));
            Assert.False(Candidate(hasArea: false));
            Assert.False(Candidate(toolWindow: true));
            Assert.False(Candidate(noActivate: true));
            Assert.False(Candidate(clickThrough: true));
            Assert.False(Candidate(scarlettsOther: true));
            Assert.False(Candidate(process: "GameBar"));
            Assert.False(Candidate(windowClass: "Shell_TrayWnd"));
        }

        [Theory]
        [InlineData(true, "chrome", false)]
        [InlineData(true, null, false)]
        [InlineData(true, "LockApp", true)]
        [InlineData(true, "lockapp", true)]
        [InlineData(false, "chrome", true)]   // Windows' secure desktop has the input (UAC, Ctrl+Alt+Del)
        [InlineData(false, null, true)]
        public void NothingOpensOnTheLockScreenOrTheSecureDesktop(bool inputDesktopIsUsers, string? front, bool expected) =>
            Assert.Equal(expected, MenuFrontRules.Unavailable(inputDesktopIsUsers, front));

        private static bool Candidate(bool visible = true, bool cloaked = false, bool minimized = false, bool hasArea = true,
            bool toolWindow = false, bool noActivate = false, bool clickThrough = false, bool scarlettsOther = false,
            string? process = "notepad", string? windowClass = "Notepad") =>
            MenuFrontRules.Candidate(visible, cloaked, minimized, hasArea, toolWindow, noActivate, clickThrough, scarlettsOther, process, windowClass);
    }
}
