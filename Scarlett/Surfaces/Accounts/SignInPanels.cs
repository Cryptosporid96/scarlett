using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Services;
using Scarlett.Services.Downloads;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The store sign-ins: Epic Games (here), linking a Steam account and reading Steam's sign-in from Scarlett's browser
    /// (SignInPanels.Steam.cs), the Xbox sign-in (SignInPanels.Xbox.cs), and Store setup. Its pages open inside Settings
    /// when Settings is open, otherwise on the shell's panel stack, reached through <see cref="IShellHost"/>. It keeps
    /// whether an Epic account is signed in, which Settings → Accounts shows.
    /// </summary>
    internal sealed partial class SignInPanels
    {
        private readonly IShellHost _host;

        /// <summary>Settings: the pages open inside it while it is open, and its rows follow a sign-in.</summary>
        private readonly SettingsSurface _settings;

        /// <summary>The games owned, loaded again after a sign-in.</summary>
        private readonly LibraryFeed _libraryFeed;

        /// <summary>Friends, refreshed after a Steam link or an Xbox sign-in or sign-out.</summary>
        private readonly FriendsFeed _friendsFeed;

        /// <summary>The shell's frame, where Scarlett's browser is put while Steam's sign-in is read from it.</summary>
        private readonly Grid _root;

        /// <summary>The UI thread, where Steam's sign-in is renewed.</summary>
        private readonly DispatcherQueue _dispatcher = DispatcherQueue.GetForCurrentThread();

        public SignInPanels(IShellHost host, SettingsSurface settings, LibraryFeed libraryFeed, FriendsFeed friendsFeed, Grid root)
        {
            _host = host;
            _settings = settings;
            _libraryFeed = libraryFeed;
            _friendsFeed = friendsFeed;
            _root = root;
        }

        /// <summary>An Epic account is signed in, as last checked (when Settings opened, by a sign-in, or before a download).</summary>
        internal bool EpicSignedIn
        {
            get => _epicSignedIn;
            set => _epicSignedIn = value;
        }

        private bool _epicSignedIn;

        /// <summary>The Epic Games sign-in; <paramref name="after"/> runs once an account is signed in.</summary>
        internal async void OpenEpicSignIn(Action? after)
        {
            // A theme preview signs in and out of nothing (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.SignIn)) return;
            _busy++;
            // async void: an error escaping here would end the app. Log it and stay up.
            try { await OpenEpicSignInAsync(after); }
            catch (Exception ex) { DebugLogger.Log($"[CRASH] Epic sign-in: {ex}"); }
            finally { _busy--; }
        }

        // Sign-ins in progress: the shell isn't built again in a new theme under one (ShellRebuildRules).
        private int _busy;

        /// <summary>A sign-in is in progress (Epic's, Xbox's code, Steam's sign-in read in Scarlett's browser).</summary>
        internal bool Busy => _busy > 0;

        private async Task OpenEpicSignInAsync(Action? after)
        {
            var settings = _settings.Active;
            var origin = settings?.ActivePage;
            _host.ShowToast(L10n.Get("CheckingYourEpicAccount"), NoticeKind.Working);
            try
            {
                if (await Legendary.IsSignedInAsync())
                {
                    _epicSignedIn = true;
                    _settings.Active?.Refresh();
                    _ = _libraryFeed.LoadOwnedAsync(force: true);
                    _host.ShowToast(L10n.Get("SignedInToEpicGames"));
                    after?.Invoke();
                    return;
                }
            }
            catch (Exception ex) { DebugLogger.Log($"[Epic] status check failed: {ex.GetType().Name}"); }

            _host.HideToast();
            if (settings != null && (settings != _settings.Active || settings.ActivePage != origin)) return;

            bool launcher = Legendary.LauncherSignInFound;
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignIn"), settingsRows: settings != null);
            var pages = new List<PadPanel> { panel };
            var rows = new List<PadRow>();
            // Only the old launcher has a sign-in to take over. Without one (the new launcher, or no launcher) the
            // row could only fail, so it is left out and Epic's website leads.
            if (launcher)
                rows.Add(new PadRow { Label = L10n.Get("UseTheEpicGamesLauncherRecommended"), Glyph = "\uE8AB",
                    Detail = L10n.Get("EasiestTakesOverTheLaunchersSignIn"),
                    Invoke = () => SignInEpicAsync(pages, settings, after, Legendary.TryImportLauncherLoginAsync,
                        L10n.Get("NoEpicGamesLauncherSignInFound")) });
            rows.Add(new PadRow { Label = L10n.Get("SignInOnEpicsWebsite"), Glyph = "\uE774", OpensPage = true,
                Detail = L10n.Get("SignInOnEpicsWebsiteDescription"),
                Invoke = () => OpenEpicWebSignIn(pages, settings, after) });
            rows.Add(new PadRow { Label = L10n.Get("SignInWithABrowserCode"), Glyph = "\uE8A7", OpensPage = true,
                Detail = L10n.Get("SignInWithABrowserCodeDescription"),
                Invoke = () => OpenEpicCodeSignIn(pages, settings, after) });
            rows.Add(new PadRow { Label = L10n.Get("Cancel"), Glyph = "\uE711", Invoke = () => panel.Back?.Invoke() });
            panel.List.SetRows(rows);
            _settings.OpenPage(panel, L10n.Get("EpicGamesSignIn"),
                launcher ? L10n.Get("UseTheEpicLauncherSignInOrTheWebsite") : L10n.Get("ChooseHowToConnectYourEpicAccount"));
        }

        private bool _epicSigningIn;

        /// <summary>Runs one Epic sign-in method; on success closes the sign-in <paramref name="pages"/> that are still open.</summary>
        private async void SignInEpicAsync(List<PadPanel> pages, SettingsView? settings, Action? after, Func<Task<bool>> signIn, string failure, Action? failed = null)
        {
            if (_epicSigningIn) return;
            _epicSigningIn = true;
            try
            {
                _host.ShowToast(L10n.Get("ConnectingEpicGames"), NoticeKind.Working);
                _epicSignedIn = await signIn();
                if (!_epicSignedIn)
                {
                    _host.ShowToast(failure, NoticeKind.Error);
                    failed?.Invoke();
                    return;
                }
                for (int i = pages.Count - 1; i >= 0; i--)
                {
                    var page = pages[i];
                    bool onTop = settings != null ? _settings.Active == settings && settings.ActivePage == page : _host.TopPanel == page;
                    if (onTop) page.Back?.Invoke();
                }
                _settings.Active?.Refresh();
                _ = _libraryFeed.LoadOwnedAsync(force: true);
                _host.ShowToast(L10n.Get("SignedInToEpicGamesSyncingYourLibrary"));
                after?.Invoke();
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Epic] sign-in failed: {ex.GetType().Name}");
                _host.ShowToast(L10n.Get("CouldnTConnectEpicGamesTrySigningInAgain"), NoticeKind.Error);
                failed?.Invoke();
            }
            finally { _epicSigningIn = false; }
        }

        private void OpenEpicWebSignIn(List<PadPanel> pages, SettingsView? settings, Action? after)
        {
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignInOnEpicsWebsite"), settingsRows: settings != null);
            panel.List.Visibility = Visibility.Collapsed;
            pages.Add(panel);
            WebView2? web = null;
            web = AccountSignIn.EpicBrowser(code => SignInEpicAsync(pages, settings, after,
                () => Legendary.SignInWithCodeAsync(code), L10n.Get("EpicDidntAcceptTheSignIn"),
                failed: () => AccountSignIn.RestartEpicBrowser(web!)));
            panel.Extra = web;
            _settings.OpenPage(panel, L10n.Get("SignInOnEpicsWebsite"), wide: true);
        }

        private void OpenEpicCodeSignIn(List<PadPanel> pages, SettingsView? settings, Action? after)
        {
            var codeBox = new PasswordBox
            {
                PlaceholderText = L10n.Get("EpicAuthorizationCode"),
                Margin = new Thickness(16, 0, 16, 16),
            };
            var panel = new PadPanel(PanelSide.Full, "Epic Games", L10n.Get("SignInWithABrowserCode"), settingsRows: settings != null) { Extra = codeBox };
            pages.Add(panel);
            panel.List.SetRows(new[]
            {
                new PadRow { Label = L10n.Get("OpenEpicSignIn"), Glyph = "\uE8A7",
                    Detail = L10n.Get("OpenEpicSignInDescription"),
                    Invoke = async () =>
                    {
                        if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(Legendary.LoginUrl)))
                            _host.ShowToast(L10n.Get("EpicSignInPageOpenFailed"), NoticeKind.Error);
                    } },
                new PadRow { Label = L10n.Get("PasteCodeAndSignIn"), Glyph = "\uE77B", Invoke = () => SignInEpicAsync(pages, settings, after, async () =>
                    {
                        var code = await AccountSignIn.ReadEpicCodeAsync(codeBox.Password);
                        codeBox.Password = "";
                        return await Legendary.SignInWithCodeAsync(code);
                    }, L10n.Get("EpicCouldnTAcceptThatCode")) },
                new PadRow { Label = L10n.Get("Back"), Glyph = "\uE72B", Invoke = () => panel.Back?.Invoke() },
            });
            _settings.OpenPage(panel, L10n.Get("SignInWithABrowserCode"), L10n.Get("SignInInYourBrowserThenPasteTheCodeHere"));
        }

        /// <summary>
        /// Settings opened: whether an Epic account is signed in is checked again, and Settings' rows follow while its
        /// panel (<paramref name="settings"/>) is still on top.
        /// </summary>
        internal async Task CheckEpicSignInAsync(PadPanel settings)
        {
            try
            {
                _epicSignedIn = await Legendary.IsSignedInAsync();
                if (_host.TopPanel == settings) _settings.Active?.Refresh();
            }
            catch (Exception ex) { DebugLogger.Log($"[Settings] Epic status check failed: {ex.Message}"); }
        }

        /// <summary>Store setup: each store's app to sign in to or install, and a library refresh.</summary>
        internal void OpenStoreSetup()
        {
            const string xboxStore = "ms-windows-store://pdp/?productid=9MV0B5HZVK9Z";
            const string gamingServices = "ms-windows-store://pdp/?productid=9MWPM2CQNLHN";
            var panel = new PadPanel(PanelSide.Full, L10n.Get("StoreSetup"), L10n.Format("Press0OrCtrlShiftHToGetBackToScarlett", LivingRoomPanels.MenuButtonName), settingsRows: true);
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Get("Steam"), Detail = L10n.Get("SignInToTheSteamClient"),
                    Invoke = () => _host.OpenUri(GameSources.SteamAppsFolders().Count > 0
                        ? "steam://open/main" : "https://store.steampowered.com/about/") },
                new() { Label = L10n.Get("EpicGames"), Detail = L10n.Get("LinkAnAccountToSeeAndInstallYourGames"), Invoke = () => OpenEpicSignIn(null) },
                new() { Label = L10n.Get("XboxAndGamePass"), Detail = L10n.Get("SignInToTheXboxAppForGameInstalls"),
                    Invoke = () => _host.OpenUri(IsStorePackageInstalled("Microsoft.GamingApp") ? "xbox://" : xboxStore) },
                new() { Label = L10n.Get("GamingServices"), Detail = L10n.Get("OpenTheMicrosoftStoreEntryForInstallation"),
                    Value = () => L10n.Get(IsStorePackageInstalled("Microsoft.GamingServices") ? "Installed" : "Missing"),
                    Invoke = () => _host.OpenUri(gamingServices) },
                new() { Label = L10n.Get("GOGGalaxy"), Detail = L10n.Get("OnlyInstalledGOGGamesShow"),
                    Value = () => L10n.Get(GogGalaxy.ClientPath() != null ? "Installed" : "Missing"),
                    Invoke = OpenGogGalaxy },
                new() { Label = L10n.Get("RefreshLibrary"), Invoke = async () => { await LibraryService.ForceRefreshAsync(); _host.ShowToast(L10n.Get("LibraryRefreshed")); } },
            });
            _settings.OpenPage(panel, L10n.Get("StoreSetup"));
        }

        /// <summary>Galaxy itself when it's installed (to sign in or install games there), else its download page.</summary>
        private void OpenGogGalaxy()
        {
            if (GogGalaxy.ClientPath() is not string client) { _host.OpenUri("https://www.gog.com/galaxy"); return; }
            if (ThemePreview.Holds(PreviewGate.LeaveScarlett)) return; // a theme preview keeps Scarlett in front
            if (!GogGalaxy.Open(client)) _host.OpenUri("https://www.gog.com/galaxy");
        }

        private static bool IsStorePackageInstalled(string packageName)
        {
            try
            {
                return new Windows.Management.Deployment.PackageManager().FindPackagesForUser(string.Empty)
                    .Any(package => package.Id.Name == packageName);
            }
            catch { return false; }
        }
    }
}
