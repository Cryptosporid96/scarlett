using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;

namespace Scarlett.Controls
{
    /// <summary>
    /// The network on Home's top bar, beside the battery: Wi-Fi bars by signal strength (the bars a weak signal doesn't
    /// have show faintly under it), an Ethernet plug, or offline, as Quick access's status corner shows it
    /// (QuickStatusStrip.NetworkNow, QuickStatus), and after it a small "VPN" while a VPN carries the connection. It
    /// reads the network while it is on screen: at once when Windows says it changed, and every few seconds for the
    /// Wi-Fi signal, which Windows doesn't announce. Hidden until it has been read, and when it can't be.
    /// </summary>
    public sealed class NetworkIndicator : StackPanel
    {
        private readonly FontIcon _missing, _icon;
        private readonly FrameworkElement _vpn;
        private DispatcherQueueTimer? _timer;
        private bool _watching, _reading;

        public NetworkIndicator()
        {
            _missing = new FontIcon { FontSize = TypeRamp.Subtitle, Foreground = Palette.Paint(Palette.LightAt(Scarlett.Theming.Opacity.Strong)), Glyph = QuickStatus.WiFiGlyph };
            _icon = new FontIcon { FontSize = TypeRamp.Subtitle };
            _vpn = VpnMark();
            Orientation = Orientation.Horizontal;
            Children.Add(new Grid { Children = { _missing, _icon } });
            Children.Add(_vpn);
            VerticalAlignment = VerticalAlignment.Center;
            Visibility = Visibility.Collapsed;
            Loaded += (_, _) => Start();
            Unloaded += (_, _) => Stop();
        }

        private void Start()
        {
            if (_timer == null)
            {
                _timer = DispatcherQueue.CreateTimer();
                _timer.Interval = TimeSpan.FromSeconds(QuickStatus.ReadEverySeconds);
                _timer.Tick += (_, _) => Read();
            }
            _timer.Start();
            if (!_watching)
            {
                NetworkInformation.NetworkStatusChanged += OnNetworkStatusChanged;
                _watching = true;
            }
            Read();
        }

        private void Stop()
        {
            _timer?.Stop();
            if (!_watching) return;
            NetworkInformation.NetworkStatusChanged -= OnNetworkStatusChanged;
            _watching = false;
        }

        // Raised on a thread of Windows' own.
        private void OnNetworkStatusChanged(object sender) => DispatcherQueue.TryEnqueue(Read);

        /// <summary>The network, read off the UI thread (Windows can take a moment to answer), shown once read.</summary>
        private void Read()
        {
            if (_reading) return;
            _reading = true;
            var ui = DispatcherQueue;
            _ = Task.Run(() =>
            {
                var network = QuickStatusStrip.NetworkNow();
                ui.TryEnqueue(() =>
                {
                    _reading = false;
                    Show(network);
                });
            });
        }

        /// <summary>
        /// The mark after the network's icon while a VPN carries the connection: "VPN" in small letters in an outlined
        /// box about as tall as the icons' ink, as a phone's status bar shows it. Collapsed until it is shown.
        /// </summary>
        internal static FrameworkElement VpnMark()
        {
            var ink = Palette.Paint(Palette.Text);
            return new Border
            {
                BorderBrush = ink, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(Shape.RadiusSmall / 2),
                Padding = new Thickness(3, 0, 3, 1), Margin = new Thickness(6, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
                Child = new TextBlock { Text = QuickStatus.VpnMark, FontSize = TypeRamp.Caption - 2, FontWeight = TypeRamp.Bold, Foreground = ink },
            };
        }

        /// <summary>What a screen reader calls the network: the link, and that a VPN is on.</summary>
        internal static string Name(NetworkLink link, bool vpn)
        {
            string name = L10n.Get(link switch
            {
                NetworkLink.Offline => "Offline",
                NetworkLink.WiFi => "WiFi",
                _ => "Connected",
            });
            return vpn ? L10n.Format("NetworkWithVpn", name) : name;
        }

        private void Show((NetworkLink Link, int? Bars, bool Vpn)? network)
        {
            if (network is not { } read)
            {
                Visibility = Visibility.Collapsed;
                return;
            }
            var (link, bars, vpn) = read;
            _icon.Glyph = QuickStatus.NetworkGlyph(link, bars);
            _missing.Visibility = QuickStatus.ShowsMissingBars(link, bars) ? Visibility.Visible : Visibility.Collapsed;
            _vpn.Visibility = vpn ? Visibility.Visible : Visibility.Collapsed;
            AutomationProperties.SetName(this, Name(link, vpn));
            Visibility = Visibility.Visible;
        }
    }
}
