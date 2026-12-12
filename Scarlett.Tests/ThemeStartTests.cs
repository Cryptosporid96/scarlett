using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Surfaces.Recovery;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Start-up, safe mode and recovery (docs/theme-packages.md, step 6): which theme a start draws and so which theme
    /// every arrangement gets (<see cref="ThemeStart"/>), the start marker's fallback as a start sees it, the
    /// <c>--safe-mode</c> switch, the View and ≡ hold's timing, and the compiled look of the recovery screens.
    /// </summary>
    public sealed class ThemeStartTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "scarlett-start-" + Guid.NewGuid().ToString("N"));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }

        private ThemeStore Store() => new(_root, PackageArchiveTests.Official);

        private const string DevId = "scarlett.dev.list-home";

        /// <summary>The bundled packages as a Debug build has them: Scarlett Default and the development theme.</summary>
        private static IPackageFiles? Bundled(string id) => id switch
        {
            ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
            DevId => new FolderPackageFiles(Path.Combine(Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!, DevId)),
            _ => null,
        };

        /// <summary>A start as App.OnLaunched makes it: a store opened afresh, as each start of Scarlett opens it.</summary>
        private ThemeStartState Start(bool safeMode = false, string? devTheme = null) => ThemeStart.Choose(Store, safeMode, devTheme, Bundled);

        private void InstallAndSelect(string id = "example.midnight")
        {
            var store = Store();
            Assert.Equal(StoreResult.Done, store.Install(store.Check(new MemoryStream(PackageArchiveTests.GoodTheme(id).Build()))));
            Assert.Equal(StoreResult.Done, store.Select(id));
        }

        private string Marker => Path.Combine(_root, ThemeStore.MarkerFile);

        private static ThemeLoadResult ScarlettDefault() => ThemeStart.LoadScarlettDefault(PackageArchiveTests.Official) with { Device = LayoutDevice.LivingRoom };

        // ── Which theme a start draws ────────────────────────────────────────

        [Fact]
        public void NothingImportedDrawsScarlettDefaultAndWritesNothing()
        {
            var start = Start();
            Assert.Same(ThemeStartState.ScarlettDefault, start);
            Assert.False(Directory.Exists(_root));
            // Every screen gets Scarlett Default's layouts only, exactly as before themes could be imported.
            var sources = start.Sources(ScarlettDefault());
            Assert.Null(sources.Theme);
            Assert.Equal(LayoutDevice.LivingRoom, sources.ScarlettDefault.Device);
        }

        [Fact]
        public void ScarlettDefaultSelectedWritesNoMarker()
        {
            InstallAndSelect();
            Store().Select(ThemeLoader.DefaultId);
            Assert.Same(ThemeStartState.ScarlettDefault, Start());
            Assert.False(File.Exists(Marker));
        }

        [Fact]
        public void TheSelectedThemeIsLoadedOnceAndEveryArrangementGetsItWithTheShellsDevice()
        {
            InstallAndSelect();
            var start = Start();
            Assert.Equal("example.midnight", start.ThemeId);
            Assert.True(start.Marked);
            Assert.False(start.TellsPlayer);
            Assert.True(File.Exists(Marker));
            Assert.Equal("example.midnight", start.Loaded?.Theme?.Id);

            var sources = start.Sources(ScarlettDefault());
            Assert.Same(start.Loaded!.Theme, sources.Theme!.Theme);
            Assert.Equal(LayoutDevice.LivingRoom, sources.Theme.Device);
            // A screen the theme has no layout of its own for is Scarlett Default's.
            var library = sources.Resolve(LibraryLayout.Surface, LibraryLayout.Resolve);
            Assert.NotNull(library.Plan);
            Assert.Null(library.DrawnFrom);
        }

        [Fact]
        public void TwoUnfinishedStartsFallBackAndTellThePlayer()
        {
            InstallAndSelect();
            Assert.Equal("example.midnight", Start().ThemeId);
            Assert.Equal("example.midnight", Start().ThemeId);
            var third = Start();
            Assert.Equal(ThemeLoader.DefaultId, third.ThemeId);
            Assert.Null(third.Loaded);
            Assert.Equal(("example.midnight", ThemeStartNote.FellBack), (third.NotUsedId, third.Note));
            Assert.True(third.TellsPlayer);
            Assert.Equal(ThemeLoader.DefaultId, Store().SelectedId);
        }

        [Fact]
        public void AStartThatFinishesNeverFallsBack()
        {
            InstallAndSelect();
            for (int i = 0; i < 4; i++)
            {
                Assert.Equal("example.midnight", Start().ThemeId);
                Store().ShellInteractive();
            }
            Assert.False(File.Exists(Marker));
        }

        [Fact]
        public void AThemeThatCantBeUsedGivesScarlettDefaultForThisStartAndKeepsTheSelection()
        {
            InstallAndSelect();
            var installed = Store().Index.Themes["example.midnight"].Current.Folder;
            File.WriteAllText(Path.Combine(_root, ThemeStore.ThemesFolder, "example.midnight", installed, "theme.json"), "{ not json");

            var start = Start();
            Assert.Equal(ThemeLoader.DefaultId, start.ThemeId);
            Assert.Null(start.Loaded);
            Assert.Equal(("example.midnight", ThemeStartNote.CantBeUsed), (start.NotUsedId, start.Note));
            Assert.True(start.TellsPlayer);
            Assert.Equal("example.midnight", Store().SelectedId);
            Assert.Null(start.Sources(ScarlettDefault()).Theme);
        }

        [Fact]
        public void SafeModeDrawsScarlettDefaultAndTouchesNothing()
        {
            InstallAndSelect();
            var start = Start(safeMode: true);
            Assert.Equal(ThemeLoader.DefaultId, start.ThemeId);
            Assert.Null(start.Loaded);
            Assert.False(start.Marked);
            Assert.Equal(("example.midnight", ThemeStartNote.SafeMode), (start.NotUsedId, start.Note));
            Assert.False(start.TellsPlayer);
            Assert.False(File.Exists(Marker));
            Assert.Equal("example.midnight", Store().SelectedId);
            // Safe mode wins over a development theme too.
            Assert.Equal(ThemeLoader.DefaultId, Start(safeMode: true, devTheme: DevId).ThemeId);
        }

        [Fact]
        public void TheDevelopmentThemeWinsOverTheStoreAndLeavesItAlone()
        {
            InstallAndSelect();
            var start = Start(devTheme: DevId);
            Assert.Equal(DevId, start.ThemeId);
            Assert.Equal(DevId, start.Loaded?.Theme?.Id);
            Assert.False(start.Marked);
            Assert.False(File.Exists(Marker));
            Assert.NotNull(start.Sources(ScarlettDefault()).Theme);
            // Scarlett Default named, or a package that isn't bundled: the store decides, or Scarlett Default.
            Assert.Equal("example.midnight", Start(devTheme: ThemeLoader.DefaultId).ThemeId);
            Assert.Same(ThemeStartState.ScarlettDefault, Start(devTheme: "scarlett.dev.nothing"));
        }

        [Fact]
        public void ScarlettDefaultLoadsFromTheOfficialThemesWithoutProblems()
        {
            var loaded = ThemeStart.LoadScarlettDefault(PackageArchiveTests.Official);
            Assert.Equal(ThemeLoader.DefaultId, loaded.Theme?.Id);
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            Assert.True(ThemeStart.LoadScarlettDefault(_ => null).Rejected);
        }

        // ── --safe-mode ──────────────────────────────────────────────────────

        [Theory]
        [InlineData(new string[0], null, false)]
        [InlineData(new[] { "--safe-mode" }, null, true)]
        [InlineData(new[] { "--SAFE-MODE" }, null, true)]
        [InlineData(new[] { "/safemode" }, null, true)]
        [InlineData(new[] { "-safe-mode" }, null, true)]
        [InlineData(new[] { "safe-mode" }, null, false)]
        [InlineData(new[] { "--safe-modes" }, null, false)]
        [InlineData(new[] { "--power-button-daemon" }, null, false)]
        [InlineData(new string[0], "--safe-mode", true)]
        [InlineData(new string[0], "  --other \"x y\" --safe-mode ", true)]
        [InlineData(new string[0], "\"--safe-mode\"", true)]
        [InlineData(new string[0], "\"C:\\path with --safe-mode\\file\"", false)]
        [InlineData(new string[0], "", false)]
        public void SafeModeIsReadFromTheCommandLineOrTheLaunchArguments(string[] args, string? launch, bool safe)
        {
            Assert.Equal(safe, StartArguments.Parse(args, launch).SafeMode);
        }

        [Fact]
        public void ARestartPassesTheSwitchItWasAskedFor()
        {
            Assert.Equal("--safe-mode", new StartArguments(SafeMode: true).ForRestart);
            Assert.Equal("", new StartArguments(SafeMode: false).ForRestart);
            Assert.True(StartArguments.Parse(null, new StartArguments(SafeMode: true).ForRestart).SafeMode);
            Assert.False(StartArguments.Parse(null, new StartArguments(SafeMode: false).ForRestart).SafeMode);
        }

        [Theory]
        [InlineData(@"C:\Users\p\Downloads\Midnight.scarlett-theme", true)]
        [InlineData(@"C:\Users\p\Downloads\MIDNIGHT.SCARLETT-THEME", true)]
        [InlineData(@"C:\Users\p\Downloads\Midnight.zip", false)]
        [InlineData(@"C:\Users\p\Downloads\Midnight.scarlett-theme.zip", false)]
        [InlineData(@"C:\Users\p\Downloads\session-timer.scarlett-plugin", true)]
        [InlineData(@"C:\Users\p\Downloads\session-timer.scarlett-plugin.js", false)]
        [InlineData("", false)]
        [InlineData(null, false)]
        public void OnlyThemeAndPluginPackagesAreHandedToExtensions(string? path, bool package)
        {
            Assert.Equal(package, StartArguments.IsPackageFile(path));
        }

        // ── The View and ≡ hold ──────────────────────────────────────────────

        [Fact]
        public void TheHoldOpensThePanelOnceAtThreeSeconds()
        {
            var hold = new RecoveryHold();
            Assert.False(hold.Update(true, true, 1000));
            Assert.False(hold.Update(true, true, 1000 + RecoveryHold.HoldMs - 1));
            Assert.True(hold.Update(true, true, 1000 + RecoveryHold.HoldMs));
            // Still held: not again.
            Assert.False(hold.Update(true, true, 1000 + 3 * RecoveryHold.HoldMs));
            // Let go and held again: again, three seconds later.
            Assert.False(hold.Update(false, true, 20000));
            Assert.False(hold.Update(true, true, 20016));
            Assert.True(hold.Update(true, true, 20016 + RecoveryHold.HoldMs));
        }

        [Fact]
        public void LettingEitherButtonGoStartsTheHoldOver()
        {
            var hold = new RecoveryHold();
            hold.Update(true, true, 0);
            Assert.False(hold.Update(true, true, 2900));
            Assert.False(hold.Update(false, true, 2916));
            Assert.False(hold.Update(true, true, 2932));
            Assert.False(hold.Update(true, true, 5900));
            Assert.True(hold.Update(true, true, 2932 + RecoveryHold.HoldMs));
        }

        [Fact]
        public void TimeTheHoldCantCountStartsItOver()
        {
            var hold = new RecoveryHold();
            hold.Update(true, true, 0);
            // Over a game, or while something else has the controller: never, and the count begins again after.
            Assert.False(hold.Update(true, false, 2000));
            Assert.False(hold.Update(true, false, 9000));
            Assert.False(hold.Update(true, true, 9016));
            Assert.False(hold.Update(true, true, 9016 + RecoveryHold.HoldMs - 1));
            Assert.True(hold.Update(true, true, 9016 + RecoveryHold.HoldMs));
        }

        [Fact]
        public void AResetForgetsTheHold()
        {
            var hold = new RecoveryHold();
            hold.Update(true, true, 0);
            hold.Reset();
            Assert.False(hold.Update(true, true, RecoveryHold.HoldMs));
            Assert.True(hold.Update(true, true, 2 * RecoveryHold.HoldMs));
        }

        // ── RecoveryLook ─────────────────────────────────────────────────────

        [Fact]
        public void TheRecoveryLookIsScarlettDefaultsCompiledValues()
        {
            var compiled = ThemeTokenValuesTests.CompiledValues();
            foreach (var (token, value) in RecoveryLook.Tokens)
            {
                Assert.True(compiled.TryGetValue(token, out var literal), $"{token} isn't a compiled token.");
                Assert.Equal(Number(literal!), value);
            }
            // The shade behind the panel is Scarlett's scrim.
            string palette = File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Theming", "Palette.cs"));
            Assert.Contains($"public const byte Scrim = 0x{RecoveryLook.ScrimAlpha:X2};", palette, StringComparison.Ordinal);
        }

        /// <summary>A compiled literal as a number: Rgb(0x0A0A0A) as 0xFF0A0A0A, Argb(...) as written, a number as itself.</summary>
        private static double Number(string literal)
        {
            if (literal.StartsWith("Rgb(0x", StringComparison.Ordinal)) return 0xFF000000u | uint.Parse(literal[6..^1], NumberStyles.HexNumber);
            if (literal.StartsWith("Argb(0x", StringComparison.Ordinal)) return uint.Parse(literal[7..^1], NumberStyles.HexNumber);
            return double.Parse(literal, NumberStyles.Float, CultureInfo.InvariantCulture);
        }
    }
}
