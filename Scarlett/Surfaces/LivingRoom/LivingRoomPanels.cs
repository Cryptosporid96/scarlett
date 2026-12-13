using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.WiFi;
using Windows.Networking.Connectivity;
using Windows.Security.Credentials;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The living room's own menus, for a PC on a TV with a controller: Quick settings (audio output, the display Scarlett
    /// opens on, Wi-Fi, Bluetooth, controllers), the running games with a way to close one that's stuck, and buying a game
    /// with a code to open the checkout on a phone. The view for <see cref="LivingRoomViewModel"/>. They're panels, so they
    /// open on the shell's panel stack (as a page of Settings when Settings is open) through <see cref="IShellHost"/>, over
    /// every screen (<see cref="PanelStack"/>). The game menu's living-room Home menu, Settings and the game page open them.
    /// The Wi-Fi and Bluetooth pages are every device's: Settings → Connections and Quick access's Connections tiles open
    /// them too (Connections switches the radios and reads what they show).
    /// </summary>
    internal sealed partial class LivingRoomPanels
    {
        private readonly IShellHost _host;
        private readonly HomeFeed _home;
        private readonly LibraryFeed _library;
        private readonly LivingRoomViewModel _model;

        public LivingRoomPanels(IShellHost host, HomeFeed home, LibraryFeed library)
        {
            _host = host;
            _home = home;
            _library = library;
            _model = new LivingRoomViewModel(PowerService.RunningGames, () => SettingsStore.Data.LivingRoomDisplay,
                display => { SettingsStore.Data.LivingRoomDisplay = display; SettingsStore.Save(); }, Open);
        }

        /// <summary>The living-room menu button as hints name it (Settings → In game → Menu button).</summary>
        internal static string MenuButtonName => SettingsStore.Data.XboxButtonMenu ? L10n.Get("TheXboxButton") : L10n.Get("MenuButtonViewAndMenu");

        public void OpenQuickSettings() => _model.Run(LivingRoomViewModel.OpenQuickSettings);

        public void OpenRunningGames() => _model.Run(LivingRoomViewModel.OpenRunningGames);

        /// <summary>Settings → Launcher display, also on Quick settings.</summary>
        public void OpenLauncherDisplays() => _model.Run(LivingRoomViewModel.LauncherDisplay);

        /// <summary>Buying in the living room: the checkout as a code to open on the phone (or on this PC when a phone can't).</summary>
        public void OpenPhoneCheckout(string checkout) => _model.Run(LivingRoomViewModel.OpenCheckout, checkout);

        /// <summary>The Wi-Fi page, on any device: Settings → Connections opens it too.</summary>
        public void OpenWiFiPage() => _model.Run(LivingRoomViewModel.WiFi);

        /// <summary>
        /// Pair a new device, on any device: Settings → Connections opens it under its list of paired devices, so it lists
        /// only the devices nearby (the living room's Bluetooth page lists both).
        /// </summary>
        public void OpenBluetoothPage() => OpenBluetooth(pairedList: false);

        /// <summary>
        /// Opens Settings at Connections and then the page given over it; set by Settings → Connections
        /// (ConnectionsSettingsRows), which knows Settings. Until it is, Settings opens at the top.
        /// </summary>
        internal Action<Action>? OpenInConnections { get; set; }

        /// <summary>
        /// Settings → Connections → Wi-Fi, from the menu: with <paramref name="network"/>, its password page as soon as the
        /// scan finds it (Quick access's Wi-Fi list has no room to type one).
        /// </summary>
        public void OpenWiFiInSettings(string? network = null) => InConnections(() => OpenWiFi(network));

        /// <summary>Settings → Connections → Pair a new device, from the menu (Pair a new device in Quick access's Bluetooth list).</summary>
        public void OpenBluetoothInSettings() => InConnections(OpenBluetoothPage);

        private void InConnections(Action page)
        {
            if (OpenInConnections is { } open) open(page);
            else
            {
                _host.OpenSettings();
                page();
            }
        }

        /// <summary>What the model's actions do, by ID.</summary>
        private void Open(string id, object? argument)
        {
            switch (id)
            {
                case LivingRoomViewModel.OpenQuickSettings: ShowQuickSettings(); break;
                case LivingRoomViewModel.AudioOutput: OpenAudioOutputs(); break;
                case LivingRoomViewModel.LauncherDisplay: ShowLauncherDisplays(); break;
                case LivingRoomViewModel.WiFi: OpenWiFi(null); break;
                case LivingRoomViewModel.Bluetooth: OpenBluetooth(); break;
                case LivingRoomViewModel.Controllers: OpenConnectedPads(); break;
                case LivingRoomViewModel.OpenRunningGames: ShowRunningGames(); break;
                case LivingRoomViewModel.OpenRunningGame when argument is Game game: ShowRunningGame(game); break;
                case LivingRoomViewModel.ReturnToGame when argument is Game game:
                    if (ThemePreview.Holds(PreviewGate.Resume)) break;
                    _host.CloseAllPanels();
                    _home.ReturnToRunning(game);
                    break;
                case LivingRoomViewModel.AskToClose when argument is Game game:
                    if (ThemePreview.Holds(PreviewGate.Close)) break;
                    GameSession.RequestClose(game);
                    _host.ShowToast(L10n.Get("SentACloseRequest"));
                    break;
                case LivingRoomViewModel.ForceClose when argument is Game game:
                    _host.Confirm(PanelSide.Left, L10n.Format("Close0ImmediatelyUnsavedProgressLost", game.Name), L10n.Get("ForceClose"),
                        () => { GameSession.ForceClose(game); _host.CloseAllPanels(); });
                    break;
                case LivingRoomViewModel.OpenCheckout when argument is string checkout: ShowPhoneCheckout(checkout); break;
            }
        }

        private void ShowRunningGames()
        {
            var panel = new PadPanel(PanelSide.Left, L10n.Get("RunningGames"), L10n.Get("SwitchGamesOrCloseOneThatIsStuck"), 440);
            var games = _model.RunningGames;
            panel.List.SetRows(games.Count == 0 ? new[] { PadRow.Section(L10n.Get("NoLibraryGamesAreRunning")) }
                : games.Select(game => new PadRow { Label = game.Name, OpensPage = true, Invoke = () => _model.Run(LivingRoomViewModel.OpenRunningGame, game) }));
            _host.OpenSettingsPage(panel, L10n.Get("RunningGames"));
        }

        private void ShowRunningGame(Game game)
        {
            var panel = new PadPanel(PanelSide.Left, L10n.Get("RunningGame"), game.Name, 440);
            panel.List.SetRows(_model.RunningGameActions.Select(action => new PadRow
            {
                Label = action switch
                {
                    LivingRoomViewModel.ReturnToGame => L10n.Get("ReturnToGame"),
                    LivingRoomViewModel.AskToClose => L10n.Get("AskGameToClose"),
                    _ => L10n.Get("ForceCloseGame"),
                },
                Invoke = () => _model.Run(action, game),
            }).ToArray());
            _host.OpenSettingsPage(panel, game.Name);
        }

        private async void ShowPhoneCheckout(string checkout)
        {
            if (!Uri.TryCreate(checkout, UriKind.Absolute, out var original)) return;
            Uri? phone = LivingRoomViewModel.PhoneLink(original);
            if (phone == null) { _host.OpenUri(original.AbsoluteUri); return; }
            var panel = new PadPanel(PanelSide.Right, L10n.Get("OpenOnYourPhone"), phone.Host, 440);
            var code = new Image { Width = 210, Height = 210, HorizontalAlignment = HorizontalAlignment.Center };
            panel.Extra = code;
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Get("RefreshOwnedGames"), Detail = L10n.Get("UseThisAfterCompletingCheckout"), Invoke = async () =>
                    {
                        await _library.LoadOwnedAsync(force: true);
                        await LibraryService.ForceRefreshAsync();
                        panel.Back?.Invoke();
                        _host.RefreshGamePage();
                    } },
                new() { Label = L10n.Get("OpenOnThisPC"), Detail = L10n.Format("PressCtrlShiftHOr0ToReturn", MenuButtonName), Invoke = () => _host.OpenUri(original.AbsoluteUri) },
            });
            _host.OpenSettingsPage(panel, L10n.Get("Checkout"));
            try { await PhoneCode.ShowAsync(code, phone); }
            catch (Exception ex) { DebugLogger.Log($"[Store] QR code: {ex.GetType().Name}"); _host.ShowToast(L10n.Get("CouldnTCreateAPhoneLink"), NoticeKind.Error); }
        }

        private void ShowQuickSettings()
        {
            var panel = new PadPanel(PanelSide.Left, L10n.Get("QuickSettings"), L10n.Get("LivingRoomPC"), 440);
            panel.List.SetRows(_model.QuickSettings.Select(QuickSettingsRow).ToArray());
            _host.OpenSettingsPage(panel, L10n.Get("QuickSettings"));
        }

        private PadRow QuickSettingsRow(string page) => page switch
        {
            LivingRoomViewModel.AudioOutput => new() { Label = L10n.Get("AudioOutput"), Detail = L10n.Get("SwitchBetweenTheTvSpeakersAndHeadphones"), Invoke = () => _model.Run(page) },
            LivingRoomViewModel.LauncherDisplay => new() { Label = L10n.Get("LauncherDisplay"), Detail = L10n.Get("ChooseWhichDisplayScarlettOpensOn"), Invoke = () => _model.Run(page) },
            LivingRoomViewModel.WiFi => new() { Label = L10n.Get("WiFi"), Value = NetworkStatus, Invoke = () => _model.Run(page) },
            LivingRoomViewModel.Bluetooth => new() { Label = L10n.Get("Bluetooth"), Detail = L10n.Get("PairAControllerOrHeadset"), Invoke = () => _model.Run(page) },
            _ => new() { Label = L10n.Get("Controllers"), Detail = L10n.Get("CheckThatWindowsSeesYourGamepads"), Invoke = () => _model.Run(page) },
        };

        private static string NetworkStatus()
        {
            try
            {
                if (Connections.ConnectedNetwork() is { } network) return network;
                return NetworkInformation.GetInternetConnectionProfile() == null ? L10n.Get("Offline") : L10n.Get("Connected");
            }
            catch { return L10n.Get("Unavailable"); }
        }

        /// <summary>The display Scarlett opens on, named as the Launcher display page names it.</summary>
        public string LauncherDisplayName()
        {
            ulong chosen = _model.Display;
            if (chosen != 0 && LivingRoomViewModel.DisplayNumber(chosen, DisplayArea.FindAll().Select(area => area.DisplayId.Value)) is int number)
                return L10n.Format("Display0", number);
            return L10n.Get("WindowsMainDisplay");
        }

        private void ShowLauncherDisplays()
        {
            var panel = new PadPanel(PanelSide.Left, L10n.Get("QuickSettings"), L10n.Get("LauncherDisplay"), 440);
            var rows = new List<PadRow>
            {
                new() { Label = L10n.Get("WindowsMainDisplay"), Value = () => _model.IsChosen(0) ? L10n.Get("Selected") : "",
                    Invoke = () => SelectDisplay(0) },
            };
            foreach (var (display, index) in DisplayArea.FindAll().Select((area, index) => (area, index)))
            {
                ulong id = display.DisplayId.Value;
                var size = display.OuterBounds;
                rows.Add(new PadRow
                {
                    Label = L10n.Format("Display0", index + 1),
                    Detail = $"{size.Width} × {size.Height}" + (display.IsPrimary ? L10n.Get("MainDisplay") : ""),
                    Value = () => _model.IsChosen(id) ? L10n.Get("Selected") : "",
                    Invoke = () => SelectDisplay(id),
                });
            }
            panel.List.SetRows(rows);
            _host.OpenSettingsPage(panel, L10n.Get("LauncherDisplay"));

            void SelectDisplay(ulong id)
            {
                _model.Run(LivingRoomViewModel.SelectDisplay, id);
                panel.List.RefreshValues();
            }
        }

        private async void OpenAudioOutputs()
        {
            var panel = ManagedPanel(L10n.Get("AudioOutput"));
            var rows = new List<PadRow>();
            try
            {
                var outputs = await Task.Run(AudioOutput.List);
                rows.AddRange(outputs.Select(output => new PadRow
                {
                    Label = output.Name,
                    Value = () => CurrentOutput() == output.Id ? L10n.Get("CurrentOutput") : "",
                    Invoke = () =>
                    {
                        try { AudioOutput.Select(output.Id); panel.List.RefreshValues(); }
                        catch (Exception ex) { DebugLogger.Log($"[Audio] {ex.Message}"); _host.ShowToast(L10n.Get("CouldnTSwitchAudioTrySoundSettings"), NoticeKind.Error); }
                    },
                }));
            }
            catch (Exception ex) { DebugLogger.Log($"[Audio] {ex.Message}"); }
            rows.Add(WindowsSettingsRow(L10n.Get("WindowsSoundSettings"), "ms-settings:sound"));
            panel.List.SetRows(rows);

            static string? CurrentOutput()
            {
                try { return AudioOutput.Current; }
                catch { return null; }
            }
        }

        /// <summary>
        /// The Wi-Fi page (Quick settings' and Settings → Connections'): the Wi-Fi switch, then the networks nearby, strongest
        /// first; picking one joins it (a saved or open one at once, otherwise after its password, typed with the on-screen
        /// keyboard: ConnectWiFi). Scan again scans in place.
        /// </summary>
        /// <param name="join">A network to ask the password for once the scan finds it (Quick access's Wi-Fi list sends one here).</param>
        private void OpenWiFi(string? join)
        {
            var panel = ManagedPanel(L10n.Get("WiFi"));
            _ = FillWiFiAsync(panel, join);
        }

        private async Task FillWiFiAsync(PadPanel panel, string? join = null)
        {
            int at = Math.Max(0, panel.List.Index);
            panel.List.SetRows(new[] { PadRow.Section(L10n.Get("Checking")) });
            await Connections.RefreshAsync();
            bool? on = Connections.Status.WiFi;
            var rows = new List<PadRow>();
            if (on != null) rows.Add(RadioSwitchRow(ConnectionRadio.WiFi, () => FillWiFiAsync(panel)));
            WifiNetworks? scan = null;
            if (on == false) rows.Add(PadRow.Section(L10n.Get("WiFiIsOff")));
            else
            {
                scan = await Connections.ReadNetworksAsync(scan: true);
                switch (scan.Problem)
                {
                    case WifiProblem.NoAdapter: rows.Add(PadRow.Section(L10n.Get("WindowsHasNoWiFiAdapter"))); break;
                    case WifiProblem.NoAccess: rows.Add(WindowsSettingsRow(L10n.Get("AllowWiFiScanningInLocationSettings"), "ms-settings:privacy-location")); break;
                    case WifiProblem.Failed: rows.Add(PadRow.Section(L10n.Get("CouldnTScanForNetworks"))); break;
                    default:
                        var adapter = scan.Adapter!;
                        foreach (var network in scan.Networks)
                        {
                            rows.Add(new PadRow
                            {
                                Label = network.Ssid, Detail = L10n.Format("Signal0Of5", network.SignalBars),
                                Value = () => Connections.ConnectedNetwork() == network.Ssid ? L10n.Get("Connected") : "",
                                Invoke = () => ConnectWiFi(panel, adapter, network),
                            });
                        }
                        if (scan.Networks.Count == 0) rows.Add(PadRow.Section(L10n.Get("NoNetworksFound")));
                        break;
                }
                rows.Add(new PadRow { Label = L10n.Get("ScanAgain"), Invoke = () => _ = FillWiFiAsync(panel) });
            }
            rows.Add(WindowsSettingsRow(L10n.Get("WindowsNetworkSettings"), "ms-settings:network-wifi"));
            panel.List.SetRows(rows, at);

            if (join != null && scan?.Adapter is { } joinAdapter && scan.Networks.FirstOrDefault(network => network.Ssid == join) is { } wanted)
                ConnectWiFi(panel, joinAdapter, wanted, askPassword: true);
        }

        /// <summary>
        /// Join a network from the Wi-Fi page. An open network, or one Windows has the password saved for, joins at once;
        /// otherwise (or with <paramref name="askPassword"/>, when that was found out already) a page asks for the password,
        /// typed with the on-screen keyboard.
        /// </summary>
        private void ConnectWiFi(PadPanel list, WiFiAdapter adapter, WiFiAvailableNetwork network, bool askPassword = false)
        {
            if (Connections.ConnectedNetwork() == network.Ssid) return;
            if (!askPassword)
            {
                _ = Join(null);
                return;
            }

            var password = new PasswordBox { PlaceholderText = L10n.Get("NetworkPassword"), Margin = new Thickness(12, 4, 12, 12) };
            var panel = new PadPanel(PanelSide.Full, network.Ssid, L10n.Get("WiFiPassword"), settingsRows: true) { Extra = password };
            void Submit()
            {
                if (password.Password.Length == 0) return;
                var credential = new PasswordCredential { Password = password.Password };
                password.Password = "";
                panel.Back?.Invoke();
                _ = Join(credential);
            }
            password.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter) { e.Handled = true; Submit(); }
            };
            panel.Closed += OnScreenKeyboard.Hide;
            panel.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Get("EnterPassword"), Invoke = () => { password.Focus(FocusState.Programmatic); OnScreenKeyboard.Show(); } },
                new() { Label = L10n.Get("Connect"), Invoke = Submit },
            });
            _host.OpenSettingsPage(panel, L10n.Get("WiFiPassword"));

            async Task Join(PasswordCredential? credential)
            {
                _host.ShowToast(L10n.Format("ConnectingTo0", network.Ssid), NoticeKind.Working);
                switch (await Connections.JoinAsync(adapter, network, credential))
                {
                    case WifiJoinOutcome.Joined: _host.ShowToast(L10n.Format("ConnectedTo0", network.Ssid)); break;
                    case WifiJoinOutcome.NeedsPassword:
                        _host.HideToast();
                        ConnectWiFi(list, adapter, network, askPassword: true);
                        break;
                    default:
                        _host.ShowToast(credential != null ? L10n.Get("CouldnTConnectCheckPasswordOrWindowsSettings") : L10n.Get("WiFiConnectionFailed"), NoticeKind.Error);
                        break;
                }
                list.List.RefreshValues();
            }
        }

        /// <summary>
        /// The Wi-Fi or Bluetooth switch at the top of its page: the page fills again once Windows has switched the radio
        /// (on, it lists the networks or devices; off, it says so).
        /// </summary>
        private PadRow RadioSwitchRow(ConnectionRadio kind, Func<Task> refill) => new()
        {
            Label = L10n.Get(kind == ConnectionRadio.WiFi ? "WiFi" : "Bluetooth"),
            IsOn = () => Connections.IsOn(kind) == true,
            Adjust = step => { _ = SwitchRadio(kind, refill); },
        };

        private async Task SwitchRadio(ConnectionRadio kind, Func<Task> refill)
        {
            if (!await Connections.SetAsync(kind, Connections.IsOn(kind) != true))
                _host.ShowToast(L10n.Format("CouldntChange0", L10n.Get(kind == ConnectionRadio.WiFi ? "WiFi" : "Bluetooth")), NoticeKind.Error);
            await refill();
        }

        private void OpenConnectedPads()
        {
            var panel = new PadPanel(PanelSide.Left, L10n.Get("Controllers"),
                L10n.Get("TurnYourControllerOnToReconnectUseBluetooth"), 440);
            void Refresh()
            {
                var pads = Windows.Gaming.Input.RawGameController.RawGameControllers
                    .Where(pad => Windows.Gaming.Input.Gamepad.FromGameController(pad) != null)
                    .Select(pad => new PadRow { Label = pad.DisplayName, Value = () => L10n.Get("Connected"), Enabled = false }).ToList();
                if (pads.Count == 0) pads.Add(PadRow.Section(L10n.Get("NoCompatibleControllerConnected")));
                pads.Add(new PadRow { Label = L10n.Get("Refresh"), Invoke = Refresh });
                pads.Add(new PadRow { Label = L10n.Get("PairViaBluetooth"), Invoke = OpenBluetooth });
                panel.List.SetRows(pads, Math.Max(0, panel.List.Index));
            }
            Refresh();
            _host.OpenSettingsPage(panel, L10n.Get("Controllers"));
        }

        private PadPanel ManagedPanel(string title, string? detail = null)
        {
            var panel = new PadPanel(PanelSide.Left, title, detail ?? "", 460);
            panel.List.SetRows(new[] { PadRow.Section(L10n.Get("Checking")) });
            _host.OpenSettingsPage(panel, title);
            return panel;
        }

        private PadRow WindowsSettingsRow(string label, string uri) => new()
        {
            Label = label, Detail = L10n.Format("Press0OrCtrlShiftHToReturn", MenuButtonName),
            Invoke = () => _host.OpenUri(uri),
        };
    }
}
