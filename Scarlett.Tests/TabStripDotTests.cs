using Scarlett.Layout;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>A tabStrip's <c>dot</c>: under the icons unless the frame says <c>above</c>.</summary>
    public sealed class TabStripDotTests
    {
        private static (PlanNode? Tabs, List<LayoutProblem> Problems) Resolve(string dot)
        {
            var problems = new List<LayoutProblem>();
            var layout = LayoutParser.ParseLayout("layouts/shell.json", $$"""
                { "surface": "shell", "variants": { "default": { "type": "layer", "children": [
                  { "type": "part", "name": "shell.content" },
                  { "type": "tabStrip", "align": "center"{{dot}} } ] } } }
                """, problems);
            Assert.Empty(problems);
            var plan = LayoutResolver.Resolve(layout!, LayoutFile.DefaultVariant, problems, new Dictionary<string, TemplateFile>());
            return (plan?.Root.DescendantsAndSelf().FirstOrDefault(n => n.Type == "tabStrip"), problems);
        }

        [Fact]
        public void TheDotIsUnderTheIconsUnlessTheFrameSaysAbove()
        {
            var (none, noProblems) = Resolve("");
            Assert.Empty(noProblems.Where(p => p.IsError));
            Assert.False(none!.DotAbove);
            Assert.False(Resolve(""", "dot": "below" """).Tabs!.DotAbove);
            Assert.True(Resolve(""", "dot": "above" """).Tabs!.DotAbove);
        }
    }
}
