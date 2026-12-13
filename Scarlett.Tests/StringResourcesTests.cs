using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// Two branches can each add the same string name, and git merges them without a conflict; the resource compiler then
    /// fails the build on the duplicate. This catches it in the tests first.
    /// </summary>
    public class StringResourcesTests
    {
        [Fact]
        public void No_language_has_a_string_name_twice()
        {
            string strings = Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", "Strings");
            var problems = Directory.GetFiles(strings, "Resources.resw", SearchOption.AllDirectories)
                .SelectMany(file => XDocument.Load(file).Root!.Elements("data")
                    .GroupBy(data => (string?)data.Attribute("name"))
                    .Where(group => group.Count() > 1)
                    .Select(group => $"{Path.GetFileName(Path.GetDirectoryName(file))}: {group.Key}"))
                .ToList();
            Assert.Empty(problems);
        }
    }
}
