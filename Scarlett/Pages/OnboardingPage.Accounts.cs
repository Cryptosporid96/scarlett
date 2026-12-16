using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Step = Scarlett.Services.SetupFlow.Step;

namespace Scarlett.Pages
{
    public sealed partial class OnboardingPage
    {
        private enum AccountPage { List, Steam, Epic, EpicWeb, EpicCode, Xbox }
        private AccountPage _accountPage;
        private bool _epicLinked;
        internal bool EpicLinked => _epicLinked;

        private UIElement RenderAccounts() => _accountPage switch
        {
            AccountPage.Steam => RenderSteamAccount(),
            AccountPage.Epic => RenderEpicAccount(),
            AccountPage.EpicWeb => RenderEpicWeb(),
            AccountPage.EpicCode => RenderEpicCode(),
            AccountPage.Xbox => RenderXboxAccount(),
            _ => RenderAccountList(),
        };

        private UIElement RenderAccountList()
        {
            var page = Heading(L10n.Get("BringInYourGames"), L10n.Get("SignAddMoreGamesActivityInstalled"));
            bool steamLinked = SettingsStore.Data.LinkedSteamId != null;
            page.Children.Add(DetailRow(L10n.Get("Steam"), L10n.Get("LinkPublicSteamProfileFriendsActivity"), "\uE77B",
                steamLinked ? Text(L10n.Get("Linked"), 14, Muted) : MakeButton(L10n.Get("SignInToSteam"), () => ShowAccount(AccountPage.Steam))));

            var epic = MakeButton(L10n.Get("SignInToEpic"), () => ShowAccount(AccountPage.Epic));
            epic.Visibility = _epicLinked ? Visibility.Collapsed : Visibility.Visible;
            var epicStatus = Text(L10n.Get("Linked"), 14, Muted);
            epicStatus.Visibility = _epicLinked ? Visibility.Visible : Visibility.Collapsed;
            var epicAction = new Grid { Children = { epic, epicStatus } };
            page.Children.Add(DetailRow(L10n.Get("EpicGames"), L10n.Get("SeeAndInstallTheGamesYouOwn"), "\uE7FC", epicAction));
            if (!_epicLinked) _ = CheckEpicAccountAsync(epic, epicStatus);

            page.Children.Add(DetailRow(L10n.Get("XboxAndGamePass"), L10n.Get("UsesTheAccountSignedInToTheXboxApp"), "\uE713",
                Text(DetectXboxApp() ? L10n.Get("XboxAppDetected") : L10n.Get("XboxAppNotDetected"), 14, Muted)));
            // The Xbox account itself (friends and achievements), as Settings → Accounts signs in to it.
            if (XboxFriends.Available)
                page.Children.Add(DetailRow(L10n.Get("XboxFriends"), L10n.Get("SetupXboxAccountDetail"), "\uE77B",
                    XboxFriends.SignedIn ? Text(L10n.Get("Linked"), 14, Muted) : MakeButton(L10n.Get("SignInToXbox"), () => ShowAccount(AccountPage.Xbox))));
            AddAction(L10n.Get("Continue"), Next, primary: true);
            AddBack();
            return page;
        }

        private static bool DetectXboxApp()
        {
            try
            {
                return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty)
                    .Any(package => package.Id.Name == "Microsoft.GamingApp");
            }
            catch { return false; }
        }

        private async Task CheckEpicAccountAsync(Button signIn, TextBlock status)
        {
            try
            {
                if (!await Legendary.IsSignedInAsync()) return;
                _epicLinked = true;
                if (signIn.FocusState != FocusState.Unfocused)
                    DispatcherQueue.TryEnqueue(() => Actions.Children.OfType<Button>().FirstOrDefault()?.Focus(FocusState.Programmatic));
                signIn.Visibility = Visibility.Collapsed;
                status.Visibility = Visibility.Visible;
            }
            catch (Exception ex) { DebugLogger.Log($"[Epic] onboarding status check failed: {ex.GetType().Name}"); }
        }

        private UIElement RenderSteamAccount()
        {
            var page = Heading(L10n.Get("SignInToSteam"), L10n.Get("SignOnSteamPageBelowLink"));
            var web = AccountSignIn.SteamBrowser(steamId =>
            {
                if (!IsShowingAccount(AccountPage.Steam)) return;
                if (steamId != null)
                {
                    SettingsStore.Data.LinkedSteamId = steamId;
                    SettingsStore.Save();
                }
                ShowAccount(AccountPage.List);
                Hint.Text = steamId == null ? L10n.Get("SteamSignInCouldntBeVerified") : L10n.Get("SteamAccountLinked");
            });
            web.Height = 435;
            page.Children.Add(web);
            AddAction(L10n.Get("BackToAccounts"), Back);
            Hint.Text = L10n.Get("UseTouchMouseKeyboardSignOn");
            return page;
        }

        // Epic: the launcher's sign-in is the easy path (nothing to type); Epic's own page inside Scarlett is the backup,
        // and a browser plus a pasted code is the last resort (for sign-in methods that refuse embedded pages, like Google).
        // Only the old launcher has a sign-in to take over. Without one (the new launcher, or no launcher) that choice
        // could only fail, so it is left out and Epic's page is the recommended one.
        private UIElement RenderEpicAccount()
        {
            var page = Heading(L10n.Get("SignInToEpicGames"), L10n.Get("ChooseHowToConnectYourEpicAccount"));
            bool launcher = Legendary.LauncherSignInFound;
            var options = new StackPanel { Spacing = 10, Margin = new Thickness(0, 10, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left };

            Button? takeOver = null;
            if (launcher)
            {
                takeOver = Choice(L10n.Get("UseTheEpicGamesLauncher"),
                    L10n.Get("EpicLauncherSignedInDescription"),
                    false,
                    () => LinkEpicAsync(Legendary.TryImportLauncherLoginAsync,
                        L10n.Get("EpicLauncherSignInNotFoundUseWebsite")),
                    badge: L10n.Get("Recommended"));
                options.Children.Add(takeOver);
            }
            var website = Choice(L10n.Get("SignInOnEpicsWebsite"),
                L10n.Get("SignWithEpicEmailPasswordOn"),
                false, () => ShowAccount(AccountPage.EpicWeb),
                badge: launcher ? null : L10n.Get("Recommended"));
            options.Children.Add(website);
            page.Children.Add(options);
            _initialFocus = takeOver ?? website;

            AddAction(L10n.Get("BackToAccounts"), Back);
            Hint.Text = launcher ? L10n.Get("EpicLauncherSignInFound") : "";
            return page;
        }

        private UIElement RenderEpicWeb()
        {
            var page = Heading(L10n.Get("SignInOnEpicsWebsite"), L10n.Get("SignOnEpicPageBelowScarlett"));
            Microsoft.UI.Xaml.Controls.WebView2? web = null;
            web = AccountSignIn.EpicBrowser(code =>
            {
                if (!IsShowingAccount(AccountPage.EpicWeb)) return;
                LinkEpicAsync(() => Legendary.SignInWithCodeAsync(code),
                    L10n.Get("EpicDidntAcceptTheSignIn"), from: AccountPage.EpicWeb,
                    failed: () => AccountSignIn.RestartEpicBrowser(web!));
            });
            web.Height = 435;
            page.Children.Add(web);
            AddAction(L10n.Get("Back"), Back);
            AddAction(L10n.Get("UseABrowserInstead"), () => ShowAccount(AccountPage.EpicCode));
            Hint.Text = L10n.Get("UseTouchMouseKeyboardSignOn2");
            return page;
        }

        private UIElement RenderEpicCode()
        {
            var page = Heading(L10n.Get("SignInWithABrowser"), L10n.Get("SignMethodsEpicPageWonAllow"));
            var codeBox = new PasswordBox
            {
                Header = L10n.Get("EpicAuthorizationCode"),
                PlaceholderText = L10n.Get("PasteTheCodeFromEpic"),
                PasswordRevealMode = PasswordRevealMode.Hidden,
                MaxWidth = 540,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            codeBox.Unloaded += (_, _) => codeBox.Password = "";
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(0, 6, 0, 0) };
            buttons.Children.Add(MakeButton(L10n.Get("OpenEpicSignInInBrowser"), async () =>
            {
                try { if (await Windows.System.Launcher.LaunchUriAsync(new Uri(Legendary.LoginUrl))) return; }
                catch { }
                if (IsShowingAccount(AccountPage.EpicCode)) Hint.Text = L10n.Get("CouldntOpenTheEpicSignInPage");
            }));
            page.Children.Add(buttons);
            page.Children.Add(codeBox);
            AddAction(L10n.Get("PasteCodeAndSignIn"), () => LinkEpicAsync(async () =>
            {
                var code = await AccountSignIn.ReadEpicCodeAsync(codeBox.Password);
                codeBox.Password = "";
                return await Legendary.SignInWithCodeAsync(code);
            }, L10n.Get("EpicCouldntAcceptTheCode"), from: AccountPage.EpicCode), primary: true);
            AddAction(L10n.Get("Back"), Back);
            return page;
        }

        private async void LinkEpicAsync(Func<Task<bool>> signIn, string failure, AccountPage from = AccountPage.Epic, Action? failed = null)
        {
            if (_busy) return;
            _busy = true;
            foreach (var button in _actions.Keys) button.IsEnabled = false;
            Hint.Text = L10n.Get("ConnectingToEpicGames");
            try
            {
                _epicLinked = await signIn();
                if (!_epicLinked)
                {
                    Hint.Text = failure;
                    if (IsShowingAccount(from)) failed?.Invoke();
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Epic] onboarding sign-in failed: {ex.GetType().Name}");
                Hint.Text = L10n.Get("CouldntConnectToEpicGamesTryAgain");
                if (IsShowingAccount(from)) failed?.Invoke();
            }
            finally
            {
                _busy = false;
                foreach (var button in _actions.Keys) button.IsEnabled = true;
            }

            if (_epicLinked && IsShowingAccount(from))
            {
                ShowAccount(AccountPage.List);
                Hint.Text = L10n.Get("EpicGamesAccountLinked");
            }
        }

        // Xbox: a code entered on another device (or the QR code scanned), so it works with a controller. The sign-in runs
        // while the page is open and stops when it is left; the page's texts are kept so a fresh render shows the same state.
        // One that ended without signing in stays on the page with why and a Retry, which asks for a new code.
        private CancellationTokenSource? _xboxSignIn;
        private bool _xboxFailed;
        private string _xboxStep = "", _xboxCode = "";
        private Uri? _xboxLink;
        private TextBlock? _xboxStepText, _xboxCodeText, _xboxFinishText;
        private Image? _xboxPhone;

        private UIElement RenderXboxAccount()
        {
            var page = Heading(L10n.Get("SignInToXbox"), L10n.Get("ScarlettUsesXboxSignOnlyShow"));
            var body = new StackPanel { Spacing = 14, Margin = new Thickness(0, 14, 0, 0), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left };
            _xboxStepText = Text(_xboxStep, TypeRamp.Subtitle);
            _xboxPhone = new Image { Width = 180, Height = 180, HorizontalAlignment = HorizontalAlignment.Left, Visibility = Visibility.Collapsed };
            _xboxCodeText = new TextBlock
            {
                Text = _xboxCode, FontSize = TypeRamp.Hero, FontWeight = TypeRamp.Bold, IsTextSelectionEnabled = true, CharacterSpacing = 200,
            };
            // Approving in Authenticator isn't the end: the page on the phone asks to accept Scarlett's access as well.
            _xboxFinishText = Text(L10n.Get("XboxSignInFinishOnPhone"), TypeRamp.Body, Muted);
            _xboxFinishText.Visibility = _xboxCode.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            body.Children.Add(_xboxStepText);
            body.Children.Add(_xboxCodeText);
            body.Children.Add(_xboxFinishText);
            body.Children.Add(_xboxPhone);
            page.Children.Add(body);
            if (_xboxLink != null) ShowXboxPhoneCode(_xboxLink);
            if (_xboxFailed) AddAction(L10n.Get("Retry"), RetryXboxSignIn, primary: true);
            AddAction(L10n.Get("BackToAccounts"), Back);
            if (_xboxSignIn == null) StartXboxSignIn();
            return page;
        }

        private void RetryXboxSignIn()
        {
            EndXboxSignIn();
            Render();
        }

        private async void StartXboxSignIn()
        {
            var cts = _xboxSignIn = new CancellationTokenSource();
            _xboxFailed = false;
            SetXboxStep(L10n.Get("GettingASignInCode"), "");
            _xboxLink = null;
            try
            {
                var device = await XboxFriends.StartSignInAsync(cts.Token);
                if (cts.IsCancellationRequested) return;
                SetXboxStep(L10n.Format("OnYourPhoneOrAnotherDeviceGoTo0", device.VerificationUri.Replace("https://", "")), device.UserCode);
                if (Uri.TryCreate(device.VerificationUri, UriKind.Absolute, out var link) && link.Scheme == "https")
                {
                    _xboxLink = link;
                    ShowXboxPhoneCode(link);
                }
                await XboxFriends.FinishSignInAsync(device, cts.Token);
                if (cts.IsCancellationRequested || !IsShowingAccount(AccountPage.Xbox))
                {
                    DebugLogger.Log("[Xbox] onboarding sign-in finished after its page was left");
                    return;
                }
                EndXboxSignIn();
                ShowAccount(AccountPage.List);
                Hint.Text = XboxFriends.Gamertag is string tag ? L10n.Format("SignedInToXboxAs0", tag) : L10n.Get("SignedInToXbox");
            }
            // Only the page being left ends it quietly; a request that timed out is a failure to show like any other.
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Xbox] onboarding sign-in failed: {ex.GetType().Name} {ex.Message}");
                if (cts.IsCancellationRequested || !ReferenceEquals(_xboxSignIn, cts)) return;
                SetXboxStep(Surfaces.XboxSignInText.For(ex), "");
                _xboxLink = null;
                _xboxFailed = true;
                // Drawn again for its Retry; the finished sign-in stays in _xboxSignIn so the render doesn't start another.
                if (IsShowingAccount(AccountPage.Xbox)) Render();
            }
        }

        private void SetXboxStep(string step, string code)
        {
            _xboxStep = step;
            _xboxCode = code;
            if (_xboxStepText != null) _xboxStepText.Text = step;
            if (_xboxCodeText != null) _xboxCodeText.Text = code;
            if (_xboxFinishText != null) _xboxFinishText.Visibility = code.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (code.Length == 0 && _xboxPhone != null) _xboxPhone.Visibility = Visibility.Collapsed;
        }

        private async void ShowXboxPhoneCode(Uri link)
        {
            if (_xboxPhone is not { } phone) return;
            try { await PhoneCode.ShowAsync(phone, link); phone.Visibility = Visibility.Visible; }
            catch (Exception ex) { DebugLogger.Log($"[Xbox] QR code: {ex.GetType().Name}"); }
        }

        /// <summary>Stops a sign-in that is waiting for its code to be entered (leaving the page, or setup).</summary>
        private void EndXboxSignIn()
        {
            _xboxSignIn?.Cancel();
            _xboxSignIn = null;
            _xboxFailed = false;
            _xboxStep = _xboxCode = "";
            _xboxLink = null;
        }

        private bool IsShowingAccount(AccountPage account) => Visibility == Visibility.Visible
            && _step == Step.Accounts && _accountPage == account;

        private void ShowAccount(AccountPage account)
        {
            if (account != AccountPage.Xbox) EndXboxSignIn();
            _accountPage = account;
            Render();
        }
    }
}
