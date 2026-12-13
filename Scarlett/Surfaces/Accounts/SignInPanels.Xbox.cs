using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Threading;

namespace Scarlett.Surfaces
{
    internal sealed partial class SignInPanels
    {
        /// <summary>Xbox sign-in with a code entered on another device, so it works with a controller.</summary>
        internal async void OpenXboxSignIn()
        {
            if (_settings.Active is not { } settings || ThemePreview.Holds(PreviewGate.SignIn)) return;
            if (XboxFriends.SignedIn)
            {
                _host.Confirm(PanelSide.Right, L10n.Get("SignOutXboxXboxFriendsLeave"), L10n.Get("SignOut"), () =>
                {
                    XboxFriends.SignOut();
                    settings.Refresh();
                    _friendsFeed.RefreshSoon();
                    _ = _friendsFeed.RefreshAsync();
                });
                return;
            }

            var panel = new PadPanel(PanelSide.Full, "Xbox", L10n.Get("SignInToXbox"));
            panel.List.Visibility = Visibility.Collapsed;
            var body = new StackPanel { Spacing = 18, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var step = new TextBlock { Text = L10n.Get("GettingASignInCode"), FontSize = TypeRamp.TitleSmall, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            var code = new TextBlock { FontSize = TypeRamp.Hero, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center, IsTextSelectionEnabled = true, CharacterSpacing = 200 };
            var note = new TextBlock
            {
                Text = L10n.Get("ScarlettUsesXboxSignOnlyShow"),
                FontSize = TypeRamp.BodySmall, Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(Palette.TextSecondary), TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            };
            body.Children.Add(step);
            var phone = new Image { Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            body.Children.Add(phone);
            body.Children.Add(code);
            body.Children.Add(note);
            panel.Extra = body;
            var cts = new CancellationTokenSource();
            panel.Closed += () => cts.Cancel();
            _settings.OpenPage(panel, L10n.Get("SignInToXbox"), wide: true);

            _busy++;
            try
            {
                var device = await XboxFriends.StartSignInAsync();
                step.Text = L10n.Format("OnYourPhoneOrAnotherDeviceGoTo0", device.VerificationUri.Replace("https://", ""));
                code.Text = device.UserCode;
                if (Uri.TryCreate(device.VerificationUri, UriKind.Absolute, out var link) && link.Scheme == "https")
                {
                    try { await PhoneCode.ShowAsync(phone, link); phone.Visibility = Visibility.Visible; }
                    catch (Exception ex) { DebugLogger.Log($"[Xbox] QR code: {ex.GetType().Name}"); }
                }
                bool ok = await XboxFriends.FinishSignInAsync(device, cts.Token);
                if (_settings.Active != settings || settings.ActivePage != panel) return;
                panel.Back?.Invoke();
                settings.Refresh();
                if (!ok) { _host.ShowToast(L10n.Get("XboxSignInDidntFinishTryAgain"), NoticeKind.Error); return; }
                _host.ShowToast(XboxFriends.Gamertag is string tag ? L10n.Format("SignedInToXboxAs0", tag) : L10n.Get("SignedInToXbox"));
                _friendsFeed.RefreshSoon();
                _ = _friendsFeed.RefreshAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] sign-in failed: {ex.GetType().Name} {ex.Message}");
                // An answer from Microsoft that says no (a sign-in Microsoft no longer accepts, or a broken app registration) isn't
                // a connection problem: say so, rather than send the player to check their Wi-Fi.
                step.Text = L10n.Get(ex is System.Net.Http.HttpRequestException { StatusCode: not null }
                    ? "MicrosoftRefusedXboxSignIn" : "CouldnReachMicrosoftSignCheckConnection");
                code.Text = "";
            }
            finally { _busy--; }
        }
    }
}
