using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Scarlett.Services
{
    /// <summary>
    /// Reading GitHub's releases: which one to offer on each update channel, and its verified installer.
    /// Version scheme: a stable release is tagged vX.Y.Z (package X.Y.Z.0). An experimental build is a GitHub
    /// pre-release tagged vX.Y.Z.N with N from 1 up (package X.Y.Z.N), numbered under the next stable: after 0.2.8 come
    /// 0.2.8.1, 0.2.8.2 …, and 0.2.9 is higher than all of them, so it always updates over them.
    /// </summary>
    public static partial class UpdateCheck
    {
        private const string Repository = "Eltarras/scarlett";

        public enum State { NotChecked, UpToDate, Available, MissingInstaller, Failed }

        /// <summary>A release to install. <see cref="Version"/> is the one in its tag: three parts for a stable release, four for an experimental build.</summary>
        internal sealed record Release(Version Version, Uri InstallerUrl, byte[] Sha256, long Size);

        /// <summary>Where a channel's check asks GitHub: the latest full release on Stable, the list with pre-releases on Experimental.</summary>
        internal static string ReleasesUrl(UpdateChannel channel) => channel == UpdateChannel.Experimental
            ? $"https://api.github.com/repos/{Repository}/releases?per_page=30"
            : $"https://api.github.com/repos/{Repository}/releases/latest";

        /// <summary>A version with all four parts (missing ones as 0), so 0.2.8 and the package's 0.2.8.0 compare equal.</summary>
        internal static Version Comparable(Version version) =>
            new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

        /// <summary>The version a release tag names: vX.Y.Z (stable) or vX.Y.Z.N with N ≥ 1 (an experimental build); null for anything else.</summary>
        internal static Version? TagVersion(string? tag)
        {
            if (tag is null || !tag.StartsWith('v') || !Version.TryParse(tag.AsSpan(1), out var version)
                || version.Build < 0 || version.Revision == 0 || tag != $"v{version}")
                return null;
            return version;
        }

        /// <summary>
        /// The channel's answer: one release object (Stable, /releases/latest) or a list of them (Experimental,
        /// /releases), of which the highest version is taken, pre-release or not. Drafts are never offered.
        /// </summary>
        internal static (State, Release?) ReadAnswer(JsonElement answer, Version installed, Architecture architecture, bool allowCurrent = false)
        {
            if (answer.ValueKind != JsonValueKind.Array) return ReadRelease(answer, installed, architecture, allowCurrent);
            JsonElement? best = null;
            Version? bestVersion = null;
            foreach (var release in answer.EnumerateArray())
            {
                if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                if (!release.TryGetProperty("tag_name", out var tag) || TagVersion(tag.GetString()) is not { } version) continue;
                if (bestVersion is null || Comparable(version) > Comparable(bestVersion)) (best, bestVersion) = (release, version);
            }
            return best is { } newest ? ReadRelease(newest, installed, architecture, allowCurrent) : (State.Failed, null);
        }

        /// <summary>The tag a check names in the log: the release's, or the highest in a list.</summary>
        internal static string? NewestTag(JsonElement answer) => answer.ValueKind == JsonValueKind.Array
            ? answer.EnumerateArray()
                .Where(release => !(release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True))
                .Select(release => release.TryGetProperty("tag_name", out var tag) ? tag.GetString() : null)
                .Where(tag => TagVersion(tag) is not null)
                .OrderByDescending(tag => Comparable(TagVersion(tag)!))
                .FirstOrDefault()
            : answer.TryGetProperty("tag_name", out var single) ? single.GetString() : null;

        internal static (State, Release?) ReadRelease(JsonElement release, Version installed, Architecture architecture, bool allowCurrent = false)
        {
            string? tag = release.GetProperty("tag_name").GetString();
            if (TagVersion(tag) is not { } version) return (State.Failed, null);

            var offered = Comparable(version);
            var current = Comparable(installed);
            if (offered < current || (offered == current && !allowCurrent)) return (State.UpToDate, null);

            string? platform = architecture switch
            {
                Architecture.X64 => "x64",
                Architecture.Arm64 => "arm64",
                _ => null,
            };
            if (platform is null) return (State.MissingInstaller, null);

            string filename = $"ScarlettSetup-{version}-{platform}.exe";
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != filename || asset.GetProperty("state").GetString() != "uploaded")
                    continue;

                if (!asset.TryGetProperty("digest", out var digestValue) || digestValue.GetString() is not { } digest
                    || !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.Length != 71)
                    break;

                if (!digest.Skip(7).All(Uri.IsHexDigit))
                    break;

                long size = asset.GetProperty("size").GetInt64();
                if (size <= 0) break;

                var url = new Uri($"https://github.com/{Repository}/releases/download/{tag}/{filename}");
                return (State.Available, new Release(version, url, Convert.FromHexString(digest.AsSpan(7)), size));
            }

            return (State.MissingInstaller, null);
        }
    }
}
