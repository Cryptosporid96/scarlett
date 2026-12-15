using Scarlett.Services.Library;
using Xunit;

namespace Scarlett.Tests
{
    /// <summary>Microsoft's and Xbox Live's answers during the Xbox sign-in, read into what the page says.</summary>
    public class XboxSignInAnswersTests
    {
        // The problem as its name: the enum is internal and xUnit theories are public.
        [Theory]
        [InlineData(2148916233L, "NoXboxProfile")]
        [InlineData(2148916234L, "XboxTerms")]
        [InlineData(2148916235L, "Region")]
        [InlineData(2148916238L, "FamilyNeeded")]
        [InlineData(2148916229L, "FamilyNeeded")]
        [InlineData(2148916227L, "Refused")]
        public void Xsts_refusals_name_the_reason(long xerr, string expected)
        {
            string body = $$"""{"Identity":"0","XErr":{{xerr}},"Message":"","Redirect":"https://start.ui.xboxlive.com/CreateAccount"}""";
            Assert.Equal(xerr, XboxSignInAnswers.XErr(body));
            Assert.Equal(expected, XboxSignInAnswers.XErrProblem(XboxSignInAnswers.XErr(body), 401).ToString());
        }

        [Fact]
        public void An_xerr_as_text_is_read_too() =>
            Assert.Equal(2148916233L, XboxSignInAnswers.XErr("""{"XErr":"2148916233"}"""));

        [Theory]
        [InlineData("", 401, "Refused")]
        [InlineData("<html>busy</html>", 503, "Unreachable")]
        public void Without_an_xerr_the_status_decides(string body, int status, string expected) =>
            Assert.Equal(expected, XboxSignInAnswers.XErrProblem(XboxSignInAnswers.XErr(body), status).ToString());

        [Fact]
        public void Token_errors_keep_the_first_line_of_their_description()
        {
            const string body = """{"error":"invalid_grant","error_description":"AADSTS70000: The provided value for the input parameter 'device_code' is not valid.\r\nTrace ID: 1\r\nCorrelation ID: 2","error_codes":[70000]}""";
            Assert.Equal("invalid_grant (AADSTS70000: The provided value for the input parameter 'device_code' is not valid.)", XboxSignInAnswers.OAuthError(body));
        }

        [Theory]
        [InlineData("""{"error":"authorization_declined"}""", "authorization_declined")]
        [InlineData("""{"Identity":"0"}""", null)]
        [InlineData("not json", null)]
        [InlineData("", null)]
        public void Token_errors_without_a_description(string body, string? expected) =>
            Assert.Equal(expected, XboxSignInAnswers.OAuthError(body));

        [Fact]
        public void Logged_answers_are_one_short_line()
        {
            string trimmed = XboxSignInAnswers.Trim("a\r\nb" + new string('x', 400));
            Assert.StartsWith("a b", trimmed);
            Assert.Equal(300, trimmed.Length);
            Assert.Equal("(empty)", XboxSignInAnswers.Trim("  "));
        }
    }
}
