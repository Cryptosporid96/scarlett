using System;

namespace Scarlett.Surfaces.Themes
{
    /// <summary>
    /// How Settings and the preview reach the window that builds the shell again (docs/theme-packages.md, sections 4 and
    /// 5), set once by MainWindow (MainWindow.Preview.cs): Apply with the Keep theme prompt after it, the preview dialog's
    /// Apply and Leave, and dropping a preview or a prompt that the recovery panel's Reset theme has made moot. Each says
    /// why it couldn't, or null. UI thread.
    /// </summary>
    internal static class ThemeChange
    {
        /// <summary>Notes the theme as pending, builds the shell again in it, then asks "Keep it?": null, or why it couldn't.</summary>
        public static Func<string, string?>? Proposer { get; set; }

        /// <summary>The preview dialog's Apply: the theme previewed is pending, and the Keep theme prompt asks.</summary>
        public static Action? ApplyPreview { get; set; }

        /// <summary>The preview dialog's Leave: the theme in use again, back on the theme's page.</summary>
        public static Action? LeavePreview { get; set; }

        /// <summary>
        /// The recovery panel selected Scarlett Default and builds the shell in it: a preview or a Keep theme prompt still up
        /// ends without building anything itself.
        /// </summary>
        public static Action? Abandon { get; set; }

        /// <summary>Whether a preview or the Keep theme prompt is on (ThemeTrialFlow.Busy): nothing may close Scarlett then.</summary>
        public static Func<bool>? Busy { get; set; }

        /// <summary>A preview or the Keep theme prompt is on: the automatic update waits, as it would close Scarlett.</summary>
        public static bool TrialOn => Busy?.Invoke() == true;

        /// <summary>Apply and Reset theme: the theme pending, the shell built in it, and the Keep theme prompt. Null, or why it couldn't.</summary>
        public static string? Propose(string themeId) => Proposer is { } propose ? propose(themeId) : "No shell to apply the theme in.";

        /// <summary>
        /// As <see cref="Proposer"/>, for an update of the theme in use: the install runs once the shell can be built
        /// again and before it is. It installs the new version on trial and gives null, or why it couldn't (then nothing
        /// else happens). The shell is built in the new version and the Keep theme prompt asks; unless it is kept, the
        /// version before it is current again. Null, or why it couldn't.
        /// </summary>
        public static Func<string, Func<string?>, string?>? UpdateProposer { get; set; }

        /// <summary>An update of the theme in use: installed on trial, the shell built in it, and the Keep theme prompt. Null, or why it couldn't.</summary>
        public static string? ProposeUpdate(string themeId, Func<string?> install) =>
            UpdateProposer is { } propose ? propose(themeId, install) : "No shell to apply the theme in.";
    }
}
