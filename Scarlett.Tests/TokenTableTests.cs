using Scarlett.Layout;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// The token table a live rebuild puts the compiled values back from (TokenTable, used by LayoutTokens), with the
    /// focus ring's radius, which is worked out from the corner radius and the ring's gap unless a theme gives it.
    /// </summary>
    public sealed class TokenTableTests
    {
        // As LayoutTokens has them, in the same order (the ring's radius before the gap, which is how 11 got fixed).
        private static Dictionary<string, (Func<double> Get, Action<double> Set)> ShapeTokens() => new(StringComparer.Ordinal)
        {
            ["radiusMedium"] = (() => Shape.RadiusMedium, v => Shape.RadiusMedium = v),
            ["focusRingRadius"] = (() => Shape.FocusRingRadius, v => Shape.FocusRingRadius = v),
            ["ringGap"] = (() => Shape.RingGap, v => Shape.RingGap = v),
        };

        private static TokenTable<double> Table() => new(ShapeTokens(), _ => true,
            new Dictionary<string, Func<bool>>(StringComparer.Ordinal) { ["focusRingRadius"] = Shape.DeriveFocusRingRadius });

        private static void Apply(TokenTable<double> table, params (string Name, double Value)[] theme)
        {
            foreach (var (name, value) in theme) table.Set(name, value);
        }

        [Fact]
        public void TheFocusRingFollowsTheNextThemesCornersAfterARebuild()
        {
            var table = Table();
            try
            {
                Assert.Equal(11, Shape.FocusRingRadius);

                // Theme A changes the ring's gap (the ring's radius follows), then Scarlett Default, then theme B changes
                // the corner radius only.
                Apply(table, ("ringGap", 4));
                Assert.Equal(12, Shape.FocusRingRadius);
                table.ResetToCompiled();
                Assert.Equal(11, Shape.FocusRingRadius);
                Apply(table, ("radiusMedium", 12));
                Assert.Equal(15, Shape.FocusRingRadius);

                // A theme that gives the ring a radius of its own: back to Default, then B, and the ring follows B again.
                table.ResetToCompiled();
                Apply(table, ("focusRingRadius", 20));
                Assert.Equal(20, Shape.FocusRingRadius);
                table.ResetToCompiled();
                Assert.Equal(11, Shape.FocusRingRadius);
                Apply(table, ("radiusMedium", 12), ("ringGap", 2));
                Assert.Equal(14, Shape.FocusRingRadius);
            }
            finally
            {
                table.ResetToCompiled();
            }
            Assert.Equal(8, Shape.RadiusMedium);
            Assert.Equal(3, Shape.RingGap);
            Assert.Equal(11, Shape.FocusRingRadius);
        }

        [Fact]
        public void AThemesRingRadiusEqualToTheDerivedOneIsKeptAsGiven()
        {
            var table = Table();
            try
            {
                // The theme gives the ring 11 (what it is worked out as at that moment), then a corner radius of 12: the
                // ring stays at the 11 it asked for rather than following the corners to 15.
                Assert.Equal(11, Shape.FocusRingRadius);
                Assert.False(table.Set("focusRingRadius", 11));
                Assert.True(table.Set("radiusMedium", 12));
                Assert.Equal(11, Shape.FocusRingRadius);

                // And a rebuild lets it follow the corners again.
                table.ResetToCompiled();
                Apply(table, ("radiusMedium", 12));
                Assert.Equal(15, Shape.FocusRingRadius);
            }
            finally
            {
                table.ResetToCompiled();
            }
            Assert.Equal(11, Shape.FocusRingRadius);
        }

        [Fact]
        public void ResetCountsWhatChangedAndSetSkipsTheSameValue()
        {
            double a = 1, b = 2;
            var table = new TokenTable<double>(new Dictionary<string, (Func<double> Get, Action<double> Set)>(StringComparer.Ordinal)
            {
                ["a"] = (() => a, v => a = v),
                ["b"] = (() => b, v => b = v),
            }, name => name != "b");
            Assert.False(table.Set("a", 1));
            Assert.False(table.Set("missing", 1));
            Assert.True(table.Set("a", 5));
            Assert.True(table.Set("b", 7));
            // Only the included token is put back.
            Assert.Equal(1, table.ResetToCompiled());
            Assert.Equal(1, a);
            Assert.Equal(7, b);
            Assert.Equal(0, table.ResetToCompiled());
        }
    }
}
