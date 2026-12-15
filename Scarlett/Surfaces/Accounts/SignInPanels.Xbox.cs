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
        internal void OpenXboxSignIn()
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

            var panel = new PadPanel(PanelSide.Full, "Xbox", L10n.Get("SignInToXbox"), settingsRows: true);
            panel.List.Visibility = Visibility.Collapsed;
            var body = new StackPanel { Spacing = 18, MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var step = new TextBlock { FontSize = TypeRamp.TitleSmall, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            var code = new TextBlock { FontSize = TypeRamp.Hero, FontWeight = TypeRamp.Bold, HorizontalAlignment = HorizontalAlignment.Center, IsTextSelectionEnabled = true, CharacterSpacing = 200 };
            var secondary = new Microsoft.UI.Xaml.Media.SolidColorBrush(Palette.TextSecondary);
            // Approving in Authenticator isn't the end: the page on the phone asks to accept Scarlett's access as well.
            var finish = new TextBlock
            {
                Text = L10n.Get("XboxSignInFinishOnPhone"), FontSize = TypeRamp.Body, Foreground = secondary,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Visibility = Visibility.Collapsed,
            };
            var note = new TextBlock
            {
                Text = L10n.Get("ScarlettUsesXboxSignOnlyShow"),
                FontSize = TypeRamp.BodySmall, Foreground = secondary, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center,
            };
            body.Children.Add(step);
            var phone = new Image { Width = 220, Height = 220, HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed };
            body.Children.Add(phone);
            body.Children.Add(code);
            body.Children.Add(finish);
            body.Children.Add(note);
            panel.Extra = body;
            var cts = new CancellationTokenSource();
            panel.Closed += () => cts.Cancel();
            _settings.OpenPage(panel, L10n.Get("SignInToXbox"), wide: true);

            // One sign-in at a time; after one that ended without signing in, Retry starts again with a new code.
            bool running = false;
            async void Run()
            {
                if (running || cts.IsCancellationRequested) return;
                running = true;
                panel.List.Visibility = Visibility.Collapsed;
                step.Text = L10n.Get("GettingASignInCode");
                code.Text = "";
                phone.Visibility = finish.Visibility = Visibility.Collapsed;
                _busy++;
                try
                {
                    var device = await XboxFriends.StartSignInAsync(cts.Token);
                    step.Text = L10n.Format("OnYourPhoneOrAnotherDeviceGoTo0", device.VerificationUri.Replace("https://", ""));
                    code.Text = device.UserCode;
                    finish.Visibility = Visibility.Visible;
                    if (Uri.TryCreate(device.VerificationUri, UriKind.Absolute, out var link) && link.Scheme == "https")
                    {
                        try { await PhoneCode.ShowAsync(phone, link); phone.Visibility = Visibility.Visible; }
                        catch (Exception ex) { DebugLogger.Log($"[Xbox] QR code: {ex.GetType().Name}"); }
                    }
                    await XboxFriends.FinishSignInAsync(device, cts.Token);
                    if (_settings.Active != settings || settings.ActivePage != panel)
                    {
                        DebugLogger.Log("[Xbox] sign-in finished after its page was left");
                        return;
                    }
                    panel.Back?.Invoke();
                    settings.Refresh();
                    _host.ShowToast(XboxFriends.Gamertag is string tag ? L10n.Format("SignedInToXboxAs0", tag) : L10n.Get("SignedInToXbox"));
                    _friendsFeed.RefreshSoon();
                    _ = _friendsFeed.RefreshAsync();
                }
                // Only the page being left ends it quietly; a request that timed out is a failure to show like any other.
                catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    DebugLogger.Log($"[Xbox] sign-in failed: {ex.GetType().Name} {ex.Message}");
                    if (cts.IsCancellationRequested) return;
                    step.Text = XboxSignInText.For(ex);
                    code.Text = "";
                    phone.Visibility = finish.Visibility = Visibility.Collapsed;
                    panel.List.SetRows(new[]
                    {
                        new PadRow { Label = L10n.Get("Retry"), Glyph = "\uE72C", Invoke = Run },
                        new PadRow { Label = L10n.Get("Back"), Glyph = "\uE72B", Invoke = () => panel.Back?.Invoke() },
                    });
                    panel.List.Visibility = Visibility.Visible;
                }
                finally
                {
                    _busy--;
                    running = false;
                }
            }
            Run();
        }
    }
}
