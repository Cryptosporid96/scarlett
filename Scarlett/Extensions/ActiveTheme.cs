using System;
using System.IO;
using Windows.Storage;

namespace Scarlett.Extensions
{
    /// <summary>
    /// The one place the app reaches the installed themes from (docs/theme-packages.md, step 6): the theme store under
    /// <c>LocalState\Extensions</c>, with the official themes embedded in the app. Settings' Themes page (step 5) and
    /// start-up, safe mode and recovery (step 6) both go through <see cref="Store"/>, so they always agree on what is
    /// installed and selected. Opened on first use; every call after that gets the same store.
    /// </summary>
    internal static partial class ActiveTheme
    {
        /// <summary>The store's folder: <c>LocalState\Extensions</c>, as extension-design.md has it.</summary>
        public static string Root => Path.Combine(ApplicationData.Current.LocalFolder.Path, "Extensions");

        private static readonly Lazy<ThemeStore> _store =
            new(() => new ThemeStore(Root, OfficialThemes.In(typeof(ActiveTheme).Assembly)));

        /// <summary>The installed themes, the selection and the start marker.</summary>
        public static ThemeStore Store => _store.Value;
    }
}
