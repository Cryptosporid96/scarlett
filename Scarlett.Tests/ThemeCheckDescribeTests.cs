using Scarlett.Authoring;
using Scarlett.Extensions;
using Scarlett.Layout;
using Scarlett.Plugins;
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>
    /// theme-check describe: a packed theme's or plugin's facts as one JSON object, whose pass is the import's, whose hash
    /// is the file's, and whose counts and colours are the ones Scarlett gives.
    /// </summary>
    public sealed class ThemeCheckDescribeTests
    {
        private static IPackageFiles? Official(string id) => PackageArchiveTests.Official(id);

        private static string Sha256(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        /// <summary>Writes the bytes to a temporary file with the extension, describes it as the program does, and deletes it.</summary>
        private static (Describe.Description Described, JsonElement Json) DescribeFile(byte[] bytes, string extension)
        {
            string path = Path.Combine(Path.GetTempPath(), "scarlett-describe-" + Guid.NewGuid().ToString("N") + extension);
            try
            {
                File.WriteAllBytes(path, bytes);
                var (described, failure) = Describe.Package(path, Official);
                Assert.Null(failure);
                // The JSON parses, and is one object.
                using var document = JsonDocument.Parse(described!.Json);
                Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
                return (described, document.RootElement.Clone());
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void AGoodThemeIsDescribedWithItsHashCountsAndColours()
        {
            byte[] bytes = PackageArchiveTests.GoodTheme().Build();
            var (described, json) = DescribeFile(bytes, ThemeCheck.Extension);

            Assert.Equal(Describe.Passed, described.ExitCode);
            Assert.Equal("theme", json.GetProperty("kind").GetString());
            Assert.True(json.GetProperty("passes").GetBoolean());
            Assert.False(json.GetProperty("needsNewerScarlett").GetBoolean());
            Assert.Equal(Sha256(bytes), json.GetProperty("sha256").GetString());
            Assert.Equal(bytes.Length, json.GetProperty("size").GetInt64());
            // The hash is the one the store names an installed version by.
            var imported = ThemeImport.Check(bytes, Official);
            Assert.Equal(imported.Files!.Hash, json.GetProperty("sha256").GetString());

            Assert.Equal("example.midnight", json.GetProperty("id").GetString());
            Assert.Equal("Midnight", json.GetProperty("name").GetString());
            Assert.Equal("1.0.0", json.GetProperty("version").GetString());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("author").ValueKind);
            Assert.Equal(1, json.GetProperty("apiVersion").GetInt32());
            // No base in theme.json: the loader builds it on Scarlett Default.
            Assert.Equal(ThemeLoader.DefaultId, json.GetProperty("base").GetString());
            Assert.Equal(new[] { "LICENSE.txt", "manifest.json", "templates/card.json", "theme.json" },
                json.GetProperty("files").EnumerateArray().Select(f => f.GetString()));

            var (screens, templates, values) = ThemePage.Changes(imported.Theme!);
            var changes = json.GetProperty("changes");
            Assert.Equal(screens, changes.GetProperty("screens").GetInt32());
            Assert.Equal(templates, changes.GetProperty("templates").GetInt32());
            Assert.Equal(values, changes.GetProperty("values").GetInt32());
            Assert.Equal((0, 1, 2), (screens, templates, values));

            // Its own accent and text, and its base's background and surface.
            var defaults = ThemeLoader.Load(Official(ThemeLoader.DefaultId)!, Official).Theme!.Tokens["colors"];
            var colors = json.GetProperty("colors");
            Assert.Equal(defaults["background"].Text, colors.GetProperty("background").GetString());
            Assert.Equal(defaults["surface"].Text, colors.GetProperty("surface").GetString());
            Assert.Equal("#E0313B", colors.GetProperty("accent").GetString());
            Assert.Equal("#F4F4F4", colors.GetProperty("text").GetString());
            Assert.Empty(json.GetProperty("problems").EnumerateArray());
        }

        [Fact]
        public void AThemeWithAnErrorDoesntPassAndSaysTheProblem()
        {
            byte[] bytes = PackageArchiveTests.GoodTheme(theme: """{ "apiVersion": 1, "colors": { "text": "dark" } }""").Build();
            var (described, json) = DescribeFile(bytes, ThemeCheck.Extension);

            Assert.Equal(Describe.HasErrors, described.ExitCode);
            Assert.False(json.GetProperty("passes").GetBoolean());
            Assert.Equal("example.midnight", json.GetProperty("id").GetString());
            Assert.Contains(json.GetProperty("problems").EnumerateArray(), p =>
                p.GetProperty("file").GetString() == "theme.json" && p.GetProperty("path").GetString() == "$.colors.text"
                && p.GetProperty("severity").GetString() == "error");
            // The value that can't be used is left out, so the base's text colour is the one the theme ends up with.
            var defaults = ThemeLoader.Load(Official(ThemeLoader.DefaultId)!, Official).Theme!.Tokens["colors"];
            Assert.Equal(defaults["text"].Text, json.GetProperty("colors").GetProperty("text").GetString());
        }

        [Fact]
        public void ARefusedArchiveStillHasItsHashAndSize()
        {
            byte[] bytes = { 1, 2, 3, 4, 5 };
            var (described, json) = DescribeFile(bytes, ThemeCheck.Extension);

            Assert.Equal(Describe.HasErrors, described.ExitCode);
            Assert.False(json.GetProperty("passes").GetBoolean());
            Assert.Equal(Sha256(bytes), json.GetProperty("sha256").GetString());
            Assert.Equal(5, json.GetProperty("size").GetInt64());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("id").ValueKind);
            Assert.Equal(JsonValueKind.Null, json.GetProperty("colors").ValueKind);
            Assert.Empty(json.GetProperty("files").EnumerateArray());
            var problem = Assert.Single(json.GetProperty("problems").EnumerateArray());
            Assert.Equal(PackageArchive.ArchiveLabel, problem.GetProperty("file").GetString());
        }

        [Fact]
        public void APluginIsDescribedWithItsPayloadAndPermissions()
        {
            byte[] bytes = PluginPackageTests.Plugin(PluginPackageTests.Manifest(permissions: "[\"library.read\", \"quickaccess.tab\"]")).Build();
            var (described, json) = DescribeFile(bytes, PluginPackage.Extension);

            var check = PluginPackage.Check(new MemoryStream(bytes));
            Assert.False(check.HasErrors, string.Join("\n", check.Problems.Select(ThemeCheck.Line)));
            Assert.Equal(Describe.Passed, described.ExitCode);
            Assert.Equal("plugin", json.GetProperty("kind").GetString());
            Assert.True(json.GetProperty("passes").GetBoolean());
            Assert.Equal(Sha256(bytes), json.GetProperty("sha256").GetString());
            Assert.Equal(bytes.Length, json.GetProperty("size").GetInt64());
            Assert.Equal(check.Hash, json.GetProperty("payload").GetString());
            Assert.Equal("example.session-timer", json.GetProperty("id").GetString());
            Assert.Equal("Example", json.GetProperty("author").GetString());
            Assert.Equal(1, json.GetProperty("apiVersion").GetInt32());
            Assert.Equal("main.js", json.GetProperty("main").GetString());
            Assert.Equal(new[] { "library.read", "quickaccess.tab" }, json.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()));
            Assert.Empty(json.GetProperty("network").EnumerateArray());
            Assert.Equal(new[] { "main.js", "manifest.json" }, json.GetProperty("files").EnumerateArray().Select(f => f.GetString()));
            // The script uses neither permission, which theme-check warns about as it does for "theme-check plugin".
            Assert.All(json.GetProperty("problems").EnumerateArray(), p => Assert.Equal("warning", p.GetProperty("severity").GetString()));
        }

        [Fact]
        public void APluginWithAnErrorHasNoPayload()
        {
            byte[] bytes = PluginPackageTests.Plugin(main: "scarlett.log(\"unclosed\";").Build();
            var (described, json) = DescribeFile(bytes, PluginPackage.Extension);

            Assert.Equal(Describe.HasErrors, described.ExitCode);
            Assert.False(json.GetProperty("passes").GetBoolean());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("payload").ValueKind);
            Assert.Equal(Sha256(bytes), json.GetProperty("sha256").GetString());
        }

        [Fact]
        public void WhatIsntAPackageIsntDescribed()
        {
            Assert.NotNull(Describe.Package(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ThemeCheck.Extension), Official).Failure);
            string path = Path.Combine(Path.GetTempPath(), "scarlett-describe-" + Guid.NewGuid().ToString("N") + ".zip");
            try
            {
                File.WriteAllBytes(path, PackageArchiveTests.GoodTheme().Build());
                var (described, failure) = Describe.Package(path, Official);
                Assert.Null(described);
                Assert.NotNull(failure);
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
