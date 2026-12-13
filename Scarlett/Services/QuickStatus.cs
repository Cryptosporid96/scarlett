using System;

namespace Scarlett.Services
{
    /// <summary>How the PC reaches the internet, as Quick access's status strip shows it (<see cref="QuickStatus.Link"/>).</summary>
    internal enum NetworkLink
    {
        /// <summary>No connection, or one without the internet behind it.</summary>
        Offline,
        WiFi,
        Ethernet,
        /// <summary>Online some other way (a phone's network, a USB modem).</summary>
        Other,
    }

    /// <summary>How far a connection reaches, as Windows says of its profile (<see cref="QuickStatus.LinkUnderVpn"/>).</summary>
    internal enum NetworkReach
    {
        /// <summary>Not connected.</summary>
        None,
        /// <summary>Connected, with only the local network behind it as far as Windows can tell.</summary>
        Local,
        Internet,
    }

    /// <summary>
    /// The status strip at the screen's top right while Quick access is open over a game or app (Controls.QuickStatusStrip):
    /// the network, the battery and the time. These are its choices, free of Windows calls so they can be tested; the
    /// strip reads Windows and draws them.
    /// </summary>
    internal static class QuickStatus
    {
        /// <summary>Segoe Fluent Icons: Wi-Fi at full strength, and with one, two and three bars.</summary>
        public const string WiFiGlyph = "", WiFi1Glyph = "", WiFi2Glyph = "", WiFi3Glyph = "";
        /// <summary>Segoe Fluent Icons: Ethernet, a globe (online another way), and the network offline.</summary>
        public const string EthernetGlyph = "", OtherGlyph = "", OfflineGlyph = "";

        /// <summary>The mark beside the network's icon while a VPN carries the connection, lettered as a phone's status bar has it.</summary>
        public const string VpnMark = "VPN";

        /// <summary>IANA's interface type of an Ethernet adapter (ethernetCsmacd).</summary>
        public const uint EthernetType = 6;

        /// <summary>How often the strip reads the battery and the network again while it shows.</summary>
        public const int ReadEverySeconds = 3;

        /// <summary>
        /// The link, from what Windows says of its internet connection profile: none, or one with no internet behind it
        /// (only the local network), is offline; a captive portal's limited access still counts as online, as Windows'
        /// own short checks of it come and go. Otherwise Wi-Fi, Ethernet, or another way.
        /// </summary>
        public static NetworkLink Link(bool connected, bool internet, bool wlan, bool ethernet)
        {
            if (!connected || !internet) return NetworkLink.Offline;
            if (wlan) return NetworkLink.WiFi;
            return ethernet ? NetworkLink.Ethernet : NetworkLink.Other;
        }

        /// <summary>
        /// The adapter is a tunnel, by its IANA interface type: 131 (tunnel: Windows' own IKEv2 connections), 53 (a
        /// proprietary virtual adapter: what WireGuard's, Wintun's and OpenVPN's TAP drivers install as, so Tailscale
        /// and most VPN services' apps too) or 23 (PPP: Windows' own L2TP, SSTP and PPTP connections; a PPPoE dial-up
        /// counts as one too). A VPN whose adapter says it is Ethernet isn't told apart from a cable.
        /// </summary>
        public static bool IsTunnel(uint? adapterType) => adapterType is 131 or 53 or 23;

        /// <summary>
        /// A VPN carries the connection: Windows' internet connection profile, online, is a tunnel's
        /// (<see cref="IsTunnel"/>). The link to show is then the one under it (<see cref="LinkUnderVpn"/>), with the
        /// VPN mark. A VPN that only carries some addresses leaves the internet connection profile with the Wi-Fi or
        /// the cable, and isn't marked.
        /// </summary>
        public static bool IsVpn(bool internet, uint? adapterType) => internet && IsTunnel(adapterType);

        /// <summary>
        /// The link a VPN rides on, from how far the PC's Wi-Fi and Ethernet connections reach. The one that reaches
        /// further (Windows may see no internet behind a connection whose traffic a VPN app holds back, so a local
        /// reach counts), and of two alike Ethernet, which Windows prefers itself. Neither: another way (a phone's
        /// network, mobile data).
        /// </summary>
        public static NetworkLink LinkUnderVpn(NetworkReach wifi, NetworkReach ethernet)
        {
            if (ethernet != NetworkReach.None && ethernet >= wifi) return NetworkLink.Ethernet;
            return wifi != NetworkReach.None ? NetworkLink.WiFi : NetworkLink.Other;
        }

        /// <summary>
        /// The link's icon. Wi-Fi by its signal (<paramref name="bars"/>, 0 to 5 as Windows counts them; unknown counts as
        /// full) in Windows' four steps: one bar for 0 or 1, two, three, and the full icon for 4 or 5.
        /// </summary>
        public static string NetworkGlyph(NetworkLink link, int? bars) => link switch
        {
            NetworkLink.WiFi => WiFiStep(bars) switch { 1 => WiFi1Glyph, 2 => WiFi2Glyph, 3 => WiFi3Glyph, _ => WiFiGlyph },
            NetworkLink.Ethernet => EthernetGlyph,
            NetworkLink.Other => OtherGlyph,
            _ => OfflineGlyph,
        };

        /// <summary>
        /// The Wi-Fi icon shows less than full strength: the full icon goes faintly under it, as Windows draws the bars
        /// it doesn't have.
        /// </summary>
        public static bool ShowsMissingBars(NetworkLink link, int? bars) => link == NetworkLink.WiFi && WiFiStep(bars) < 4;

        private static int WiFiStep(int? bars) => bars is int b ? Math.Clamp(b, 1, 4) : 4;

        /// <summary>
        /// The battery's charge in percent, from its full and remaining capacity (mWh); null when there is no battery to
        /// show (a desktop PC: Windows gives no capacity), so the strip leaves it out.
        /// </summary>
        public static int? BatteryPercent(int? fullCapacity, int? remainingCapacity)
        {
            if (fullCapacity is not int full || full <= 0 || remainingCapacity is not int left) return null;
            return Math.Clamp((int)Math.Round(100.0 * left / full), 0, 100);
        }

        /// <summary>
        /// The battery's icon, as Home's top bar draws it: Segoe Fluent Icons' battery in tenths, 0xEBA0 to 0xEBAA, and
        /// the charging ones 0xEBAB to 0xEBB5.
        /// </summary>
        public static string BatteryGlyph(int percent, bool charging) =>
            ((char)((charging ? 0xEBAB : 0xEBA0) + Math.Clamp(percent / 10, 0, 10))).ToString();

        /// <summary>The battery's charge as the strip writes it beside its icon.</summary>
        public static string BatteryText(int percent) => percent + "%";

        /// <summary>The time, as the menu's clock and Home's top bar write it (Settings → Home → Clock).</summary>
        public static string Clock(DateTime now, bool clock24h) => now.ToString(clock24h ? "HH:mm" : "h:mm tt");

        /// <summary>
        /// Where the performance overlay goes down the screen while the strip is up: its usual place
        /// (<paramref name="y"/>), or just under the strip, <paramref name="margin"/> below it, when it would overlap it
        /// there (the overlay in the top right corner). Physical pixels; an empty strip moves nothing.
        /// </summary>
        public static int OverlayY(int x, int y, int width, int height, int stripX, int stripY, int stripWidth, int stripHeight, int margin)
        {
            if (stripWidth <= 0 || stripHeight <= 0) return y;
            bool overlaps = x < stripX + stripWidth && x + width > stripX && y < stripY + stripHeight && y + height > stripY;
            return overlaps ? stripY + stripHeight + margin : y;
        }
    }
}
