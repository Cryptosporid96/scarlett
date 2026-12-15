using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Scarlett.Services.Library
{
    /// <summary>
    /// Xbox friends through a Microsoft account sign-in and Xbox Live user tokens, the way community tools do it. Xbox
    /// achievements (XboxAchievements.cs) use the same sign-in. This isn't an Xbox services integration approved by Microsoft (see docs/xbox-account-linking.md), and
    /// Microsoft can stop it working at any time.
    /// </summary>
    internal static class XboxFriends
    {
        /// <summary>
        /// The Application (client) ID of Scarlett's app registration in Microsoft Entra: personal Microsoft
        /// accounts only, with "Allow public client flows" turned on. Client IDs aren't secret.
        /// </summary>
        internal const string ClientId = "3c222714-dac0-4015-a657-7a9a9d90abbb";

        internal sealed record Friend(string Xuid, string Gamertag, string? Picture, bool Online, string? Playing,
            string? LastGame, DateTimeOffset? LastSeen);

        internal sealed record DeviceCode(string UserCode, string VerificationUri, string Code, int Interval, DateTimeOffset Expires);

        private const string RefreshSecret = "xbox-refresh-token";
        /// <summary>The player's Xbox user id, kept so the record of unlocks knows the Xbox account without asking Xbox Live.</summary>
        private const string XuidSecret = "xbox-xuid";
        private const string Scope = "XboxLive.signin offline_access";
        private const string TokenUrl = "https://login.microsoftonline.com/consumers/oauth2/v2.0/token";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static (string Header, DateTimeOffset Expires)? _xsts;

        public static bool Available => ClientId.Length > 0;
        public static bool SignedIn => Available && SecretStore.Get(RefreshSecret) != null;
        public static string? Gamertag { get; private set; }

        /// <summary>The signed-in player's Xbox user id (XUID), or null while signed out or not known yet.</summary>
        public static string? Xuid => SignedIn ? SecretStore.Get(XuidSecret) : null;

        // ── Sign-in: a code to enter at microsoft.com/link, so it works with a controller ──
        // Every step is written to the debug log (never a code or a token), so a report says where a sign-in stopped.

        public static async Task<DeviceCode> StartSignInAsync(CancellationToken ct = default)
        {
            DebugLogger.Log("[Xbox] sign-in: asking Microsoft for a code");
            HttpResponseMessage response;
            try
            {
                response = await Http.PostAsync("https://login.microsoftonline.com/consumers/oauth2/v2.0/devicecode",
                    Form(("client_id", ClientId), ("scope", Scope)), ct);
            }
            catch (Exception ex) when (IsUnreachable(ex, ct))
            {
                DebugLogger.Log($"[Xbox] sign-in: couldn't reach Microsoft for a code: {Describe(ex)}");
                throw new XboxSignInException(XboxSignInProblem.Unreachable, null, ex);
            }
            using (response)
            {
                string body = await response.Content.ReadAsStringAsync(ct);
                string clock = ClockNote(response);
                if (!response.IsSuccessStatusCode || XboxSignInAnswers.TryParse(body) is not { } doc)
                {
                    string said = XboxSignInAnswers.OAuthError(body) ?? $"HTTP {(int)response.StatusCode}";
                    DebugLogger.Log($"[Xbox] sign-in: no code ({(int)response.StatusCode}): {XboxSignInAnswers.Trim(body)}");
                    throw new XboxSignInException((int)response.StatusCode >= 500 ? XboxSignInProblem.Unreachable : XboxSignInProblem.Refused, said);
                }
                using (doc)
                {
                    var r = doc.RootElement;
                    if (Str(r, "user_code") is not string user || Str(r, "verification_uri") is not string uri || Str(r, "device_code") is not string device)
                    {
                        DebugLogger.Log("[Xbox] sign-in: Microsoft's code answer had no code in it");
                        throw new XboxSignInException(XboxSignInProblem.Refused, "no code in the answer");
                    }
                    int interval = r.TryGetProperty("interval", out var i) && i.TryGetInt32(out int n) && n > 0 ? n : 5;
                    int expires = r.TryGetProperty("expires_in", out var e) && e.TryGetInt32(out int s) && s > 0 ? s : 900;
                    DebugLogger.Log($"[Xbox] sign-in: code given for {uri}, checked every {interval} s, good for {expires} s{clock}");
                    return new DeviceCode(user, uri, device, interval, DateTimeOffset.UtcNow.AddSeconds(expires));
                }
            }
        }

        /// <summary>
        /// Waits for the code to be entered and the sign-in approved, then gets the Xbox Live tokens. Returns when signed in;
        /// throws <see cref="XboxSignInException"/> when it ended any other way, and OperationCanceledException only for
        /// <paramref name="ct"/> (the page was left). The sign-in is kept only once Xbox Live has taken it.
        /// </summary>
        public static async Task FinishSignInAsync(DeviceCode code, CancellationToken ct)
        {
            int interval = code.Interval, polls = 0, unreachable = 0;
            var started = DateTimeOffset.UtcNow;
            string? lastAnswer = null;
            while (DateTimeOffset.UtcNow < code.Expires)
            {
                await Task.Delay(TimeSpan.FromSeconds(interval), ct);
                polls++;
                HttpResponseMessage response;
                string body;
                try
                {
                    response = await Http.PostAsync(TokenUrl, Form(
                        ("grant_type", "urn:ietf:params:oauth:grant-type:device_code"), ("client_id", ClientId), ("device_code", code.Code)), ct);
                    body = await response.Content.ReadAsStringAsync(ct);
                }
                catch (Exception ex) when (IsUnreachable(ex, ct))
                {
                    // The code stays good until it expires: a dropped connection or a request that timed out (the
                    // handheld asleep while the phone is used) is tried again, and only a long outage ends the sign-in.
                    unreachable++;
                    DebugLogger.Log($"[Xbox] sign-in: check {polls} didn't reach Microsoft ({unreachable} in a row): {Describe(ex)}");
                    if (unreachable >= 6) throw new XboxSignInException(XboxSignInProblem.Unreachable, null, ex);
                    continue;
                }
                using (response)
                {
                    unreachable = 0;
                    using var doc = XboxSignInAnswers.TryParse(body);
                    if (response.IsSuccessStatusCode && doc != null)
                    {
                        var r = doc.RootElement;
                        DebugLogger.Log($"[Xbox] sign-in: approved after {(int)(DateTimeOffset.UtcNow - started).TotalSeconds} s ({polls} checks); "
                            + $"refresh token {(Str(r, "refresh_token") != null ? "given" : "missing")}, scope \"{Str(r, "scope")}\"");
                        if (Str(r, "access_token") is not string access)
                            throw new XboxSignInException(XboxSignInProblem.Refused, "no access token in the answer");
                        await SignInToXboxLiveAsync(access, Str(r, "refresh_token"), ct);
                        return;
                    }
                    string? error = doc != null ? Str(doc.RootElement, "error") : null;
                    if ((int)response.StatusCode >= 500 || (error == null && doc == null))
                    {
                        // Microsoft's own trouble (or a page from something between): as a dropped connection.
                        unreachable++;
                        DebugLogger.Log($"[Xbox] sign-in: check {polls} got {(int)response.StatusCode} without an answer ({unreachable} in a row): {XboxSignInAnswers.Trim(body)}");
                        if (unreachable >= 6) throw new XboxSignInException(XboxSignInProblem.Unreachable, $"HTTP {(int)response.StatusCode}");
                        continue;
                    }
                    switch (error)
                    {
                        case "authorization_pending":
                            // Logged at the first check, then about once a minute, so the last lines show it still waiting.
                            if (lastAnswer != error || polls % Math.Max(1, 60 / interval) == 0)
                                DebugLogger.Log($"[Xbox] sign-in: waiting for approval ({polls} checks, {(int)(DateTimeOffset.UtcNow - started).TotalSeconds} s)");
                            lastAnswer = error;
                            continue;
                        case "slow_down":
                            interval += 5;
                            DebugLogger.Log($"[Xbox] sign-in: Microsoft asked to check less often; every {interval} s now");
                            lastAnswer = error;
                            continue;
                    }
                    string said = XboxSignInAnswers.OAuthError(body) ?? $"HTTP {(int)response.StatusCode}";
                    DebugLogger.Log($"[Xbox] sign-in: ended by Microsoft at check {polls} ({(int)response.StatusCode}): {XboxSignInAnswers.Trim(body)}");
                    throw new XboxSignInException(error switch
                    {
                        "authorization_declined" => XboxSignInProblem.Declined,
                        "expired_token" => XboxSignInProblem.Expired,
                        _ => XboxSignInProblem.Refused,
                    }, said);
                }
            }
            DebugLogger.Log($"[Xbox] sign-in: the code expired unused after {polls} checks (last answer: {lastAnswer ?? "none"})");
            throw new XboxSignInException(XboxSignInProblem.Expired, lastAnswer);
        }

        /// <summary>The Microsoft account token taken to Xbox Live; the sign-in is kept only when Xbox Live gives its tokens.</summary>
        private static async Task SignInToXboxLiveAsync(string accessToken, string? refreshToken, CancellationToken ct)
        {
            if (refreshToken == null) throw new XboxSignInException(XboxSignInProblem.Refused, "no refresh token (offline_access) in the answer");
            SecretStore.Set(XuidSecret, null);
            _xsts = null;
            Gamertag = null;
            try { await XstsAsync(accessToken); }
            catch (XboxSignInException) { throw; }
            catch (Exception ex) when (IsUnreachable(ex, ct))
            {
                DebugLogger.Log($"[Xbox] sign-in: couldn't reach Xbox Live: {Describe(ex)}");
                throw new XboxSignInException(XboxSignInProblem.Unreachable, null, ex);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                DebugLogger.Log($"[Xbox] sign-in: Xbox Live's answer couldn't be read: {Describe(ex)}");
                throw new XboxSignInException(XboxSignInProblem.Refused, ex.Message, ex);
            }
            SecretStore.Set(RefreshSecret, refreshToken);
            DebugLogger.Log($"[Xbox] sign-in: done; gamertag {(Gamertag != null ? "known" : "not given")}, Xbox user id {(SecretStore.Get(XuidSecret) != null ? "known" : "not known yet")}");
        }

        public static void SignOut()
        {
            SecretStore.Set(RefreshSecret, null);
            SecretStore.Set(XuidSecret, null);
            _xsts = null;
            Gamertag = null;
        }

        // ── Friends ──

        /// <summary>Null when not signed in or Xbox Live refused.</summary>
        public static async Task<IReadOnlyList<Friend>?> FriendsAsync()
        {
            if (!SignedIn || await AuthorizationAsync() is not string auth) return null;
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://peoplehub.xboxlive.com/users/me/people/social/decoration/detail,preferredcolor,presencedetail");
            request.Headers.TryAddWithoutValidation("Authorization", auth);
            request.Headers.Add("x-xbl-contract-version", "5");
            request.Headers.Add("Accept-Language", "en-US");
            using var response = await Http.SendAsync(request);
            if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized) { _xsts = null; return null; }
            using var doc = await ReadAsync(response);
            var friends = new List<Friend>();
            foreach (var p in doc.RootElement.GetProperty("people").EnumerateArray())
            {
                if (p.TryGetProperty("isFollowedByCaller", out var followed) && followed.ValueKind == JsonValueKind.False) continue;
                string xuid = Str(p, "xuid") ?? "";
                string name = Str(p, "modernGamertag") ?? Str(p, "gamertag") ?? Str(p, "displayName") ?? "Xbox player";
                bool online = Str(p, "presenceState") == "Online";
                string? playing = null, lastGame = null;
                DateTimeOffset? lastSeen = null;
                if (p.TryGetProperty("presenceDetails", out var details) && details.ValueKind == JsonValueKind.Array)
                    foreach (var d in details.EnumerateArray())
                    {
                        string? title = Str(d, "TitleName");
                        if (title == null || IsShell(title)) continue;
                        if (online && d.TryGetProperty("IsGame", out var game) && game.ValueKind == JsonValueKind.True
                            && Str(d, "State") == "Active") playing ??= title;
                        lastGame ??= title;
                    }
                // "Last seen 3h ago: Forza Horizon 6" when they're offline.
                if (Str(p, "presenceText") is string text2 && text2.StartsWith("Last seen", StringComparison.OrdinalIgnoreCase))
                {
                    int colon = text2.IndexOf(':');
                    if (colon > 0 && text2[(colon + 1)..].Trim() is { Length: > 0 } t && !IsShell(t)) lastGame ??= t;
                    lastSeen = ParseAgo(colon > 0 ? text2[..colon] : text2);
                }
                if (p.TryGetProperty("lastSeenDateTimeUtc", out var ls) && ls.ValueKind == JsonValueKind.String
                    && DateTimeOffset.TryParse(ls.GetString(), out var seen)) lastSeen = seen;
                friends.Add(new Friend(xuid, name, Str(p, "displayPicRaw"), online, playing, lastGame ?? playing, lastSeen));
            }
            return friends;
        }

        /// <summary>The dashboard and Xbox app, not games.</summary>
        private static bool IsShell(string title) =>
            title is "Home" or "Online" or "Away" or "Xbox App" or "Xbox" or "Xbox 360 Dashboard" || title.StartsWith("Last seen", StringComparison.OrdinalIgnoreCase);

        private static DateTimeOffset? ParseAgo(string text)
        {
            // "Last seen 5m ago", "Last seen 3h ago", "Last seen 2d ago"
            var m = System.Text.RegularExpressions.Regex.Match(text, @"(\d+)\s*([mhd])");
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[1].Value);
            return DateTimeOffset.UtcNow - (m.Groups[2].Value switch { "m" => TimeSpan.FromMinutes(n), "h" => TimeSpan.FromHours(n), _ => TimeSpan.FromDays(n) });
        }

        // ── Tokens: Microsoft account → Xbox Live user token → XSTS token for xboxlive.com ──

        /// <summary>The "XBL3.0 x=…" Authorization header for Xbox Live, renewed when needed. Null when signed out or refused.</summary>
        internal static async Task<string?> AuthorizationAsync()
        {
            await Gate.WaitAsync();
            try
            {
                if (_xsts is { } cached && cached.Expires > DateTimeOffset.UtcNow.AddMinutes(5)) return cached.Header;
                if (SecretStore.Get(RefreshSecret) is not string refresh) return null;
                using var response = await Http.PostAsync(TokenUrl, Form(
                    ("grant_type", "refresh_token"), ("client_id", ClientId), ("refresh_token", refresh), ("scope", Scope)));
                if (!response.IsSuccessStatusCode)
                {
                    DebugLogger.Log($"[Xbox] token refresh refused ({(int)response.StatusCode}: {XboxSignInAnswers.OAuthError(await response.Content.ReadAsStringAsync()) ?? "no reason given"}); sign in again");
                    if (response.StatusCode == System.Net.HttpStatusCode.BadRequest) SignOut();
                    return null;
                }
                using var doc = await ReadAsync(response);
                if (doc.RootElement.TryGetProperty("refresh_token", out var next)) SecretStore.Set(RefreshSecret, next.GetString());
                return await XstsAsync(doc.RootElement.GetProperty("access_token").GetString()!);
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] authorization failed: {ex.GetType().Name} {ex.Message}");
                return null;
            }
            finally { Gate.Release(); }
        }

        /// <summary>
        /// The Microsoft account token → an Xbox Live user token → an XSTS token. Throws <see cref="XboxSignInException"/> when
        /// Xbox Live refuses the account (no Xbox profile, a child account, a country Xbox Live doesn't serve).
        /// </summary>
        private static async Task<string> XstsAsync(string accessToken)
        {
            string userToken;
            using (var user = await PostXboxAsync("Xbox Live user token", "https://user.auth.xboxlive.com/user/authenticate",
                $$$"""{"RelyingParty":"http://auth.xboxlive.com","TokenType":"JWT","Properties":{"AuthMethod":"RPS","SiteName":"user.auth.xboxlive.com","RpsTicket":"d={{{accessToken}}}"}}"""))
                userToken = Str(user.RootElement, "Token") ?? throw new XboxSignInException(XboxSignInProblem.Refused, "no Xbox Live user token in the answer");
            using var xsts = await PostXboxAsync("XSTS token", "https://xsts.auth.xboxlive.com/xsts/authorize",
                $$$"""{"RelyingParty":"http://xboxlive.com","TokenType":"JWT","Properties":{"SandboxId":"RETAIL","UserTokens":["{{{userToken}}}"]}}""");
            var r = xsts.RootElement;
            var claims = r.GetProperty("DisplayClaims").GetProperty("xui")[0];
            string header = $"XBL3.0 x={claims.GetProperty("uhs").GetString()};{r.GetProperty("Token").GetString()}";
            if (claims.TryGetProperty("gtg", out var gtg)) Gamertag = gtg.GetString();
            _xsts = (header, DateTimeOffset.TryParse(r.GetProperty("NotAfter").GetString(), out var until) ? until : DateTimeOffset.UtcNow.AddHours(4));
            if (Str(claims, "xid") is string xid) KeepXuid(xid);
            else if (SecretStore.Get(XuidSecret) == null) await ProfileXuidAsync(header);
            return header;
        }

        /// <summary>A token Xbox Live refused: renew it on the next call.</summary>
        internal static void ForgetToken() => _xsts = null;

        private static void KeepXuid(string xuid)
        {
            if (SecretStore.Get(XuidSecret) != xuid) SecretStore.Set(XuidSecret, xuid);
        }

        /// <summary>
        /// The XUID from the player's own profile, for when the token's claims don't carry it. A failure only means
        /// achievements wait for the next renewal; the sign-in itself still counts.
        /// </summary>
        private static async Task ProfileXuidAsync(string auth)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, "https://profile.xboxlive.com/users/me/profile/settings?settings=Gamertag");
                request.Headers.TryAddWithoutValidation("Authorization", auth);
                request.Headers.Add("x-xbl-contract-version", "2");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await Http.SendAsync(request);
                using var doc = await ReadAsync(response);
                if (doc.RootElement.TryGetProperty("profileUsers", out var users) && users.ValueKind == JsonValueKind.Array && users.GetArrayLength() > 0
                    && Str(users[0], "id") is string id)
                {
                    KeepXuid(id);
                    if (Gamertag == null && users[0].TryGetProperty("settings", out var settings) && settings.ValueKind == JsonValueKind.Array)
                        foreach (var setting in settings.EnumerateArray())
                            if (Str(setting, "id") == "Gamertag" && Str(setting, "value") is string tag) Gamertag = tag;
                }
                else DebugLogger.Log("[Xbox] profile gave no Xbox user id");
            }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] profile read failed: {ex.GetType().Name} {ex.Message}"); }
        }

        /// <summary>A POST to Xbox Live's sign-in; its refusal as a <see cref="XboxSignInException"/> with the XErr Xbox Live gave.</summary>
        private static async Task<JsonDocument> PostXboxAsync(string step, string url, string json)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            request.Headers.Add("x-xbl-contract-version", "1");
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using var response = await Http.SendAsync(request);
            string body = await response.Content.ReadAsStringAsync();
            if (response.IsSuccessStatusCode && XboxSignInAnswers.TryParse(body) is { } doc)
            {
                DebugLogger.Log($"[Xbox] {step}: given");
                return doc;
            }
            long? xerr = XboxSignInAnswers.XErr(body);
            // The refusal's body is Xbox Live's reason (Identity, XErr, Message, Redirect); it carries no token.
            DebugLogger.Log($"[Xbox] {step}: refused ({(int)response.StatusCode}{(xerr != null ? $", XErr {xerr}" : "")}): {XboxSignInAnswers.Trim(body)}");
            throw new XboxSignInException(XboxSignInAnswers.XErrProblem(xerr, (int)response.StatusCode), xerr != null ? $"XErr {xerr}" : $"HTTP {(int)response.StatusCode}");
        }

        /// <summary>Whether this was the network (no answer, or a request that timed out), not the page being left.</summary>
        private static bool IsUnreachable(Exception ex, CancellationToken ct) =>
            ex is HttpRequestException { StatusCode: null } or System.IO.IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested);

        private static string Describe(Exception ex) =>
            ex is OperationCanceledException ? "timed out" : $"{ex.GetType().Name} {ex.InnerException?.Message ?? ex.Message}";

        /// <summary>", clock 125 min ahead of Microsoft's" when the device's clock is far off (it breaks nothing here, but a report should show it).</summary>
        private static string ClockNote(HttpResponseMessage response)
        {
            if (response.Headers.Date is not { } theirs) return "";
            var off = DateTimeOffset.UtcNow - theirs;
            return Math.Abs(off.TotalSeconds) < 60 ? "" : $", clock {Math.Abs(off.TotalMinutes):0} min {(off > TimeSpan.Zero ? "ahead of" : "behind")} Microsoft's";
        }

        private static async Task<JsonDocument> ReadAsync(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException($"{(int)response.StatusCode} from {response.RequestMessage?.RequestUri?.Host}: {body[..Math.Min(body.Length, 200)]}", null, response.StatusCode);
            return JsonDocument.Parse(body);
        }

        private static FormUrlEncodedContent Form(params (string Key, string Value)[] fields) =>
            new(fields.Select(f => new KeyValuePair<string, string>(f.Key, f.Value)));

        private static string? Str(JsonElement e, string name) =>
            e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s ? s : null;
    }
}
