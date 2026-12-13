using Microsoft.UI.Xaml;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Pages
{
    // The frame and Home drawn from a theme other than Scarlett Default: the theme this start draws (Extensions.ActiveTheme:
    // the one selected in the theme store, or in a Debug build the package a dev-theme file in LocalState names), which
    // arranges every screen at start-up (StartTheme); and, in a Debug build with a dev-theme file only, a switch of the
    // development theme while Scarlett runs (docs/layout-renderer.md, "The proof"), which draws only the frame and Home
    // again, the other screens taking the new package's layouts at the next start. Nothing here runs under Scarlett
    // Default without a dev-theme file.
    public sealed partial class ShellPage
    {
        /// <summary>Home's parts by name, as the layouts place them.</summary>
        private readonly Dictionary<string, FrameworkElement> _homeParts;

        /// <summary>The frame's parts by name and the shell's own elements for its smart primitives by node type, as the shell's layouts place them.</summary>
        private readonly Dictionary<string, FrameworkElement> _shellParts, _shellSmart;

        /// <summary>The frame as drawn now, with Scarlett Default as loaded at start-up.</summary>
        private ArrangedShell _shellArranged;

        /// <summary>Home as drawn now (Scarlett Default's layout from start-up until a development theme is applied).</summary>
        private ArrangedHome _homeArranged;

        /// <summary>Where the screens other than the frame and Home took their layouts from at start-up: the start's theme and Scarlett Default.</summary>
        private readonly LayoutSources _layouts;

        /// <summary>The package Home is drawn from now, or null for Scarlett Default.</summary>
        private string? _devTheme;

        /// <summary>The load of the theme other than Scarlett Default drawn now, for drawing it again after an on-screen check failed.</summary>
        private ThemeLoadResult? _themeLoad;

        /// <summary>The package whose frame, or whose Home, failed the on-screen check: from then on Scarlett Default's is drawn in its place.</summary>
        private string? _frameFailedFor, _homeFailedFor;

        /// <summary>
        /// The theme the screens are arranged from at start-up, with the device <paramref name="scarlettDefault"/> was
        /// loaded for: the one this start draws, as App.OnLaunched loaded it once (Extensions.ActiveTheme.Loaded) to apply
        /// its token values. Null under Scarlett Default, in safe mode, or when the theme can't be used; then nothing is
        /// loaded or logged here. Its load's problems are logged once, here.
        /// </summary>
        private static ThemeLoadResult? StartTheme(ThemeLoadResult scarlettDefault)
        {
            var sources = ActiveTheme.Start.Sources(scarlettDefault);
            if (sources.Theme is not { } loaded) return null;
            foreach (var problem in loaded.Problems) DebugLogger.Log("[Layout] " + problem);
            return loaded;
        }

        /// <summary>
        /// Draws the frame and Home from the theme this start draws (from the start's load) when it isn't Scarlett
        /// Default, and, with a dev-theme file in a Debug build, listens for the file naming another package.
        /// </summary>
        private static bool _devThemeTaken;

        private void StartDevTheme()
        {
            if (DevPreview.ThemeSwitching)
            {
                DevPreview.ThemeFileChanged = name => DispatcherQueue.TryEnqueue(() => ApplyDevTheme(name, keepCursor: true));
                Lifetime.Defer(() => DevPreview.ThemeFileChanged = null, "DevPreview.ThemeFileChanged");
                // The file names the theme of the first page only: a page built again (Apply, a preview, the Keep theme
                // prompt) draws the theme it was built in. Safe mode draws Scarlett Default at start whatever the file
                // names; F9 still switches.
                if (!_devThemeTaken)
                {
                    _devThemeTaken = true;
                    if (NotDefault(DevPreview.Theme) is string id && !ActiveTheme.SafeMode) ApplyDevTheme(id, keepCursor: false, atStart: _layouts.Theme);
                    return;
                }
            }
            if (_layouts.Theme?.Theme is { } theme) ApplyDevTheme(theme.Id, keepCursor: false, atStart: _layouts.Theme);
        }

        /// <summary>
        /// Debug builds only, F10: the shell is built again twenty times in a row in the theme in use, with memory,
        /// handles and subscribers logged before and after (the leak check of docs/theme-packages.md's Risks). True when
        /// the key was this one.
        /// </summary>
        private bool DevRebuildKey(Windows.System.VirtualKey key)
        {
#if DEBUG
            if (key != Windows.System.VirtualKey.F10 || _inputHeld) return false;
            _ = _session.RebuildRepeatedly?.Invoke(20);
            return true;
#else
            return false;
#endif
        }

        /// <summary>F9: Scarlett Default and the dev-theme file's package (Blades when it names none) in turn.</summary>
        private void ToggleDevTheme() =>
            ApplyDevTheme(_devTheme != null ? ThemeLoader.DefaultId : NotDefault(DevPreview.Theme) ?? OfficialThemes.BladesId, keepCursor: true);

        private static string? NotDefault(string? id) => string.IsNullOrEmpty(id) || id == ThemeLoader.DefaultId ? null : id;

        /// <summary>
        /// Draws the frame and Home from the package <paramref name="name"/> (Scarlett Default for an empty name): the
        /// load <paramref name="atStart"/> when it is that package's (the start's theme, imported or official), otherwise
        /// the bundled package of that name, loaded once for both. The frame is the package's <c>shell.json</c>, or Scarlett Default's when it has none or
        /// its own can't be used; the cursor on the header stays on the button with the same ID, and the showing tab stays.
        /// With <paramref name="keepCursor"/> the cursor, while it is on Home, is saved as the region it is on and the game
        /// it is on, and put back on the same game in the same region (or where the new layout starts). The package's token
        /// values are applied, or the player's own colours given back. A package that isn't bundled is logged and
        /// ignored; one whose Home can't be drawn leaves Home on Scarlett Default, with the problems logged.
        /// </summary>
        /// <param name="again">Draw the package again although it is the one applied: one of its layouts just failed the on-screen check.</param>
        /// <param name="atStart">The package as loaded already (at start-up, or when it was drawn before), whose problems are logged already; null to load it here.</param>
        private void ApplyDevTheme(string name, bool keepCursor, bool again = false, ThemeLoadResult? atStart = null)
        {
            string id = name.Length == 0 ? ThemeLoader.DefaultId : name;
            if (id == (_devTheme ?? ThemeLoader.DefaultId) && !again) return;
            bool failedFrame = _frameFailedFor == id, failedHome = _homeFailedFor == id;
            if (atStart?.Theme?.Id != id) atStart = null;
            IPackageFiles? package = null;
            if (atStart == null && id != ThemeLoader.DefaultId && (package = HomeArrangement.Bundled(id)) == null)
            {
                DebugLogger.Log($"[Layout] theme: \"{id}\" isn't a theme package bundled with this build; ignored");
                return;
            }
            long started = Stopwatch.GetTimestamp();
            bool onHome = keepCursor && ShowingTab == _homeSurface && !_focus.Cursor.InFrame;
            var saved = _homeSurface.SaveCursor();
            bool toDefault = id == ThemeLoader.DefaultId;
            var scarlettDefault = _shellArranged.ScarlettDefault;
            var loaded = toDefault ? scarlettDefault : atStart ?? (ThemeLoader.LoadAndValidate(package!, HomeArrangement.Bundled) with { Device = scarlettDefault.Device });
            _themeLoad = toDefault ? null : loaded;
            // Another package's load problems are logged once, here (Scarlett Default's and the start's theme's were at
            // start-up); the frame's and Home's own follow.
            var problems = new List<LayoutProblem>();
            if (!toDefault && atStart == null) problems.AddRange(loaded.Problems);

            // The frame first, so the cursor's frame regions are the new ones before Home's are.
            _shellArranged.Layout?.Dispose();
            _shellArranged = ShellArrangement.ArrangeTheme(loaded, scarlettDefault, ShellFrame, _shellParts, _shellSmart, problems, failedFrame);
            MakeFocus(_shellArranged.Layout?.Plan);
            FrameDrawn(_shellArranged.Layout);

            _homeArranged.Layout?.Dispose();
            var homeProblems = new List<LayoutProblem>();
            _homeArranged = toDefault
                ? HomeArrangement.Arrange(HomeView, _homeParts, RowHost, scarlettDefault)
                : HomeArrangement.ArrangeTheme(loaded, HomeView, _homeParts, RowHost, _homeSurface.Model, GameFields.Create(() => _homeFeed.PausedKey), homeProblems,
                    failedHome);
            // Home's problems start with the load's, which are logged already.
            for (int i = toDefault ? 0 : loaded.Problems.Count; i < homeProblems.Count; i++) problems.Add(homeProblems[i]);
            if (_homeArranged.Theme != null) PackageTokens.Apply(_homeArranged.Theme);
            else PackageTokens.RestoreDefault(scarlettDefault.Theme);
            string? homeTheme = _homeArranged.Theme is { } theme && theme.Id != ThemeLoader.DefaultId ? theme.Id : null;
            bool ownFrame = !toDefault && _shellArranged.Kept == null;
            // The package counts as applied while either is drawn from it, so the next switch takes both back.
            _devTheme = homeTheme ?? (ownFrame ? id : null);
            _homeSurface.UseLayout(_homeArranged);
            // Home's regions are the new layout's now; the cursor is put back on them below, or where Home starts.
            if (ShowingTab == _homeSurface)
            {
                _focus.Redraw(_homeSurface.Focus);
                if (!onHome && !_focus.Cursor.InFrame && _focus.Start is { } start) _focus.Put(start);
            }

            if (onHome)
                CursorTo(_homeSurface.RestoreCursor(saved.Region, saved.Place, saved.Item));
            else if (keepCursor)
            {
                // At start the shell shows its first tab later, which draws the cursor then.
                RefreshFocusVisuals();
            }

            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
            // The package's own frame and Home are checked on screen later, once each is laid out.
            if (!toDefault) CheckOnScreen(id, ownFrame ? _shellArranged.Layout : null, _homeArranged.ScarlettDefaults ? null : _homeArranged.Layout);
            string applied = homeTheme ?? ThemeLoader.DefaultId;
            DebugLogger.Log($"[Layout] theme: {applied} applied in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms" +
                (applied != id ? $" (\"{id}\" couldn't be used for Home: {problems.Count} problem{(problems.Count == 1 ? "" : "s")}, Scarlett Default drawn instead)" : "") +
                (_shellArranged.Kept is { } kept ? $"; frame: Scarlett Default's, as {kept}" : ownFrame ? $"; frame: {id}'s" : ""));
        }

        /// <summary>
        /// The on-screen check of a package's frame and Home just drawn (docs/layout-renderer.md, section 7), once each:
        /// on the dispatcher after the frame has a size and, for Home, after Home has come on screen and set its regions
        /// for the layout, so what it shows and hides is measured as the player sees it. A layout drawn over by then is
        /// left alone. A failure is logged and the package is drawn again with Scarlett Default's layout for that surface,
        /// as a switch to a package whose layout can't be used does. Nothing here runs for Scarlett Default.
        /// </summary>
        private void CheckOnScreen(string id, RenderedLayout? frame, RenderedLayout? home)
        {
            if (frame != null) SurfaceArrangement.WhenLaidOut(ShellFrame, () => Check(frame, ShellFrame, isHome: false));
            if (home == null) return;
            if (_homeSurface.Presenting) SurfaceArrangement.WhenLaidOut(HomeView, () => Check(home, HomeView, isHome: true));
            else
            {
                void Presented()
                {
                    _homeSurface.Presented -= Presented;
                    SurfaceArrangement.WhenLaidOut(HomeView, () => Check(home, HomeView, isHome: true));
                }
                _homeSurface.Presented += Presented;
            }

            void Check(RenderedLayout drawn, FrameworkElement host, bool isHome)
            {
                if (drawn != (isHome ? _homeArranged.Layout : _shellArranged.Layout)) return;
                var problems = new List<LayoutProblem>();
                bool passed = HomeArrangement.OnScreen(drawn, host, problems);
                foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
                if (passed) return;
                DebugLogger.Log($"[Layout] {drawn.Plan.Surface}: {id}'s layout failed the on-screen check; Scarlett Default's is drawn in its place");
                if (isHome) _homeFailedFor = id;
                else _frameFailedFor = id;
                ApplyDevTheme(id, keepCursor: true, again: true, atStart: _themeLoad);
            }
        }
    }
}
