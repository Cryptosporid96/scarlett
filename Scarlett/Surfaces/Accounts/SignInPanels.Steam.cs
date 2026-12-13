using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    internal sealed partial class SignInPanels
    {
        /// <summary>Linking a Steam account, from Settings: Steam's sign-in page in Scarlett's browser.</summary>
        internal void OpenSteamSignIn()
        {
            if (_settings.Active is not { } settings || ThemePreview.Holds(PreviewGate.SignIn)) return;
            var panel = new PadPanel(PanelSide.Full, "Steam", L10n.Get("LinkSteamAccount"));
            panel.List.Visibility = Visibility.Collapsed;
            panel.Extra = AccountSignIn.SteamBrowser(steamId =>
            {
                if (_settings.Active != settings || settings.ActivePage != panel) return;
                panel.Back?.Invoke();
                if (steamId == null)
                {
                    _host.ShowToast(L10n.Get("SteamAccountWasntLinkedTrySigningInAgain"), NoticeKind.Error);
                    return;
                }

                SettingsStore.Data.LinkedSteamId = steamId;
                SettingsStore.Save();
                settings.Refresh();
                _friendsFeed.RefreshSoon();
                _ = _friendsFeed.RefreshAsync();
                _host.ShowToast(L10n.Get("SteamAccountLinked"));
            });
            _settings.OpenPage(panel, L10n.Get("LinkSteamAccount"), wide: true);
        }

        /// <summary>
        /// Reads Steam's sign-in from Scarlett's browser. With renew, first loads steamcommunity.com pages in it, so Steam
        /// renews an expired sign-in (its renewal cookie lives in that browser), and returns /chat/clientjstoken's token.
        /// </summary>
        internal async Task<string?> LoadSteamSessionAsync(bool renew = false)
        {
            string? chatToken = null;
            var web = new WebView2 { Width = 1, Height = 1, Opacity = 0, IsHitTestVisible = false };
            _busy++;
            try
            {
                _root.Children.Add(web);
                await web.EnsureCoreWebView2Async();
                if (renew) chatToken = await RenewSteamSignInAsync(web.CoreWebView2);
                var cookies = await web.CoreWebView2.CookieManager.GetCookiesAsync("https://steamcommunity.com");
                SteamCommunity.UseSession(cookies.Select(c => new System.Net.Cookie(c.Name, c.Value, c.Path, c.Domain) { Secure = c.IsSecure, HttpOnly = c.IsHttpOnly }));
                DebugLogger.Log($"[Friends] Steam session: {cookies.Count} cookies, signed in: {SteamCommunity.HasSession}");
                _ = _libraryFeed.RefreshSteamOwnedWithSessionAsync();
                if (!renew) Services.Downloads.SteamRemoteProbe.RunIfAsked();
            }
            catch (Exception ex) { DebugLogger.Log($"[Friends] Steam session unavailable: {ex.GetType().Name} {ex.Message}"); }
            finally
            {
                _busy--;
                // An awaited browser call continues right where the browser reports its result, so the lines above can
                // be running inside one of the browser's own callbacks. Closing it from in there leaves the browser's
                // code to carry on with what was just destroyed, which ended Scarlett now and then (an access violation
                // in WebView2). So it is closed on a later turn of the UI thread, after that callback has returned.
                // If the queue no longer takes work, Scarlett is closing and the browser goes with it.
                _dispatcher.TryEnqueue(() =>
                {
                    _root.Children.Remove(web);
                    web.Close();
                });
            }
            return chatToken;
        }

        /// <summary>For SteamCommunity.RenewSession: renew Steam's sign-in in Scarlett's browser, on the UI thread.</summary>
        internal Task<string?> RenewSteamSessionAsync()
        {
            if (SettingsStore.Data.LinkedSteamId == null) return Task.FromResult<string?>(null);
            var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            if (!_dispatcher.TryEnqueue(async () =>
                {
                    try { done.TrySetResult(await LoadSteamSessionAsync(renew: true)); }
                    catch (Exception ex) { done.TrySetException(ex); }
                }))
                done.TrySetResult(null);
            return done.Task;
        }

        /// <summary>The chat token endpoint first (light); if that isn't signed in, a real page (Steam renews there), then again.</summary>
        private static async Task<string?> RenewSteamSignInAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web)
        {
            const string chat = "https://steamcommunity.com/chat/clientjstoken";
            if (await SteamChatTokenAsync(web, chat) is string token) return token;
            await NavigateQuietlyAsync(web, "https://steamcommunity.com/my/");
            return await SteamChatTokenAsync(web, chat);
        }

        private static async Task<string?> SteamChatTokenAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            if (!await NavigateQuietlyAsync(web, url)) return null;
            try
            {
                var script = await web.ExecuteScriptAsync("document.body ? document.body.innerText : ''");
                using var doc = JsonDocument.Parse(script);
                var (loggedIn, _, token) = SteamWebToken.ParseClientJsToken(doc.RootElement.ValueKind == JsonValueKind.String ? doc.RootElement.GetString() : null);
                DebugLogger.Log($"[Steam] chat token page: signed in {loggedIn}, token {SteamWebToken.Describe(token, DateTimeOffset.UtcNow)}");
                return SteamWebToken.Usable(token, DateTimeOffset.UtcNow) ? token : null;
            }
            catch (Exception ex) { DebugLogger.Log($"[Steam] chat token page unreadable: {ex.GetType().Name}"); return null; }
        }

        /// <summary>Navigate and wait for it to finish, at most 15 s. Logs the address without its query.</summary>
        private static async Task<bool> NavigateQuietlyAsync(Microsoft.Web.WebView2.Core.CoreWebView2 web, string url)
        {
            var finished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Done(Microsoft.Web.WebView2.Core.CoreWebView2 sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) => finished.TrySetResult(e.IsSuccess);
            web.NavigationCompleted += Done;
            try
            {
                web.Navigate(url);
                bool inTime = await Task.WhenAny(finished.Task, Task.Delay(TimeSpan.FromSeconds(15))) == finished.Task;
                bool ok = inTime && finished.Task.Result;
                DebugLogger.Log($"[Steam] renewing the sign-in: {new Uri(url).GetLeftPart(UriPartial.Path)} {(inTime ? ok ? "loaded" : "failed" : "timed out")}");
                return ok;
            }
            finally { web.NavigationCompleted -= Done; }
        }
    }
}
