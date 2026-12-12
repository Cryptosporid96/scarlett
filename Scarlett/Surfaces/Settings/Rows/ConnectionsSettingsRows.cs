using Microsoft.UI.Dispatching;
using Scarlett.Controls;
using Scarlett.Services;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// Settings → Wi-Fi and Bluetooth, right after Home: what Windows' quick settings would offer, which Xbox mode doesn't
    /// have. Airplane mode and Windows Settings first, then Wi-Fi (its switch, and its networks: the living room's Wi-Fi
    /// page, where a password is typed with the on-screen keyboard) and Bluetooth (its switch, then the paired devices as
    /// Windows Settings lists them, each with its kind's icon and whether it is connected, and Pair a new device: the
    /// living room's pairing page), each where the device has the radio (Connections). The paired devices are watched
    /// while the category shows (BluetoothWatch), so the list follows a device connecting, pairing or being removed; A on
    /// one offers Re-pair (LivingRoomPanels.RepairBluetoothDevice) and Remove. It also opens Settings here for Quick
    /// access's Connections tiles, with one of those pages on top (LivingRoomPanels.OpenInConnections).
    /// </summary>
    internal sealed class ConnectionsSettingsRows : SettingsRowsBase
    {
        /// <summary>How often a watch of the paired devices checks that the category still shows, to stop once it doesn't.</summary>
        private static readonly TimeSpan ShowingCheck = TimeSpan.FromSeconds(2);

        /// <summary>The living room's menus: their Wi-Fi and Bluetooth pages are this category's.</summary>
        private readonly LivingRoomPanels _livingRoom;
        /// <summary>The paired Bluetooth devices, watched while the category shows; null until it first shows.</summary>
        private BluetoothWatch? _pairedWatch;
        /// <summary>The paired devices as last listed in full: shown while a new watch has its first look.</summary>
        private IReadOnlyList<BluetoothEntry>? _paired;
        /// <summary>What the Bluetooth rows were built from (<see cref="BuiltFrom"/>): a change to it builds them again.</summary>
        private string _builtFrom = "";
        /// <summary>Stops the watch once the category no longer shows (Settings says nothing when it is left).</summary>
        private DispatcherQueueTimer? _showingCheck;

        public ConnectionsSettingsRows(SettingsRowsContext context, LivingRoomPanels livingRoom) : base(context)
        {
            _livingRoom = livingRoom;
            livingRoom.OpenInConnections = OpenInConnections;
        }

        public override void Register()
        {
            AddCategory(SettingsViewModel.ConnectionsId, rail: 50, hub: 50,
                () => new(L10n.Get("Connections"), "", Summary, Opened: () => _ = ReadAgainAsync()));
            AddRows("connections", SettingsViewModel.ConnectionsId, 0, GeneralRows);
            AddRows("connections.wifi", SettingsViewModel.ConnectionsId, 100, WifiRows);
            AddRows("connections.bluetooth", SettingsViewModel.ConnectionsId, 200, BluetoothRows);
        }

        /// <summary>Airplane mode (where there is a radio to turn off) and the Windows Settings app (connections).</summary>
        private PadRow[] GeneralRows()
        {
            var rows = new List<PadRow>();
            if (Connections.MayHave(ConnectionRadio.WiFi) || Connections.MayHave(ConnectionRadio.Bluetooth))
                rows.Add(new() { Label = L10n.Get("AirplaneMode"), Glyph = "", Detail = L10n.Get("AirplaneModeDescription"),
                    IsOn = () => Connections.Status.AirplaneMode, Adjust = _ => SwitchAirplaneMode() });
            rows.Add(new() { Label = L10n.Get("WindowsSettings"), Glyph = "", Detail = L10n.Get("WindowsSettingsDescription"),
                Invoke = () => Host.OpenUri("ms-settings:") });
            return rows.ToArray();
        }

        /// <summary>Wi-Fi's switch and its networks page, where the device has Wi-Fi (connections.wifi).</summary>
        private PadRow[] WifiRows() => !Connections.MayHave(ConnectionRadio.WiFi) ? Array.Empty<PadRow>() : new PadRow[]
        {
            PadRow.Section(L10n.Get("WiFi")),
            new() { Label = L10n.Get("WiFi"), Glyph = "", IsOn = () => Connections.IsOn(ConnectionRadio.WiFi) == true,
                Adjust = _ => SwitchRadio(ConnectionRadio.WiFi) },
            new() { Label = L10n.Get("WiFiNetworks"), Glyph = "", OpensPage = true, Detail = L10n.Get("WiFiNetworksDescription"),
                Value = WifiValue, Invoke = _livingRoom.OpenWiFiPage },
        };

        /// <summary>
        /// Bluetooth's switch, then (with Bluetooth on) the paired devices, each once, connected ones first, and Pair a new
        /// device, where the device has Bluetooth (connections.bluetooth). Bluetooth off says so in place of the list.
        /// </summary>
        private PadRow[] BluetoothRows()
        {
            bool off = Connections.IsOn(ConnectionRadio.Bluetooth) == false;
            var devices = PairedNow();
            _builtFrom = BuiltFrom(off, devices);
            if (!Connections.MayHave(ConnectionRadio.Bluetooth)) return Array.Empty<PadRow>();
            var rows = new List<PadRow>
            {
                PadRow.Section(L10n.Get("Bluetooth")),
                new() { Label = L10n.Get("Bluetooth"), Glyph = "\uE702", IsOn = () => Connections.IsOn(ConnectionRadio.Bluetooth) == true,
                    Adjust = _ => SwitchRadio(ConnectionRadio.Bluetooth) },
            };
            if (off)
            {
                rows.Add(new PadRow { Label = L10n.Get("BluetoothIsOff"), Fact = true });
                return rows.ToArray();
            }
            if (devices == null) rows.Add(new PadRow { Label = L10n.Get("Checking"), Fact = true });
            else if (devices.Count == 0) rows.Add(new PadRow { Label = L10n.Get("NoPairedDevices"), Fact = true });
            else rows.AddRange(devices.Select(DeviceRow));
            rows.Add(new PadRow { Label = L10n.Get("PairANewDevice"), Glyph = "\uE710", OpensPage = true, Invoke = _livingRoom.OpenBluetoothPage });
            return rows.ToArray();
        }

        /// <summary>A paired device: its kind's icon, its name, and whether it is connected now. A offers Re-pair and Remove.</summary>
        private PadRow DeviceRow(BluetoothEntry device) => new()
        {
            Label = device.Name, Glyph = ConnectionRules.Glyph(device.Kind), OpensPage = true,
            Value = () => IsConnected(device) ? L10n.Get("Connected") : L10n.Get("NotConnected"),
            Invoke = () => OpenDevice(device),
        };

        /// <summary>Whether the device is connected now, as the watch last heard (the row's own reading until it has).</summary>
        private bool IsConnected(BluetoothEntry device) =>
            PairedNow()?.FirstOrDefault(now => now.Id == device.Id)?.Connected ?? device.Connected;

        /// <summary>
        /// The paired devices to list: the watch's, once it has been through those Windows knows; until then the last full
        /// list, or the first time what it has so far. Null while there is nothing to go by yet.
        /// </summary>
        private IReadOnlyList<BluetoothEntry>? PairedNow()
        {
            if (_pairedWatch is not { } watch) return _paired;
            if (watch.Enumerated) return _paired = watch.Paired();
            if (_paired != null) return _paired;
            var soFar = watch.Paired();
            return soFar.Count > 0 ? soFar : null;
        }

        /// <summary>What the Bluetooth rows say, in order: rows are built again only when this changes, otherwise their values are read again.</summary>
        private static string BuiltFrom(bool off, IReadOnlyList<BluetoothEntry>? devices) =>
            off ? "off" : devices == null ? "checking" : string.Join("\n", devices.Select(device => $"{device.Id}\t{device.Name}\t{device.Kind}"));

        /// <summary>The rows follow a change: built again when what they say changed, otherwise their values read again.</summary>
        private void Follow()
        {
            if (BuiltFrom(Connections.IsOn(ConnectionRadio.Bluetooth) == false, PairedNow()) != _builtFrom) Settings.Rebuild();
            else Settings.Refresh();
        }

        /// <summary>
        /// The category shows: the paired devices are watched, unless they are already. Where Windows won't watch, they are
        /// read once instead.
        /// </summary>
        private void WatchPaired()
        {
            if (_pairedWatch is { Running: true }) return;
            if (_pairedWatch == null)
            {
                _pairedWatch = new BluetoothWatch(paired: true);
                _pairedWatch.Changed += () =>
                {
                    if (CategoryShowing()) Follow();
                    else StopWatchingPaired();
                };
            }
            if (!_pairedWatch.Start()) _ = ReadPairedOnceAsync();
            if (_showingCheck == null)
            {
                _showingCheck = DispatcherQueue.GetForCurrentThread().CreateTimer();
                // The page's teardown stops the check and the watch it ends.
                Host.Lifetime.Defer(StopWatchingPaired, "the paired devices' watch");
                _showingCheck.Interval = ShowingCheck;
                _showingCheck.Tick += (_, _) =>
                {
                    if (!CategoryShowing()) StopWatchingPaired();
                };
            }
            _showingCheck.Start();
        }

        private void StopWatchingPaired()
        {
            _showingCheck?.Stop();
            _pairedWatch?.Stop();
        }

        private async Task ReadPairedOnceAsync()
        {
            _paired = await Connections.PairedDevicesAsync();
            Follow();
        }

        /// <summary>
        /// Settings shows this category (on the hub, opened; in the rail, selected), with or without a page of its own over
        /// it (Pair a new device, a device's choices, Re-pair).
        /// </summary>
        private bool CategoryShowing() =>
            Settings.Active is { } view && view.Where() is var where && where.Id == SettingsViewModel.ConnectionsId && (where.InCategory || !view.IsHub);

        /// <summary>The paired devices changed here (one removed, forgotten or paired again): they are read afresh.</summary>
        private void PairedDevicesChanged()
        {
            _pairedWatch?.Stop();
            if (CategoryShowing()) WatchPaired();
            else Follow();
        }

        /// <summary>A paired device's choices: Re-pair (forget it and pair it again) and Remove (forget it, once confirmed).</summary>
        private void OpenDevice(BluetoothEntry device)
        {
            var page = new PadPanel(PanelSide.Left, L10n.Get("Bluetooth"), device.Name, 440, settingsRows: true);
            page.List.SetRows(new PadRow[]
            {
                new() { Label = L10n.Get("RepairDevice"), Glyph = "\uE72C", Detail = L10n.Get("RepairDeviceDescription"), Invoke = () =>
                    {
                        page.Back?.Invoke();
                        _livingRoom.RepairBluetoothDevice(device, PairedDevicesChanged);
                    } },
                new() { Label = L10n.Get("Remove"), Glyph = "\uE74D", Detail = L10n.Get("RemoveDeviceDescription"), Invoke = () =>
                    Host.Confirm(PanelSide.Left, L10n.Format("Remove0", device.Name), L10n.Get("Remove"), () =>
                    {
                        page.Back?.Invoke();
                        _ = RemoveAsync(device);
                    }) },
            });
            Host.OpenSettingsPage(page, device.Name);
        }

        private async Task RemoveAsync(BluetoothEntry device)
        {
            bool removed = await Connections.UnpairAsync(device);
            Host.ShowToast(removed ? L10n.Format("Removed0", device.Name) : L10n.Format("CouldntRemove0", device.Name), removed ? NoticeKind.Info : NoticeKind.Error);
            PairedDevicesChanged();
        }

        private static string WifiValue()
        {
            var status = Connections.Status;
            return ConnectionRules.WifiValue(status.WiFi, status.Network, L10n.Get("Off"), L10n.Get("NotConnected"), "—");
        }

        private static string BluetoothValue()
        {
            var status = Connections.Status;
            return ConnectionRules.BluetoothValue(status.Bluetooth, status.BluetoothConnected, L10n.Get("On"), L10n.Get("Off"), "—");
        }

        /// <summary>"Wi-Fi: Home · Bluetooth: On" on the hub's tile.</summary>
        private static string Summary() => L10n.Format("ConnectionsSummary01", WifiValue(), BluetoothValue());

        /// <summary>
        /// The category is shown: the paired Bluetooth devices are watched while it shows, and what the radios say is read
        /// again, and the rows follow. They are built again when that changed which radios there are (the first read, or a
        /// dongle plugged in or out) or what the Bluetooth rows say (Bluetooth turned on or off), otherwise only their values.
        /// </summary>
        private async Task ReadAgainAsync()
        {
            if (Connections.MayHave(ConnectionRadio.Bluetooth)) WatchPaired();
            bool wifi = Connections.MayHave(ConnectionRadio.WiFi), bluetooth = Connections.MayHave(ConnectionRadio.Bluetooth);
            await Connections.RefreshAsync();
            if (wifi != Connections.MayHave(ConnectionRadio.WiFi) || bluetooth != Connections.MayHave(ConnectionRadio.Bluetooth)) Settings.Rebuild();
            else Follow();
        }

        private async void SwitchRadio(ConnectionRadio kind)
        {
            if (!await Connections.SetAsync(kind, Connections.IsOn(kind) != true))
                Host.ShowToast(L10n.Format("CouldntChange0", L10n.Get(kind == ConnectionRadio.WiFi ? "WiFi" : "Bluetooth")), NoticeKind.Error);
            Follow();
        }

        private async void SwitchAirplaneMode()
        {
            if (!await Connections.SetAirplaneModeAsync(!Connections.Status.AirplaneMode))
                Host.ShowToast(L10n.Format("CouldntChange0", L10n.Get("AirplaneMode")), NoticeKind.Error);
            Follow();
        }

        /// <summary>
        /// Settings opened here, at Connections, with <paramref name="page"/> (the Wi-Fi or Bluetooth page) over it, for
        /// Quick access's tiles: B on the page goes back to Connections. With Settings open already, the page opens over
        /// what is showing there.
        /// </summary>
        private void OpenInConnections(Action page)
        {
            if (Settings.Active == null)
            {
                Settings.OpenNextAt(new SettingsView.Position(SettingsViewModel.ConnectionsId, null, InCategory: true, new Dictionary<string, string>()));
                Host.OpenSettings();
                Settings.OpenNextAt(null);
            }
            page();
        }
    }
}
