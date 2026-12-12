using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A theme applied live changes the palette, and every screen is built again from it. A brush or colour kept in a
    /// static field from the palette would keep the first theme's value until Scarlett restarts (Settings' tiles stayed
    /// a theme's purple after going back to Scarlett Default), so none may be. Palette.Clear and the illustration
    /// colours aren't theme tokens, so they may.
    /// </summary>
    public sealed class LiveColorsTests
    {
        private static readonly Regex StaticPaletteValue = new(
            @"static\s+readonly\s+(SolidColorBrush|Brush|Color)\s+\w+\s*=\s*(new(\s+SolidColorBrush)?\(\s*)?(Palette|ControllerMapPreview)\.(?!Clear\b|Illustration\.)",
            RegexOptions.Compiled);

        [Fact]
        public void NoStaticFieldKeepsAPaletteColourFromBeforeATheme()
        {
            string scarlett = Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett");
            var offenders = Directory.GetFiles(scarlett, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.Combine("Scarlett", "Theming")) && !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar))
                .SelectMany(f => File.ReadLines(f).Select((line, i) => (f, i, line)))
                .Where(x => StaticPaletteValue.IsMatch(x.line))
                .Select(x => $"{Path.GetRelativePath(scarlett, x.f)}:{x.i + 1}: {x.line.Trim()}")
                .ToList();
            Assert.True(offenders.Count == 0, "Make these properties (Palette.SharedPaint for a brush):\n" + string.Join("\n", offenders));
        }
    }
}
