using Scarlett.Layout;
using Scarlett.Plugins;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Xunit;

namespace Scarlett.Tests
{
    public sealed class PluginPackageTests
    {
        internal const string Main = "scarlett.log('hello');";

        internal static string Manifest(string id = "example.session-timer", string version = "1.0.0", string permissions = "[\"quickaccess.tab\"]",
            string network = "[]", string extra = "") =>
            $$"""{ "schemaVersion": 1, "kind": "plugin", "apiVersion": 1, "id": "{{id}}", "name": "Session timer", "version": "{{version}}", "author": "Example", "permissions": {{permissions}}, "network": {{network}}{{extra}} }""";

        internal static TestZip Plugin(string? manifest = null, string main = Main) => new TestZip()
            .Add("manifest.json", manifest ?? Manifest())
            .Add("main.js", main);

        private static List<LayoutProblem> Parse(string json, out PluginManifest? manifest)
        {
            var problems = new List<LayoutProblem>();
            manifest = PluginManifest.Parse(Encoding.UTF8.GetBytes(json), problems);
            return problems;
        }

        private static PluginCheck Check(TestZip zip) => PluginPackage.Check(new MemoryStream(zip.Build()));

        // ── The manifest ─────────────────────────────────────────────────────

        [Fact]
        public void AGoodManifestReads()
        {
            var problems = Parse(Manifest(network: "[\"api.example.com\", \"*.example.org\"]", permissions: "[\"library.read\", \"quickaccess.tab\"]"), out var manifest);
            Assert.Empty(problems);
            Assert.NotNull(manifest);
            Assert.Equal("example.session-timer", manifest!.Id);
            Assert.Equal("main.js", manifest.Main);
            Assert.Equal(new[] { "library.read", "quickaccess.tab" }, manifest.Permissions);
            Assert.Equal(new[] { "api.example.com", "*.example.org" }, manifest.Network);
            Assert.True(manifest.Has(PluginPermissions.LibraryRead));
        }

        [Theory]
        [InlineData("Example.Timer")]
        [InlineData("timer")]
        [InlineData("scarlett.timer")]
        [InlineData("example..timer")]
        [InlineData("con.timer")]
        public void ABadIdIsRefused(string id)
        {
            var problems = Parse(Manifest(id: id), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.id");
        }

        [Fact]
        public void AThemeManifestIsntAPlugin()
        {
            var problems = Parse(Manifest().Replace("\"plugin\"", "\"theme\""), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(problems, p => p.Path == "$.kind");
        }

        [Fact]
        public void ANewerApiOrALaterPermissionNeedsANewerScarlett()
        {
            var newer = Parse(Manifest().Replace("\"apiVersion\": 1", "\"apiVersion\": 2"), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(newer, p => p.NeedsNewerScarlett && p.Path == "$.apiVersion");

            var later = Parse(Manifest(permissions: "[\"hook.power\"]"), out manifest);
            Assert.Null(manifest);
            Assert.Contains(later, p => p.NeedsNewerScarlett && p.Path == "$.permissions[0]");
        }

        [Fact]
        public void AnUnknownOrRepeatedPermissionIsAnError()
        {
            var problems = Parse(Manifest(permissions: "[\"files.write\", \"quickaccess.tab\", \"quickaccess.tab\"]"), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(problems, p => p.Path == "$.permissions[0]" && !p.NeedsNewerScarlett && p.Message.Contains("no permission"));
            Assert.Contains(problems, p => p.Path == "$.permissions[2]" && p.Message.Contains("twice"));
        }

        [Fact]
        public void AnUnknownFieldIsOnlyAWarning()
        {
            var problems = Parse(Manifest(extra: ", \"homepage\": \"https://example.com\""), out var manifest);
            Assert.NotNull(manifest);
            Assert.Contains(problems, p => !p.IsError && p.Path == "$.homepage");
        }

        [Theory]
        [InlineData("https://api.example.com")]
        [InlineData("api.example.com/path")]
        [InlineData("api.example.com:8443")]
        [InlineData("localhost")]
        [InlineData("printer.local")]
        [InlineData("192.168.1.1")]
        [InlineData("API.example.com")]
        [InlineData("api.*.example.com")]
        [InlineData("-bad.example.com")]
        public void ASiteThatIsntAPlainNameIsRefused(string site)
        {
            var problems = Parse(Manifest(network: $"[\"{site}\"]"), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(problems, p => p.IsError && p.Path == "$.network[0]");
        }

        [Fact]
        public void AManifestListsAtMostSixteenSites()
        {
            var sites = string.Join(", ", Enumerable.Range(0, PluginDomains.MaxDomains + 1).Select(i => $"\"s{i}.example.com\""));
            var problems = Parse(Manifest(network: $"[{sites}]"), out var manifest);
            Assert.Null(manifest);
            Assert.Contains(problems, p => p.Path == "$.network");
        }

        // ── The sites a fetch may reach ──────────────────────────────────────

        [Theory]
        [InlineData("https://api.example.com/v1/items?x=1", true)]
        [InlineData("https://API.Example.com/", true)]
        [InlineData("https://cdn.example.org/a.json", true)]
        [InlineData("https://deep.cdn.example.org/a.json", true)]
        [InlineData("https://example.org/a.json", false)]
        [InlineData("http://api.example.com/", false)]
        [InlineData("https://api.example.com:8443/", false)]
        [InlineData("https://user:secret@api.example.com/", false)]
        [InlineData("https://api.example.com.evil.net/", false)]
        [InlineData("https://evilapi.example.com/", false)]
        [InlineData("https://93.184.216.34/", false)]
        [InlineData("https://[::1]/", false)]
        [InlineData("file:///C:/Windows/win.ini", false)]
        [InlineData("not a url", false)]
        public void AFetchReachesOnlyListedSitesOverHttps(string url, bool allowed)
        {
            var domains = new[] { "api.example.com", "*.example.org" };
            Assert.Equal(allowed, PluginDomains.Refusal(domains, url) == null);
        }

        // ── The package ──────────────────────────────────────────────────────

        [Fact]
        public void AGoodPackagePassesWithAHash()
        {
            var check = Check(Plugin());
            Assert.False(check.HasErrors, string.Join("\n", check.Problems));
            Assert.Equal("example.session-timer", check.Manifest!.Id);
            Assert.True(Extensions.PackageFolders.IsHash(check.Hash));
            Assert.NotNull(check.Files);
        }

        [Fact]
        public void TheHashIsOverTheFilesNotTheZip()
        {
            var deflated = Check(Plugin());
            var stored = new TestZip();
            foreach (var entry in Plugin().Entries) stored.Add(new TestZip.Entry { Name = entry.Name, Data = entry.Data, Deflate = false });
            var again = Check(stored);
            Assert.Equal(deflated.Hash, again.Hash);
            Assert.NotEqual(deflated.Files!.Hash, again.Files!.Hash);

            var changed = Check(Plugin(main: Main + " "));
            Assert.NotEqual(deflated.Hash, changed.Hash);
        }

        [Fact]
        public void AMissingOrBrokenScriptIsAnError()
        {
            var missing = Check(new TestZip().Add("manifest.json", Manifest()));
            Assert.True(missing.HasErrors);
            Assert.Contains(missing.Problems, p => p.Path == "$.main");

            var broken = Check(Plugin(main: "scarlett.log('unclosed);"));
            Assert.True(broken.HasErrors);
            Assert.Contains(broken.Problems, p => p.File == "main.js" && p.Message.Contains("JavaScript"));

            var notUtf8 = Check(new TestZip().Add("manifest.json", Manifest()).Add("main.js", new byte[] { 0x61, 0xFF, 0x62 }));
            Assert.Contains(notUtf8.Problems, p => p.File == "main.js" && p.Message.Contains("UTF-8"));
        }

        [Fact]
        public void APluginHoldsOnlyItsKindsOfFile()
        {
            var refused = Check(Plugin().Add("helper.dll", new byte[] { 1, 2, 3 }));
            Assert.True(refused.HasErrors);
            Assert.Contains("plugin can't hold this kind of file", Assert.Single(refused.Problems).Message);

            var extraScript = Check(Plugin().Add("lib/util.js", "export const x = 1;"));
            Assert.False(extraScript.HasErrors);
            Assert.Contains(extraScript.Problems, p => !p.IsError && p.File == "lib/util.js");
        }

        [Fact]
        public void TheIconMustBeInThePackage()
        {
            var check = Check(Plugin(Manifest(extra: ", \"icon\": \"icon.png\"")));
            Assert.Contains(check.Problems, p => p.IsError && p.Path == "$.icon");
        }

        [Fact]
        public void ThemeArchivesStillReadWithTheirOwnWords()
        {
            var problem = PackageArchive.Open(new byte[] { 1, 2, 3 }).Problem!;
            Assert.Equal("The theme file isn't a ZIP archive, or it is damaged.", problem.Message);
            Assert.Equal(".scarlett-theme", problem.File);

            var plugin = PackageArchive.Open(new byte[] { 1, 2, 3 }, PluginPackage.Rules).Problem!;
            Assert.Equal("The plugin file isn't a ZIP archive, or it is damaged.", plugin.Message);
            Assert.Equal(".scarlett-plugin", plugin.File);
        }
    }
}
