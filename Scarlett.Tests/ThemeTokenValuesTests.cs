using Scarlett.Layout;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// A theme's token values (docs/layout-renderer.md, "Token values"): every token in the catalog can be set from a
    /// package and reaches the values the app applies at start-up, a value of the wrong kind or an unknown name is
    /// dropped, the app's table of where each token is kept names exactly the catalog's tokens, and Scarlett Default's
    /// theme.json holds the values the Theming code compiles in. The Theming code uses WinUI's types, so its values are
    /// read from its source: each token's property and the literal it starts with.
    /// </summary>
    public sealed class ThemeTokenValuesTests
    {
        private static string Source(string relative) => File.ReadAllText(Path.Combine(LayoutCatalogTests.RepoRoot(), "Scarlett", relative));

        /// <summary>The app's table of where each token is kept (LayoutTokens.cs): token name to the property holding it, such as "Palette.Background".</summary>
        private static Dictionary<string, string> TokenTable()
        {
            var table = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in Source(Path.Combine("Layout", "Rendering", "LayoutTokens.cs")).Split('\n'))
            {
                string text = line.Trim();
                if (!text.StartsWith("[\"", StringComparison.Ordinal)) continue;
                int nameEnd = text.IndexOf("\"]", StringComparison.Ordinal);
                const string getter = "(() => ";
                int get = text.IndexOf(getter, StringComparison.Ordinal);
                int getEnd = text.IndexOf(',', get);
                Assert.True(nameEnd > 2 && get > nameEnd && getEnd > get, $"Can't read the token table's line: {text}");
                Assert.True(table.TryAdd(text[2..nameEnd], text[(get + getter.Length)..getEnd]), $"{text[2..nameEnd]} is in the table twice.");
                // Its setter writes the same property it reads.
                Assert.Contains($"v => {text[(get + getter.Length)..getEnd]} = ", text, StringComparison.Ordinal);
            }
            return table;
        }

        /// <summary>
        /// The Theming code's settable properties and the literal each starts with, by class path ("Palette.Background",
        /// "Metrics.HomeRow.FocusHeight"): the lines written "public static T Name { get; internal set; } = literal;".
        /// </summary>
        internal static Dictionary<string, string> CompiledValues()
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var file in new[] { "Palette.cs", "SharedTokens.cs", "Tokens.cs" })
            {
                var classes = new List<(string Name, int Depth)>();
                int depth = 0;
                string? pending = null;
                foreach (var raw in Source(Path.Combine("Theming", file)).Split('\n'))
                {
                    string line = raw.Trim();
                    if (line.StartsWith("//", StringComparison.Ordinal)) continue;
                    int at = line.IndexOf(" class ", StringComparison.Ordinal);
                    if (at >= 0)
                    {
                        string rest = line[(at + 7)..];
                        int end = 0;
                        while (end < rest.Length && (char.IsLetterOrDigit(rest[end]) || rest[end] == '_')) end++;
                        pending = rest[..end];
                    }
                    foreach (char c in line)
                    {
                        if (c == '{')
                        {
                            depth++;
                            if (pending != null) { classes.Add((pending, depth)); pending = null; }
                        }
                        else if (c == '}')
                        {
                            if (classes.Count > 0 && classes[^1].Depth == depth) classes.RemoveAt(classes.Count - 1);
                            depth--;
                        }
                    }
                    const string marker = " { get; internal set; } = ";
                    int property = line.IndexOf(marker, StringComparison.Ordinal);
                    if (!line.StartsWith("public static ", StringComparison.Ordinal) || property < 0 || classes.Count == 0) continue;
                    string name = line[..property].Split(' ')[^1];
                    string literal = line[(property + marker.Length)..].TrimEnd(';');
                    values[string.Join(".", classes.Select(c => c.Name)) + "." + name] = literal;
                }
            }
            return values;
        }

        /// <summary>A compiled literal as theme.json writes it: Rgb(0x0A0A0A) as "#0A0A0A", Argb(0x26FFFFFF) as "#26FFFFFF", a number as itself.</summary>
        private static LayoutValue AsThemeValue(string literal)
        {
            foreach (var call in new[] { "Rgb(0x", "Argb(0x" })
                if (literal.StartsWith(call, StringComparison.Ordinal) && literal.EndsWith(')'))
                    return LayoutValue.Of("#" + literal[call.Length..^1].ToUpperInvariant());
            Assert.True(double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out double number), $"\"{literal}\" isn't a literal a theme can write.");
            return LayoutValue.Of(number);
        }

        /// <summary>The tokens Scarlett Default leaves out: the accent family and the highlight are the player's, and the ring's radius follows radiusMedium and ringGap.</summary>
        private static readonly string[] LeftToThePlayerOrDerived = { "accent", "accentMuted", "accentDim", "focusRing", "focusRingRadius" };

        private static LoadedTheme Load(string id)
        {
            var folder = id == LayoutCatalogTests.ListFixtureId ? LayoutCatalogTests.ListFixtureFolder() : Path.Combine(Path.GetDirectoryName(LayoutCatalogTests.DefaultPackageFolder())!, id);
            IPackageFiles? Find(string package) => package switch
            {
                ThemeLoader.DefaultId => new FolderPackageFiles(LayoutCatalogTests.DefaultPackageFolder()),
                _ => package == id ? new FolderPackageFiles(folder) : null,
            };
            var loaded = ThemeLoader.LoadAndValidate(Find(id)!, Find);
            Assert.Empty(loaded.Problems.Select(p => p.ToString()));
            return loaded.Theme!;
        }

        [Fact]
        public void TheAppKeepsEveryTokenOfTheCatalogAndNoOther()
        {
            var table = TokenTable();
            Assert.Equal(LayoutCatalog.Tokens.Keys.OrderBy(k => k, StringComparer.Ordinal), table.Keys.OrderBy(k => k, StringComparer.Ordinal));
            // Every property it names is one the Theming code can set (a computed one, such as a scaled duration, isn't).
            var compiled = CompiledValues();
            foreach (var (name, property) in table)
                Assert.True(compiled.ContainsKey(property) || property == "Shape.FocusRingRadius", $"{name}: {property} isn't a settable property with a value of its own.");
        }

        [Fact]
        public void ScarlettDefaultsThemeJsonHoldsTheCompiledValues()
        {
            var theme = Load(ThemeLoader.DefaultId);
            var table = TokenTable();
            var compiled = CompiledValues();
            var set = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (section, tokens) in theme.Tokens)
                foreach (var (name, value) in tokens)
                {
                    Assert.True(set.Add(name), $"{name} is set twice.");
                    Assert.Equal(LayoutCatalog.TokenSections[section], LayoutCatalog.Tokens[name]);
                    var expected = AsThemeValue(compiled[table[name]]);
                    Assert.True(expected.SameScalar(value), $"{name} is {value.Describe()} in theme.json but {expected.Describe()} in {table[name]}.");
                }
            // Every token but the ones left to the player or derived from others, so the package is the whole reference.
            Assert.Equal(LayoutCatalog.Tokens.Keys.Except(LeftToThePlayerOrDerived).OrderBy(k => k, StringComparer.Ordinal), set.OrderBy(k => k, StringComparer.Ordinal));
            // Read into values, they are all applied at start (none live), and they are the store's values unchanged.
            var values = TokenValues.From(theme.Tokens);
            Assert.Equal(set.Count, values.AppliedAtStart().Count);
            Assert.Equal(0xFF0A0A0Au, values.Color("background"));
            Assert.Equal(0x26FFFFFFu, values.Color("focusFill"));
            Assert.Equal(150, values.Numbers["durationFast"]);
        }

        [Fact]
        public void EveryTokenCanBeSetFromAPackageAndReachesTheValueStore()
        {
            string Value(TokenKind kind) => kind == TokenKind.Color ? "\"#123456\"" : "7";
            var sections = LayoutCatalog.TokenSections.Select(section =>
                $"\"{section.Key}\": {{ {string.Join(", ", LayoutCatalog.Tokens.Where(t => t.Value == section.Value).Select(t => $"\"{t.Key}\": {Value(t.Value)}"))} }}");
            var problems = new List<LayoutProblem>();
            var definition = LayoutParser.ParseTheme("theme.json", $"{{ \"apiVersion\": 1, {string.Join(", ", sections)} }}", problems);
            LayoutValidator.ValidateDefinition(definition!, problems);
            Assert.Empty(problems.Select(p => p.ToString()));

            var values = TokenValues.From(definition!.Tokens);
            foreach (var (name, kind) in LayoutCatalog.Tokens)
            {
                if (kind == TokenKind.Color) Assert.Equal(0xFF123456u, values.Color(name));
                else Assert.Equal(7, values.Numbers[name]);
            }
            // The four applied live aren't applied again at start.
            Assert.Equal(LayoutCatalog.Tokens.Count - TokenValues.AppliedLive.Count, values.AppliedAtStart().Count);
        }

        [Fact]
        public void AValueOfTheWrongKindOrAnUnknownNameIsDropped()
        {
            var problems = new List<LayoutProblem>();
            var definition = LayoutParser.ParseTheme("theme.json", """
                {
                  "apiVersion": 1,
                  "colors": { "body": "#FFFFFF", "surface": 12, "nowhere": "#000000", "text": "#FFFFFF" },
                  "type": { "accent": 12, "body": "#FFFFFF", "title": -1 },
                  "durations": { "durationFast": "slow" },
                  "measures": { "homeRow.nothing": 3, "list.rowHeight": 60 }
                }
                """, problems);
            LayoutValidator.ValidateDefinition(definition!, problems);
            var values = TokenValues.From(definition!.Tokens);
            Assert.Equal(new[] { "list.rowHeight", "text" }, values.AppliedAtStart());
            // Each one dropped is an error at its place in theme.json.
            foreach (var path in new[] { "$.colors.body", "$.colors.surface", "$.colors.nowhere", "$.type.accent", "$.type.body", "$.type.title",
                "$.durations.durationFast", "$.measures.homeRow.nothing" })
                Assert.Contains(problems, p => p.IsError && p.Path == path);
        }

        [Fact]
        public void TheDevelopmentThemeSetsVisiblyDifferentValuesOfEachKind()
        {
            var dev = Load("scarlett.dev.list-home");
            var own = dev.Packages[0].Definition.Tokens;
            Assert.Equal(LayoutCatalog.TokenSections.Keys.OrderBy(k => k, StringComparer.Ordinal), own.Keys.OrderBy(k => k, StringComparer.Ordinal));
            var scarlettDefault = TokenValues.From(Load(ThemeLoader.DefaultId).Tokens);
            var values = TokenValues.From(dev.Tokens);
            foreach (var (section, tokens) in own)
                foreach (var name in tokens.Keys)
                {
                    if (TokenValues.IsAppliedLive(name)) continue;
                    bool differs = LayoutCatalog.Tokens[name] == TokenKind.Color
                        ? values.Color(name) != scarlettDefault.Color(name)
                        : values.Numbers[name] != scarlettDefault.Numbers[name];
                    Assert.True(differs, $"The development theme's {section}.{name} is Scarlett Default's.");
                }
            // What it doesn't set is Scarlett Default's.
            Assert.Equal(scarlettDefault.Numbers["durationSlow"], values.Numbers["durationSlow"]);
            Assert.Equal(scarlettDefault.Color("text"), values.Color("text"));
        }
    }
}
