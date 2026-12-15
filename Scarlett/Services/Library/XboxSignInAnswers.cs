using System;
using System.Text.Json;

namespace Scarlett.Services.Library
{
    /// <summary>Why an Xbox sign-in ended without signing in, for the page to say.</summary>
    internal enum XboxSignInProblem { Unreachable, Expired, Declined, NoXboxProfile, XboxTerms, Region, FamilyNeeded, Refused }

    /// <summary>An Xbox sign-in that ended without signing in. <see cref="Said"/> has Microsoft's or Xbox Live's own words.</summary>
    internal sealed class XboxSignInException : Exception
    {
        public XboxSignInProblem Problem { get; }
        /// <summary>What Microsoft or Xbox Live answered (an error name with its AADSTS line, or an XErr number), or null when nothing came back.</summary>
        public string? Said { get; }

        public XboxSignInException(XboxSignInProblem problem, string? said, Exception? inner = null)
            : base(said != null ? $"{problem}: {said}" : problem.ToString(), inner)
        {
            Problem = problem;
            Said = said;
        }
    }

    /// <summary>Reading Microsoft's and Xbox Live's answers during the Xbox sign-in (XboxFriends.cs), apart so it can be tested.</summary>
    internal static class XboxSignInAnswers
    {
        /// <summary>Xbox Live's XErr numbers for an account it won't sign in, as the community libraries list them.</summary>
        internal static XboxSignInProblem XErrProblem(long? xerr, int status) => xerr switch
        {
            2148916233 => XboxSignInProblem.NoXboxProfile,
            2148916234 => XboxSignInProblem.XboxTerms,
            2148916235 => XboxSignInProblem.Region,
            // 2148916229: a child account without a guardian's permission to play online; 2148916236 / 7: proof of age
            // (South Korea) and its play-time limit; 2148916238: under 18 and not in a Microsoft family.
            2148916229 or 2148916236 or 2148916237 or 2148916238 => XboxSignInProblem.FamilyNeeded,
            null when status >= 500 => XboxSignInProblem.Unreachable,
            _ => XboxSignInProblem.Refused,
        };

        /// <summary>The XErr in an Xbox Live refusal ({"Identity":"0","XErr":2148916233,…}), or null.</summary>
        internal static long? XErr(string body)
        {
            using var doc = TryParse(body);
            if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object || !doc.RootElement.TryGetProperty("XErr", out var x)) return null;
            if (x.ValueKind == JsonValueKind.Number && x.TryGetInt64(out long n)) return n;
            return x.ValueKind == JsonValueKind.String && long.TryParse(x.GetString(), out n) ? n : null;
        }

        /// <summary>"invalid_grant (AADSTS70000: The provided value …)": the token endpoint's error, its first line only (the rest is trace ids).</summary>
        internal static string? OAuthError(string body)
        {
            using var doc = TryParse(body);
            if (doc == null || doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("error", out var e) || e.ValueKind != JsonValueKind.String || e.GetString() is not { Length: > 0 } error)
                return null;
            string? first = doc.RootElement.TryGetProperty("error_description", out var d) && d.ValueKind == JsonValueKind.String
                ? d.GetString()?.Split('\r', '\n')[0].Trim() : null;
            return string.IsNullOrEmpty(first) ? error : $"{error} ({first})";
        }

        /// <summary>The answer as JSON, or null when it is empty or isn't JSON (a page from a proxy, a captive portal).</summary>
        internal static JsonDocument? TryParse(string body)
        {
            try { return string.IsNullOrWhiteSpace(body) ? null : JsonDocument.Parse(body); }
            catch (JsonException) { return null; }
        }

        /// <summary>An answer on one line and at most 300 characters, for the debug log. Only refusals are logged: they carry no token.</summary>
        internal static string Trim(string body)
        {
            string flat = body.ReplaceLineEndings(" ").Trim();
            return flat.Length == 0 ? "(empty)" : flat[..Math.Min(flat.Length, 300)];
        }
    }
}
