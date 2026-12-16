using Scarlett.Services;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Xunit;
using State = Scarlett.Services.UpdateCheck.State;

namespace Scarlett.Tests
{
    public class UpdateChannelTests
    {
        private const string Digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

        private static string Release(string tag, bool prerelease = false, bool draft = false, bool installer = true)
        {
            string version = tag.TrimStart('v');
            string assets = installer
                ? $$"""[{ "name": "ScarlettSetup-{{version}}-x64.exe", "state": "uploaded", "digest": "{{Digest}}", "size": 1000 }]"""
                : "[]";
            return $$"""{ "tag_name": "{{tag}}", "prerelease": {{(prerelease ? "true" : "false")}}, "draft": {{(draft ? "true" : "false")}}, "assets": {{assets}} }""";
        }

        private static (State State, UpdateCheck.Release? Release) Check(string json, string installed, bool allowCurrent = false)
        {
            using var doc = JsonDocument.Parse(json);
            return UpdateCheck.ReadAnswer(doc.RootElement, Version.Parse(installed), Architecture.X64, allowCurrent);
        }

        private static string List(params string[] releases) => "[" + string.Join(",", releases) + "]";

        [Fact]
        public void StableAsksForTheLatestFullReleaseAndExperimentalForTheList()
        {
            Assert.EndsWith("/releases/latest", UpdateCheck.ReleasesUrl(UpdateChannel.Stable));
            Assert.Contains("/releases?", UpdateCheck.ReleasesUrl(UpdateChannel.Experimental));
        }

        [Fact]
        public void StableOffersANewerRelease()
        {
            var (state, release) = Check(Release("v0.2.9"), "0.2.8.0");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 9), release!.Version);
            Assert.EndsWith("/v0.2.9/ScarlettSetup-0.2.9-x64.exe", release.InstallerUrl.AbsoluteUri);
        }

        [Fact]
        public void ExperimentalPicksTheHighestVersionPreReleaseOrNot()
        {
            var list = List(Release("v0.2.8"), Release("v0.2.8.2", prerelease: true), Release("v0.2.8.1", prerelease: true), Release("v0.2.7"));
            var (state, release) = Check(list, "0.2.8.0");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 8, 2), release!.Version);
            Assert.EndsWith("/v0.2.8.2/ScarlettSetup-0.2.8.2-x64.exe", release.InstallerUrl.AbsoluteUri);
        }

        [Fact]
        public void ExperimentalAlsoOffersANewerStable()
        {
            // GitHub lists by date: the stable 0.2.9 is above every 0.2.8.N build.
            var list = List(Release("v0.2.8.3", prerelease: true), Release("v0.2.9"), Release("v0.2.8.2", prerelease: true));
            var (state, release) = Check(list, "0.2.8.3");
            Assert.Equal(State.Available, state);
            Assert.Equal(new Version(0, 2, 9), release!.Version);
        }

        [Fact]
        public void ExperimentalNeverOffersADraft()
        {
            var list = List(Release("v0.2.8.4", prerelease: true, draft: true), Release("v0.2.8.3", prerelease: true));
            var (_, release) = Check(list, "0.2.8.0");
            Assert.Equal(new Version(0, 2, 8, 3), release!.Version);
        }

        [Fact]
        public void BackOnStableAnExperimentalBuildIsKeptUntilAHigherStable()
        {
            // Windows can't install an older version: 0.2.8 is below 0.2.8.3.
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8.3").State);
            Assert.Equal(State.Available, Check(Release("v0.2.9"), "0.2.8.3").State);
        }

        [Fact]
        public void TheSameVersionIsUpToDateWithThreeOrFourParts()
        {
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8.0").State);
            Assert.Equal(State.UpToDate, Check(Release("v0.2.8"), "0.2.8").State);
            Assert.Equal(State.UpToDate, Check(List(Release("v0.2.8.1", prerelease: true)), "0.2.8.1").State);
            // Repair takes the installed version's own installer.
            Assert.Equal(State.Available, Check(Release("v0.2.8.1", prerelease: true), "0.2.8.1", allowCurrent: true).State);
        }

        [Theory]
        [InlineData("0.2.8", "0.2.8.1", true)]
        [InlineData("0.2.8.1", "0.2.8.2", true)]
        [InlineData("0.2.8.9", "0.2.9", true)]
        [InlineData("0.2.8.10", "0.2.8.9", false)]
        [InlineData("0.2.9", "0.2.8.99", false)]
        public void ComparesStableAndExperimentalVersions(string lower, string higher, bool ordered)
        {
            Assert.Equal(ordered, UpdateCheck.Comparable(Version.Parse(lower)) < UpdateCheck.Comparable(Version.Parse(higher)));
        }

        [Theory]
        [InlineData("v0.2.8", "0.2.8")]
        [InlineData("v0.2.8.1", "0.2.8.1")]
        [InlineData("v1.0.0", "1.0.0")]
        public void ReadsStableAndExperimentalTags(string tag, string version)
        {
            Assert.Equal(Version.Parse(version), UpdateCheck.TagVersion(tag));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("0.2.8")]
        [InlineData("v0.2")]
        [InlineData("v0.2.8.0")] // a stable release is tagged with three parts
        [InlineData("v0.2.08")]
        [InlineData("v0.2.8-beta")]
        [InlineData("v0.2.8.1.2")]
        public void RefusesOtherTags(string? tag)
        {
            Assert.Null(UpdateCheck.TagVersion(tag));
        }

        [Fact]
        public void AListWithNothingUsableFails()
        {
            Assert.Equal(State.Failed, Check("[]", "0.2.8.0").State);
            Assert.Equal(State.Failed, Check(List(Release("nightly", prerelease: true)), "0.2.8.0").State);
        }

        [Fact]
        public void APreReleaseWithoutItsInstallerSaysSo()
        {
            Assert.Equal(State.MissingInstaller, Check(List(Release("v0.2.8.1", prerelease: true, installer: false)), "0.2.8.0").State);
        }

        [Fact]
        public void NamesTheNewestTagInTheLog()
        {
            using var doc = JsonDocument.Parse(List(Release("v0.2.8"), Release("v0.2.8.2", prerelease: true), Release("v0.2.9.0")));
            Assert.Equal("v0.2.8.2", UpdateCheck.NewestTag(doc.RootElement));
        }
    }
}
