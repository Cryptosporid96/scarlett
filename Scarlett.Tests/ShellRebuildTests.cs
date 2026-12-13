using Scarlett.Surfaces;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The parts of a live rebuild of the shell that need no window (docs/theme-packages.md, section 3): where the player
    /// is, written and read back; when a rebuild may run; and the page's lifetime giving back what it holds.
    /// </summary>
    public sealed class ShellRebuildTests : IDisposable
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "scarlett-shell-" + Guid.NewGuid().ToString("N"));

        public ShellRebuildTests() => Directory.CreateDirectory(_folder);

        public void Dispose()
        {
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        private static ShellState Sample() => new()
        {
            ThemeId = "com.example.midnight",
            Tab = ShellTabs.Library,
            Cursor = new CursorState(false, "grid", 7, "steam:504230"),
            Picks = new Dictionary<string, string> { [ShellTabs.Home] = "steam:504230", [ShellTabs.Store] = "store:9NBLGGH4R315" },
            Library = new LibraryState("installed", "Name", "Steam", "cel"),
            Overlays = { new OverlayState(Overlays.GamePage, "Celeste", "steam:504230"), new OverlayState(Overlays.MediaViewer, Index: 2) },
            Settings = new SettingsState("appearance", "Midnight", true, new Dictionary<string, string> { ["appearance"] = "Midnight" }, "com.example.midnight"),
        };

        private static void AssertSame(ShellState expected, ShellState? actual)
        {
            Assert.NotNull(actual);
            Assert.Equal(expected.ThemeId, actual!.ThemeId);
            Assert.Equal(expected.Tab, actual.Tab);
            Assert.Equal(expected.Cursor, actual.Cursor);
            Assert.Equal(expected.Picks, actual.Picks);
            Assert.Equal(expected.Library, actual.Library);
            Assert.Equal(expected.Overlays, actual.Overlays);
            Assert.Equal(expected.Settings!.Category, actual.Settings!.Category);
            Assert.Equal(expected.Settings.Row, actual.Settings.Row);
            Assert.Equal(expected.Settings.InCategory, actual.Settings.InCategory);
            Assert.Equal(expected.Settings.Rows, actual.Settings.Rows);
            Assert.Equal(expected.Settings.ThemePage, actual.Settings.ThemePage);
        }

        [Fact]
        public void WhereThePlayerIsComesBackFromItsJsonByID()
        {
            var state = Sample();
            AssertSame(state, ShellState.FromJson(state.ToJson()));
        }

        [Fact]
        public void AnEmptyStateComesBackOnHomeWithNothingOpen()
        {
            var back = ShellState.FromJson(new ShellState { ThemeId = "scarlett.default" }.ToJson());
            Assert.NotNull(back);
            Assert.Equal(ShellTabs.Home, back!.Tab);
            Assert.Null(back.Cursor);
            Assert.Empty(back.Overlays);
            Assert.Null(back.Settings);
        }

        [Theory]
        [InlineData("")]
        [InlineData("not json")]
        [InlineData("[1, 2]")]
        public void JsonThatIsntAStateGivesNothing(string json) => Assert.Null(ShellState.FromJson(json));

        [Fact]
        public void TheFileAFailedRebuildLeavesIsReadOnceAndDeleted()
        {
            string path = Path.Combine(_folder, ShellStateFile.Name);
            Assert.True(ShellStateFile.Write(path, Sample(), "scarlett.default"));
            Assert.False(File.Exists(path + ".tmp"));

            var saved = ShellStateFile.Take(path);
            Assert.NotNull(saved);
            Assert.Equal("scarlett.default", saved!.PreviousThemeId);
            AssertSame(Sample(), saved.State);
            Assert.False(File.Exists(path));
            Assert.Null(ShellStateFile.Take(path));
        }

        [Fact]
        public void ABrokenStateFileIsDeletedAndGivesNothing()
        {
            string path = Path.Combine(_folder, ShellStateFile.Name);
            File.WriteAllText(path, "{ broken");
            Assert.Null(ShellStateFile.Take(path));
            Assert.False(File.Exists(path));
        }

        // ── When a rebuild may run ───────────────────────────────────────

        private static readonly ShellRebuildFacts Idle = new(LauncherInFront: true, GameStarting: false, ControlSwitchRunning: false,
            SignInOpen: false, MenuOverGame: false, Asleep: false, Rebuilding: false);

        [Fact]
        public void TheLauncherInFrontWithNothingInFlightRebuilds() => Assert.Equal(ShellRebuildBlock.None, ShellRebuildRules.Check(Idle));

        [Fact]
        public void EachThingInFlightHoldsTheRebuild()
        {
            Assert.Equal(ShellRebuildBlock.NotInFront, ShellRebuildRules.Check(Idle with { LauncherInFront = false }));
            Assert.Equal(ShellRebuildBlock.GameStarting, ShellRebuildRules.Check(Idle with { GameStarting = true }));
            Assert.Equal(ShellRebuildBlock.ControlSwitch, ShellRebuildRules.Check(Idle with { ControlSwitchRunning = true }));
            Assert.Equal(ShellRebuildBlock.SignIn, ShellRebuildRules.Check(Idle with { SignInOpen = true }));
            Assert.Equal(ShellRebuildBlock.MenuOverGame, ShellRebuildRules.Check(Idle with { MenuOverGame = true }));
            Assert.Equal(ShellRebuildBlock.Asleep, ShellRebuildRules.Check(Idle with { Asleep = true }));
            Assert.Equal(ShellRebuildBlock.Rebuilding, ShellRebuildRules.Check(Idle with { Rebuilding = true }));
            Assert.Equal(ShellRebuildBlock.Updating, ShellRebuildRules.Check(Idle with { Updating = true }));
        }

        [Fact]
        public void ARebuildUnderwayOrSleepIsSaidBeforeAnythingElse()
        {
            var all = new ShellRebuildFacts(false, true, true, true, true, true, true);
            Assert.Equal(ShellRebuildBlock.Rebuilding, ShellRebuildRules.Check(all));
            Assert.Equal(ShellRebuildBlock.Asleep, ShellRebuildRules.Check(all with { Rebuilding = false }));
            // A game starting is the reason the player can act on, rather than the launcher being behind it.
            Assert.Equal(ShellRebuildBlock.GameStarting, ShellRebuildRules.Check(Idle with { LauncherInFront = false, GameStarting = true }));
        }

        // ── The page's lifetime ──────────────────────────────────────────

        private static event Action? Something;

        [Fact]
        public void ALifetimeGivesBackWhatItHoldsLastFirst()
        {
            int alive = ShellLifetime.Alive;
            var order = new List<string>();
            var lifetime = new ShellLifetime();
            Action handler = () => { };
            lifetime.On(() => Something += handler, () => { Something -= handler; order.Add("event"); }, "Something");
            var disposable = lifetime.Add(new Disposable(() => order.Add("disposable")));
            lifetime.Defer(() => order.Add("deferred"));
            Assert.Equal(3, lifetime.Held);
            Assert.NotNull(Something);

            Assert.Equal(0, lifetime.Release());
            Assert.Equal(new[] { "deferred", "disposable", "event" }, order);
            Assert.Null(Something);
            Assert.Equal(0, lifetime.Held);
            Assert.True(lifetime.Disposed);
            Assert.True(disposable.Disposed);
            Assert.Equal(alive, ShellLifetime.Alive);

            // Twice gives back nothing more.
            Assert.Equal(0, lifetime.Release());
            Assert.Equal(3, order.Count);
        }

        [Fact]
        public void AReleaseThatThrowsDoesntStopTheOthers()
        {
            var released = new List<int>();
            var lifetime = new ShellLifetime();
            lifetime.Defer(() => released.Add(1));
            lifetime.Defer(() => throw new InvalidOperationException("gone"));
            lifetime.Defer(() => released.Add(3));
            Assert.Equal(1, lifetime.Release());
            Assert.Equal(new[] { 3, 1 }, released);
        }

        [Fact]
        public void AfterTheTeardownNothingIsHeldAgain()
        {
            var lifetime = new ShellLifetime();
            lifetime.Dispose();
            bool subscribed = false, deferred = false;
            lifetime.On(() => subscribed = true, () => { });
            lifetime.Defer(() => deferred = true);
            var late = lifetime.Add(new Disposable(() => { }));
            Assert.False(subscribed);
            Assert.True(deferred);
            Assert.True(late.Disposed);
            Assert.Equal(0, lifetime.Held);
        }

        private sealed class Disposable : IDisposable
        {
            private readonly Action _onDispose;
            public Disposable(Action onDispose) => _onDispose = onDispose;
            public bool Disposed { get; private set; }
            public void Dispose()
            {
                Disposed = true;
                _onDispose();
            }
        }
    }
}
