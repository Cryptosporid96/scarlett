using Scarlett.Services;
using Scarlett.Services.Library;
using System;
using System.Net.Http;

namespace Scarlett.Surfaces
{
    /// <summary>What an Xbox sign-in that ended without signing in says, in Settings and in setup: why, then Microsoft's own words.</summary>
    internal static class XboxSignInText
    {
        public static string For(Exception ex)
        {
            if (ex is not XboxSignInException sign)
                // Not an answer we know how to read (a refusal of another shape, or no connection at all).
                return ex is HttpRequestException { StatusCode: not null } ? WithSaid(L10n.Get("MicrosoftRefusedXboxSignIn"), ex.Message)
                    : L10n.Get("CouldnReachMicrosoftSignCheckConnection");
            string why = L10n.Get(sign.Problem switch
            {
                XboxSignInProblem.Unreachable => "CouldnReachMicrosoftSignCheckConnection",
                XboxSignInProblem.Expired => "XboxSignInCodeRanOut",
                XboxSignInProblem.Declined => "XboxSignInDeclined",
                XboxSignInProblem.NoXboxProfile => "XboxSignInNoProfile",
                XboxSignInProblem.XboxTerms => "XboxSignInTerms",
                XboxSignInProblem.Region => "XboxSignInRegion",
                XboxSignInProblem.FamilyNeeded => "XboxSignInFamily",
                _ => "MicrosoftRefusedXboxSignIn",
            });
            return WithSaid(why, sign.Said);
        }

        private static string WithSaid(string why, string? said) =>
            string.IsNullOrWhiteSpace(said) ? why : why + "\n" + L10n.Format("MicrosoftSaid0", said);
    }
}
