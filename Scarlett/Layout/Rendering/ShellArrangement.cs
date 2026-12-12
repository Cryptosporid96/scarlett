using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using System.Collections.Generic;
using System.Diagnostics;

namespace Scarlett.Layout.Rendering
{
    /// <summary>
    /// The frame as drawn (null only when not even the last resort could be drawn; its header buttons and the content
    /// are its regions) and Scarlett Default as loaded at start-up, which Home and the Library are arranged from next
    /// without reading the package again. <see cref="Kept"/> says why Scarlett Default's frame was drawn when another package's was asked
    /// for (null when the package's own was drawn, or Scarlett Default's was asked for).
    /// </summary>
    internal sealed record ArrangedShell(RenderedLayout? Layout, ThemeLoadResult ScarlettDefault)
    {
        public string? Kept { get; init; }
    }

    /// <summary>
    /// Arranges the shell's frame (the backdrop, the place the showing tab goes, the header and the footer's hints) from
    /// Scarlett Default's <c>layouts/shell.json</c>, once, when the shell is built and before Home is arranged inside it.
    /// The package is the one embedded in the app, as Extensions.ActiveTheme loads it once for every arrangement; the
    /// theme this start draws, when it isn't Scarlett Default, is drawn over it next (<see cref="ArrangeTheme"/>). When the layout can't
    /// be used, each problem is logged once under [Layout] and the frame is arranged by
    /// <see cref="ShellLayout.LastResort"/>, which gives the same arrangement. The time it took is logged as
    /// "[Layout] shell: … ms", with the time spent reading, parsing and validating the whole package, which is done here
    /// once for the shell, Home and the Library. The frame binds no feed, so nothing here runs again after start-up, except in a
    /// Debug build when a development theme is switched (<see cref="ArrangeTheme"/>).
    /// </summary>
    internal static class ShellArrangement
    {
        /// <summary>
        /// Moves the frame's parts and the shell's own elements for its smart primitives (by node type) out of
        /// <paramref name="frame"/> into the layout's tree, which then fills it. <paramref name="device"/> is the device
        /// profile as Scarlett starts: the load carries it, so every surface arranged from it gets its layout's variant
        /// for that device.
        /// </summary>
        public static ArrangedShell Arrange(Grid frame, IReadOnlyDictionary<string, FrameworkElement> parts, IReadOnlyDictionary<string, FrameworkElement> smart,
            LayoutDevice device)
        {
            long started = Stopwatch.GetTimestamp();
            var timings = new LayoutTimings();
            // Scarlett Default as the one place every arrangement takes it from loads it, here, the first time it is asked for.
            var loaded = Extensions.ActiveTheme.ScarlettDefault(timings) with { Device = device };
            var problems = new List<LayoutProblem>();
            var drawn = DrawDefault(loaded, logged: 0, frame, Binding(frame, parts, smart), problems, timings, out bool lastResort);

            foreach (var problem in problems) DebugLogger.Log("[Layout] " + problem);
            DebugLogger.Log($"[Layout] shell: {Stopwatch.GetElapsedTime(started).TotalMilliseconds:0.0} ms ({timings}){(lastResort ? " (layout not used: last-resort arrangement)" : "")}");
            return new ArrangedShell(drawn, loaded);
        }

        /// <summary>
        /// Draws the frame into <paramref name="frame"/> again (the layout drawn before is disposed first) from
        /// <paramref name="theme"/>, a package already loaded and validated, whose load problems are logged by the caller:
        /// its own <c>shell.json</c>, or Scarlett Default's when it has none, its own can't be resolved or drawn, or it
        /// failed the on-screen check after it was last drawn (<paramref name="failedOnScreen"/>), with
        /// <see cref="ArrangedShell.Kept"/> saying which. At start-up for the theme this start draws when it isn't Scarlett
        /// Default (Scarlett Default's frame is drawn first by <see cref="Arrange"/>), and in a Debug build for a switch of
        /// the development theme. Problems go to <paramref name="problems"/>.
        /// </summary>
        public static ArrangedShell ArrangeTheme(ThemeLoadResult theme, ThemeLoadResult scarlettDefault, Grid frame,
            IReadOnlyDictionary<string, FrameworkElement> parts, IReadOnlyDictionary<string, FrameworkElement> smart, List<LayoutProblem> problems,
            bool failedOnScreen = false)
        {
            var timings = new LayoutTimings();
            var binding = Binding(frame, parts, smart);
            string? kept = null;
            RenderedLayout? drawn = null;
            if (!ReferenceEquals(theme, scarlettDefault))
            {
                if (theme.Theme == null || theme.Rejected) kept = "the package has errors";
                else if (theme.LayoutFails(ShellLayout.Surface)) kept = "its shell.json has errors";
                else if (ShellLayout.IsScarlettDefaults(theme.Theme)) kept = "the package has no shell.json";
                else if (failedOnScreen) kept = "its shell.json failed the on-screen check";
                else
                {
                    var result = ShellLayout.Resolve(theme, timings);
                    // The load's problems come first; the caller logs them.
                    for (int i = theme.Problems.Count; i < result.Problems.Count; i++) problems.Add(result.Problems[i]);
                    long drawing = Stopwatch.GetTimestamp();
                    if (result.Plan != null) drawn = LayoutRenderer.TryRender(result.Plan, frame, binding, problems);
                    timings.AddDraw(drawing);
                    if (drawn == null) kept = "its shell.json couldn't be used";
                    else DebugLogger.Log($"[Layout] shell ({theme.Theme.Id}): {timings}");
                }
            }
            // Scarlett Default's own load problems were logged at start-up.
            drawn ??= DrawDefault(scarlettDefault, scarlettDefault.Problems.Count, frame, binding, problems, timings, out _);
            return new ArrangedShell(drawn, scarlettDefault) { Kept = kept };
        }

        private static SurfaceBinding Binding(Grid frame, IReadOnlyDictionary<string, FrameworkElement> parts, IReadOnlyDictionary<string, FrameworkElement> smart) =>
            new() { Parts = parts, Smart = smart, Dispatcher = frame.DispatcherQueue };

        /// <summary>
        /// Draws Scarlett Default's frame from its load, or the last resort when it can't be used. The resolution's
        /// problems after the first <paramref name="logged"/> go to <paramref name="problems"/>.
        /// </summary>
        private static RenderedLayout? DrawDefault(ThemeLoadResult scarlettDefault, int logged, Grid frame, SurfaceBinding binding,
            List<LayoutProblem> problems, LayoutTimings timings, out bool lastResort)
        {
            var result = ShellLayout.Resolve(scarlettDefault, timings);
            for (int i = logged; i < result.Problems.Count; i++) problems.Add(result.Problems[i]);
            long drawing = Stopwatch.GetTimestamp();
            var drawn = result.Plan != null ? LayoutRenderer.TryRender(result.Plan, frame, binding, problems) : null;
            lastResort = drawn == null;
            if (lastResort) drawn = LayoutRenderer.TryRender(ShellLayout.LastResort(), frame, binding, problems);
            timings.AddDraw(drawing);
            return drawn;
        }
    }
}
