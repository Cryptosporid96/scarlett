using Scarlett.Models;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Threading;

namespace Scarlett.Services
{
    /// <summary>
    /// The performance overlay: a click-through, always-on-top layered window drawn over games.
    /// Styles: minimal, row, compact, full (set from the Command Center widget). Hidden while Scarlett itself is in front.
    /// Runs on its own thread with a Win32 message loop; checks four times a second, and repaints only when what the
    /// pill shows has changed — a layered window keeps its surface, so an unchanged tick costs nothing on screen.
    /// </summary>
    public static class OverlayService
    {
        /// <summary>Windows says the screen went on (true) or off (false); not for a dimmed screen. For whoever else wants to know.</summary>
        internal static event Action<bool>? DisplayChanged;

        private static Thread? _thread;
        private static IntPtr _hwnd;
        private static WndProc? _proc; // kept alive for the window class
        private static bool _shown;
        private static bool _hiddenFromCapture;

        private const int WM_TIMER = 0x0113, WM_APP_REDRAW = 0x8001, WM_APP_DISPLAY = 0x8002;
        // The screen notices' registration, what the last notice said, and whether the next one answers AskDisplayState.
        // The window's thread only.
        private static IntPtr _displayNotice;
        private static bool? _displayOn;
        private static bool _displayAsked;

        /// <summary>The styles, in the order the Command Center tile steps through them.</summary>
        // The second field is a resource key: read through Label() at display time, never in the initialiser.
        public static readonly (string Id, string Key)[] Styles = { ("off", "Off"), ("minimal", "Minimal"), ("row", "OverlayRow"), ("compact", "Compact"), ("full", "Full") };
        public static readonly (string Id, string Key)[] Positions = { ("top-left", "TopLeft"), ("top", "Top"), ("top-right", "TopRight"), ("bottom-left", "BottomLeft"), ("bottom-right", "BottomRight") };
        public static readonly (string Id, string Key)[] Sizes = { ("S", "Small"), ("M", "Medium"), ("L", "Large") };
        /// <summary>
        /// Everything an overlay can show. "temp" adds temperatures to CPU and GPU, "clock" the CPU's clock speed;
        /// "frametime" is a graph (FrameTimeGraph), drawn by Compact and Full only (<see cref="ItemOffered"/>). Items
        /// added after a player's Full list was first saved are put in it once (OverlayItemRules.AddedToFull).
        /// </summary>
        public static readonly (string Id, string Key)[] Catalog =
        {
            ("fps", "Fps"), (FrameTimeGraph.ItemId, "FrameTimeGraph"), ("framelimit", "FrameRateLimit"), ("preset", "GamePreset"),
            ("cpu", "Cpu"), ("gpu", "Gpu"), ("temp", "Temperatures"), ("clock", "OverlayClockSpeed"),
            ("power", "OverlayPowerLimit"), ("apu", "ApuPower"), ("draw", "TotalDraw"),
            ("ram", "Ram"), ("vram", "VideoMemory"), ("bat", "Battery"), ("fan", "Fan"), ("frozen", "OverlayFrozenGames"),
        };

        public static string Label(this (string Id, string Key)[] list, string id)
        {
            var hit = list.FirstOrDefault(x => x.Id == id);
            string text = string.IsNullOrEmpty(hit.Key) ? "" : L10n.Get(hit.Key);
            return text.Length > 0 ? text : id;
        }

        /// <summary>What a style shows, in catalog order. First use seeds every style (row and compact from the older single list).</summary>
        public static List<string> ItemsFor(string style)
        {
            var d = SettingsStore.Data;
            if (d.OverlayStyleItems.Count == 0)
            {
                d.OverlayStyleItems["minimal"] = new() { "fps" };
                d.OverlayStyleItems["row"] = new(d.OverlayItems);
                d.OverlayStyleItems["compact"] = new(d.OverlayItems);
                // Everything but the frame time graph, which is off until chosen.
                d.OverlayStyleItems["full"] = Catalog.Select(c => c.Id).Where(id => id != FrameTimeGraph.ItemId).ToList();
            }
            if (!d.OverlayStyleItems.TryGetValue(style, out var items)) d.OverlayStyleItems[style] = items = new() { "fps" };
            return items;
        }

        /// <summary>
        /// Whether a style can show an item: the frame time graph needs Compact's or Full's room, and is on the
        /// Experimental channel only (ExperimentalFeature.FrameTimeOverlay). On Stable it is neither offered nor drawn,
        /// but stays in a style's saved items (it is kept in <see cref="Catalog"/> so <see cref="Toggle"/> keeps it).
        /// </summary>
        public static bool ItemOffered(string style, string item) => item != FrameTimeGraph.ItemId
            || (ExperimentalFeatures.IsOn(ExperimentalFeature.FrameTimeOverlay) && FrameTimeGraph.DrawnIn(style));

        /// <summary>Whether the frame time graph is drawn in this style now.</summary>
        private static bool GraphIn(string style) => ItemOffered(style, FrameTimeGraph.ItemId) && ItemsFor(style).Contains(FrameTimeGraph.ItemId);

        /// <summary>Show or hide one item in a style (kept in catalog order).</summary>
        public static void Toggle(string style, string item)
        {
            var items = new List<string>(ItemsFor(style)); // a new list: the overlay thread may be drawing the old one
            if (!items.Remove(item)) items.Add(item);
            SettingsStore.Data.OverlayStyleItems[style] = Catalog.Select(c => c.Id).Where(items.Contains).ToList();
            SettingsStore.Save();
            Changed();
        }

        public static void Start()
        {
            if (_thread != null) return;
            if (!SettingsStore.Data.OverlayFpsAdded)
            {
                if (!SettingsStore.Data.OverlayItems.Contains("fps")) SettingsStore.Data.OverlayItems.Insert(0, "fps");
                SettingsStore.Data.OverlayFpsAdded = true;
                SettingsStore.Save();
            }
            // Full shows everything: the items added since a player's Full list was saved are put in it, once (taken
            // out again later, they stay out). A list not saved yet is seeded with the whole catalogue anyway.
            if (!SettingsStore.Data.OverlayFullItemsAdded)
            {
                var d = SettingsStore.Data;
                if (d.OverlayStyleItems.TryGetValue("full", out var full))
                    d.OverlayStyleItems["full"] = OverlayItemRules.WithAdded(full, OverlayItemRules.AddedToFull, Catalog.Select(c => c.Id).ToList());
                d.OverlayFullItemsAdded = true;
                SettingsStore.Save();
            }
            // The theme's values as they are now (a theme's start-up values are in place by now), and again whenever the
            // accent family or the highlight changes: the paint only reads them.
            _look = new Look();
            Palette.Changed += () => _look = new Look();
            _thread = new Thread(Run) { IsBackground = true, Name = "Scarlett overlay" };
            _thread.SetApartmentState(ApartmentState.STA);
            _thread.Start();
        }

        private static volatile bool _hiddenForMenu;

        /// <summary>The overlay is on screen now (read on any thread; it changes on the overlay's own).</summary>
        public static bool Showing => _shown;

        /// <summary>The in-game menu is drawn over the game, which stays in front: step aside while it asks.</summary>
        public static void HideForMenu(bool hide)
        {
            if (_hiddenForMenu == hide) return;
            _hiddenForMenu = hide;
            Changed();
        }

        private static volatile int _sidebarWidth;

        /// <summary>
        /// The quick menu's sidebar covers the left <paramref name="pixels"/> of the screen (0: it closed). The overlay
        /// stays up beside it: one that would sit under it moves just right of it until it closes.
        /// </summary>
        public static void SetSidebarInset(int pixels)
        {
            pixels = Math.Max(0, pixels);
            if (_sidebarWidth == pixels) return;
            _sidebarWidth = pixels;
            Changed();
        }

        // Where Quick access's status strip is on screen (physical pixels), while it is up; null otherwise. One object,
        // swapped whole, so the overlay's thread never reads half of an old place.
        private sealed record StripPlace(int X, int Y, int Width, int Height);
        private static volatile StripPlace? _statusStrip;

        /// <summary>
        /// Quick access's status strip is at this place on screen (physical pixels; a zero size: it has gone). The overlay
        /// stays up beside it: one that would sit under it (in the top right corner) moves just below it until it goes.
        /// </summary>
        public static void SetStatusStrip(int x, int y, int width, int height)
        {
            var place = width > 0 && height > 0 ? new StripPlace(x, y, width, height) : null;
            if (place == _statusStrip) return;
            _statusStrip = place;
            Changed();
        }

        /// <summary>Settings changed: redraw now instead of on the next tick.</summary>
        public static void Changed()
        {
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_REDRAW, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>
        /// Ask Windows whether the screen is on right now. The answer comes like any screen notice, and is only
        /// passed on when it differs from the last one: for a wake whose notice may not have come (the sleep flow,
        /// after a hibernate). Any thread.
        /// </summary>
        public static void AskDisplayState()
        {
            if (_hwnd != IntPtr.Zero) PostMessage(_hwnd, WM_APP_DISPLAY, IntPtr.Zero, IntPtr.Zero);
        }

        /// <summary>The overlay's own window (zero until it is up): a plain top-level window on the overlay's thread.</summary>
        internal static IntPtr Window => _hwnd;

        private static void RegisterForDisplayNotices()
        {
            if (_displayNotice != IntPtr.Zero) UnregisterPowerSettingNotification(_displayNotice);
            var guid = ConsoleDisplayState;
            _displayNotice = RegisterPowerSettingNotification(_hwnd, ref guid, 0 /*DEVICE_NOTIFY_WINDOW_HANDLE*/);
        }

        private static void Run()
        {
            try
            {
                _proc = (h, msg, w, l) =>
                {
                    if (msg == WM_TIMER) { Tick(); return IntPtr.Zero; }
                    if (msg == WM_APP_REDRAW) { Tick(force: true); return IntPtr.Zero; }
                    if (msg == WM_APP_DISPLAY)
                    {
                        // Registering again makes Windows say the current state straight away.
                        _displayAsked = true;
                        RegisterForDisplayNotices();
                        return IntPtr.Zero;
                    }
                    if (msg == 0x0219 /*WM_DEVICECHANGE*/ && w == (IntPtr)0x0007 /*DBT_DEVNODES_CHANGED*/)
                    {
                        QuickResume.OnDevicesChanged();
                        // Through the hold, so nothing is switched on behind another controller. Returns at once.
                        try { Devices.Handheld.Current.ControllerPower?.DevicesChanged(); }
                        catch (Exception ex) { DebugLogger.Log($"[Controller] devices changed handler failed: {ex.Message}"); }
                        // A gamepad Windows switched off after Scarlett switched it on (a refused switch-off). Returns at once.
                        GamepadRestart.CheckLeftOff("devices changed");
                        return (IntPtr)1;
                    }
                    if (msg == 0x0218 /*WM_POWERBROADCAST*/ && w == (IntPtr)0x0012 /*PBT_APMRESUMEAUTOMATIC*/)
                    {
                        QuickResume.OnSystemWake();
                        ExternalControllerSwitch.OnSystemWake();
                        GamepadRestart.WatchLeftOff("after a wake", TimeSpan.FromSeconds(20));
                        // The chip may have been powered down while asleep; a few seconds for it to come back first.
                        AllyLighting.Reapply("wake", 3000);
                        // And again once the controller is really back, which can take longer (an Ally's: AllyControllerReturn).
                        try { Devices.Handheld.Current.ControllerPower?.Woke(); }
                        catch (Exception ex) { DebugLogger.Log($"[Controller] wake handler failed: {ex.Message}"); }
                        return (IntPtr)1;
                    }
                    if (msg == 0x0218 /*WM_POWERBROADCAST*/ && w == (IntPtr)0x8013 /*PBT_POWERSETTINGCHANGE*/ && l != IntPtr.Zero)
                    {
                        var setting = Marshal.PtrToStructure<POWERBROADCAST_SETTING>(l);
                        bool asked = setting.PowerSetting == ConsoleDisplayState && _displayAsked;
                        if (asked) _displayAsked = false;
                        // The answer to AskDisplayState only matters when it is news: a notice that never came.
                        if (asked && setting.Data != 2 && _displayOn == (setting.Data == 1)) return (IntPtr)1;
                        if (setting.PowerSetting == ConsoleDisplayState && setting.Data != 2 /*dimmed*/)
                        {
                            _displayOn = setting.Data == 1;
                            if (asked) DebugLogger.Log("[Power] the screen's state changed without a notice");
                            DebugLogger.Log($"[Power] screen {(setting.Data == 1 ? "on" : "off")}{(Sleep.PanelOff.IgnoringDisplayNotices ? " (during a display switch)" : "")}");
                            QuickResume.OnDisplay(setting.Data == 1);
                            Sleep.SleepCoordinator.OnDisplay(setting.Data == 1);
                            Sleep.IdleSleep.OnDisplay(setting.Data == 1);
                            ExternalControllerSwitch.OnDisplay(setting.Data == 1);
                            if (!Sleep.PanelOff.IgnoringDisplayNotices) Sleep.Hibernation.OnDisplay(setting.Data == 1);
                            try { DisplayChanged?.Invoke(setting.Data == 1); }
                            catch (Exception ex) { DebugLogger.Log($"[Power] screen {(setting.Data == 1 ? "on" : "off")}: not handled: {ex.Message}"); }
                        }
                        return (IntPtr)1;
                    }
                    return DefWindowProc(h, msg, w, l);
                };
                var wc = new WNDCLASSEX
                {
                    cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
                    lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_proc),
                    hInstance = GetModuleHandle(null),
                    lpszClassName = "ScarlettOverlay",
                };
                RegisterClassEx(ref wc);
                const uint WS_POPUP = 0x80000000;
                const uint EX = 0x00080000 /*LAYERED*/ | 0x00000020 /*TRANSPARENT*/ | 0x00000008 /*TOPMOST*/ | 0x00000080 /*TOOLWINDOW*/ | 0x08000000 /*NOACTIVATE*/;
                _hwnd = CreateWindowEx(EX, "ScarlettOverlay", "Scarlett overlay", WS_POPUP, 0, 0, 1, 1, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);
                if (_hwnd == IntPtr.Zero) { DebugLogger.Log("[Overlay] window creation failed: " + Marshal.GetLastWin32Error()); return; }
                SetTimer(_hwnd, (IntPtr)1, 250 /*four times a second; unchanged ticks skip the repaint*/, IntPtr.Zero);
                RegisterForDisplayNotices();
                DebugLogger.Log("[Overlay] ready");
                while (GetMessage(out var m, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                }
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Overlay] stopped: " + ex.Message);
            }
        }

        // What the pill was last drawn from (see ContentKey); null until the first draw.
        private static string? _lastKey;

        private static void Tick(bool force = false)
        {
            try
            {
                var d = SettingsStore.Data;
                // Held on a safe start (SafeStart): no pill and no frame counter. The window and its thread stay, as they
                // carry the screen, wake and device notices that Quick Resume and sleep need.
                bool on = !SafeStart.Active && d.OverlayStyle is "minimal" or "row" or "compact" or "full";
                bool counting = on && (ItemsFor(d.OverlayStyle).Contains("fps") || GraphIn(d.OverlayStyle));
                FpsService.Ensure(counting);
                // Whether the frame rate limit acts on the game, from the frames already counted (nothing new read).
                Power.FrameLimitCheck.Look(counting);
                // Scarlett's frame limiter, only while on and waiting for a game's first frames or its library's report.
                FrameLimiter.GameLimiter.Look();
                // Not over a sleep screen: a click or touch on it takes Scarlett out of the foreground, and the overlay then
                // lit up download mode's dark screen (a Legion Go 2, where the dark screen is all that turns the panel off).
                bool want = on && !_hiddenForMenu && !ScarlettInFront() && !Sleep.SleepCoordinator.Active;
                if (!want)
                {
                    if (_shown) { ShowWindow(_hwnd, 0 /*SW_HIDE*/); _shown = false; }
                    return;
                }
                var m = CommandCenterBridge.Metrics.Latest();
                var x = OverlayExtras.Read(ItemsFor(d.OverlayStyle), d.OverlayStyle == "full");
                // The pill changes only when what it says does. A tick with nothing new in it leaves the last bitmap up:
                // a layered window keeps its surface until the next UpdateLayeredWindow, so skipping the draw is free.
                // Forced after a setting (or the sidebar, or the strip) moves — see Changed.
                string key = ContentKey(d, m, x);
                if (force || !_shown || key != _lastKey)
                {
                    _lastKey = key;
                    using var bmp = Render(d, m, x);
                    Present(bmp, d.OverlayPos);
                    if (!_shown) { ShowWindow(_hwnd, 4 /*SW_SHOWNOACTIVATE*/); _shown = true; }
                }
                // Lossless Scaling captures the screen over the game and draws it again, scaled, on top: keep the overlay
                // out of that capture while it runs (it stays above Lossless Scaling's output, so it is still seen).
                bool hide = LosslessScaling.Installed && LosslessScaling.Running;
                if (hide != _hiddenFromCapture)
                {
                    bool done = SetWindowDisplayAffinity(_hwnd, hide ? 0x11u /*WDA_EXCLUDEFROMCAPTURE*/ : 0u /*WDA_NONE*/);
                    _hiddenFromCapture = hide;
                    DebugLogger.Log($"[Overlay] {(hide ? "kept out of" : "back in")} screen capture (Lossless Scaling {(hide ? "running" : "closed")}){(done ? "" : ": failed " + Marshal.GetLastWin32Error())}");
                }
                // Games can be topmost too; stay above them.
                SetWindowPos(_hwnd, new IntPtr(-1) /*HWND_TOPMOST*/, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /*NOSIZE|NOMOVE|NOACTIVATE*/);
            }
            catch (Exception ex)
            {
                DebugLogger.Log("[Overlay] draw failed: " + ex.Message);
            }
        }

        // The quick menu's sidebar is Scarlett's, but the game beside it is what the player watches: seen through.
        private static bool ScarlettInFront()
        {
            var fg = GameSession.PlayerForeground;
            if (fg == IntPtr.Zero) return false;
            GetWindowThreadProcessId(fg, out uint pid);
            return pid == (uint)Environment.ProcessId;
        }

        // ── What the pill says ──────────────────────────────────────────

        /// <summary>
        /// Everything the pill is drawn from, as one string: style, size and place, which items are shown, the theme's
        /// colours, the DPI, the metrics, and the frame rate (with Lossless Scaling's rate and multiplier). A tick
        /// whose key equals the last one's has nothing new to say and skips the repaint (see <see cref="Tick"/>);
        /// it reads the same sources <see cref="Render"/> does, so nothing drawn can drift out of it.
        /// </summary>
        private static string ContentKey(ScarlettSettingsData d, JsonObject m, OverlayExtras.Snapshot x)
        {
            var look = _look;
            var f = FpsService.Current();
            return string.Join(';',
                d.OverlayStyle, d.OverlaySize, d.OverlayPos,
                string.Join(",", ItemsFor(d.OverlayStyle)),
                GetDpiForSystem().ToString(),
                look.Accent.ToArgb().ToString(), look.Text.ToArgb().ToString(), look.Pill.ToArgb().ToString(),
                look.Dim.ToArgb().ToString(), look.Callout.ToArgb().ToString(),
                LosslessScaling.FrameGenNow.ToString(),
                m.ToJsonString(),
                x.ToString(),
                f is { } fr ? FpsText(fr) + "/" + fr.Low + "/" + fr.FrameMs.ToString("0.0") + "/" + fr.App : "-",
                GraphIn(d.OverlayStyle) ? FrameTimeGraph.Stamp(FpsService.CurrentFrameTimes()) : "");
        }

        // ── Content ─────────────────────────────────────────────────────

        /// <summary>
        /// The theme's values the HUD draws with (docs/layout-renderer.md, "The overlay and the widget"): the accent (the
        /// frame rate and battery), text, the shade of the pill behind it and its corners, the dim labels (overlayLight)
        /// and the callout (power). Made on Scarlett's UI thread when they change and swapped in whole; a paint reads the
        /// one in place once. The metric colours (<see cref="Palette.Hud"/>) are data colours and stay Scarlett's.
        /// </summary>
        private sealed class Look
        {
            public readonly Color Accent = GdiPalette.From(Palette.Accent), Text = GdiPalette.From(Palette.Text),
                Pill = GdiPalette.From(Palette.Shade, Opacity.Pill), Dim = GdiPalette.From(Palette.OverlayLight, Opacity.Text),
                Callout = GdiPalette.From(Palette.Callout);
            public readonly float Radius = (float)Shape.RadiusMedium;
        }

        private static volatile Look _look = new();

        // The frame time graph's painter: drawn on the overlay's thread only, its buffers kept between draws.
        private static readonly FrameTimeGraphPainter Graph = new();

        private static readonly Color Blue = GdiPalette.From(Palette.Hud.Blue), Pink = GdiPalette.From(Palette.Hud.Pink),
            Orange = GdiPalette.From(Palette.Hud.Orange), Purple = GdiPalette.From(Palette.Hud.Purple), Slate = GdiPalette.From(Palette.Hud.Slate);

        private static string? Num(JsonObject m, string key, string format, string unit) =>
            m[key] is JsonValue v && v.TryGetValue<double>(out var d) ? d.ToString(format) + unit : null;

        /// <summary>The whole device's draw: "14.2 W", "≈14.2 W" where it is an estimate (APU + rest of the device, DeviceDraw).</summary>
        private static string? DrawShown(JsonObject m, string unit) =>
            m["draw"] is JsonValue v && v.TryGetValue<double>(out var d)
                ? Power.PowerService.DrawNumber(d, m["drawEst"] is JsonValue e && e.TryGetValue<bool>(out var est) && est) + unit
                : null;

        private static string Battery(JsonObject m)
        {
            if (m["bat"] is not JsonValue b || !b.TryGetValue<int>(out var bat)) return "—";
            if (m["charging"] is JsonValue c && c.TryGetValue<bool>(out var ch) && ch) return bat + "% ⚡";
            if (m["leftMin"] is JsonValue l && l.TryGetValue<int>(out var left)) return $"{bat}% {left / 60}h{left % 60:00}";
            return bat + "%";
        }

        /// <summary>
        /// The frame rate Lossless Scaling puts on screen, while Scarlett has its frame generation on for the game: measured
        /// from its own presents; until those are seen, the game's rate times the multiplier, marked "~" as an estimate.
        /// Null otherwise, so without Lossless Scaling's frame generation the counter shows the game alone, as always.
        /// </summary>
        private static string? LosslessRate(int gameFps)
        {
            int x = LosslessScaling.FrameGenNow;
            if (x == 0) return null;
            return FpsService.LosslessFps() is int shown ? shown.ToString() : "~" + gameFps * x;
        }

        /// <summary>The game's frame rate, then Lossless Scaling's after a slash when it generates frames ("60/120").</summary>
        private static string FpsText((int Fps, int Low, double FrameMs, string App) f) =>
            LosslessRate(f.Fps) is string shown ? $"{f.Fps}/{shown}" : f.Fps.ToString();

        /// <summary>A time in minutes as Scarlett's power tile says it: "3 h 05", "40 min".</summary>
        private static string HoursText(int minutes)
        {
            var (h, min) = OverlayItemRules.HoursMinutes(minutes);
            return h > 0 ? L10n.Format("PowerWayHours01", h, min.ToString("00")) : L10n.Format("PowerWayMinutes0", min);
        }

        private static string GhzText(double ghz) => ghz.ToString("0.0") + " GHz";

        /// <summary>"60 FPS", "Off", or null while the limit isn't known.</summary>
        private static string? FrameLimitText(int? fps) => fps is not int f ? null : f > 0 ? f + " FPS" : L10n.Get("Off");

        /// <summary>Video memory in use, with what the graphics has when <paramref name="total"/> ("3.1 / 4 GB"); null without a reading.</summary>
        private static string? VramText(OverlayExtras.Snapshot x, bool total) =>
            x.VramGb is not double used ? null
            : total && x.VramTotalGb is double all ? $"{used:0.0} / {all:0.#} GB" : $"{used:0.0} GB";

        /// <summary>The limit in force with the way's target, on one line for Row and Compact: "13 W → 45 FPS", "13 W → 3 h 05".</summary>
        private static string? PowerShort(OverlayExtras.PowerLine? p)
        {
            if (p == null) return null;
            string watts = p.Applied > 0 ? p.Applied + " W" : "—";
            // The arrow: a target, not a reading.
            if (p.Target is int fps) return watts + " → " + fps + " FPS";
            if (p.Left is int left) return watts + " → " + HoursText(left);
            return watts;
        }

        /// <summary>The line under the limit in Full, or null (OverlayItemRules.Status).</summary>
        private static string? PowerStatusText(OverlayExtras.PowerLine? p) => p?.Status switch
        {
            OverlayItemRules.PowerStatus.CantReach => L10n.Format("OverlayCantReach0Gives1", p.Target ?? 0, p.Reach ?? 0),
            OverlayItemRules.PowerStatus.NoFrames => L10n.Get("OverlayNoFramesLimitHeld"),
            OverlayItemRules.PowerStatus.CantLast => L10n.Format("OverlayCantLast0W", p.Applied > 0 ? p.Applied : p.Floor),
            _ => null,
        };

        /// <summary>(label, value, colour) for each chosen item, in catalog order.</summary>
        private static List<(string L, string V, Color C)> Items(List<string> chosen, JsonObject m, Look look, OverlayExtras.Snapshot x)
        {
            bool temps = chosen.Contains("temp"), clock = chosen.Contains("clock");
            string Load(string load, string temp, double? ghz = null) =>
                (Num(m, load, "0", "%") ?? "—") + (temps && Num(m, temp, "0", "°") is string t ? " " + t : "") + (ghz is double g ? " " + GhzText(g) : "");
            var list = new List<(string, string, Color)>();
            foreach (var id in chosen)
            {
                switch (id)
                {
                    case "fps": list.Add(("FPS", FpsService.Current() is { } f ? FpsText(f) : "—", look.Accent)); break;
                    case "framelimit": list.Add(("CAP", FrameLimitText(x.FrameLimit) ?? "—", look.Accent)); break;
                    case "preset": list.Add(("PRESET", x.Preset is bool on ? L10n.Get(on ? "On" : "Off") : "—", look.Accent)); break;
                    case "cpu": list.Add(("CPU", Load("cpu", "cpuT", clock ? x.CpuGhz : null), Blue)); break;
                    case "power": list.Add(("TDP", PowerShort(x.Power) ?? "—", look.Callout)); break;
                    case "vram": list.Add(("VRAM", VramText(x, total: false) ?? "—", Purple)); break;
                    // Only while Quick Resume holds a game frozen.
                    case "frozen": if (x.Frozen > 0) list.Add(("FROZEN", x.Frozen.ToString(), Slate)); break;
                    case "gpu": list.Add(("GPU", Load("gpu", "gpuT"), Pink)); break;
                    case "apu": list.Add(("APU", Num(m, "apu", "0.0", " W") ?? "—", look.Callout)); break;
                    case "draw": list.Add(("TOTAL", DrawShown(m, " W") ?? "—", Orange)); break;
                    case "ram": list.Add(("RAM", Num(m, "ram", "0.0", " GB") ?? "—", Purple)); break;
                    case "bat": list.Add(("BAT", Battery(m), look.Accent)); break;
                    case "fan": list.Add(("FAN", Num(m, "fan", "0", "") ?? "—", Slate)); break;
                }
            }
            return list;
        }

        private static Bitmap Render(ScarlettSettingsData d, JsonObject m, OverlayExtras.Snapshot extra)
        {
            float scale = GetDpiForSystem() / 96f * (d.OverlaySize == "S" ? 0.85f : d.OverlaySize == "L" ? 1.25f : 1f);
            var look = _look;
            using var label = new Font(TypeRamp.GdiFamily, 9.5f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var value = new Font(TypeRamp.GdiFamilySemibold, 12.5f * scale, FontStyle.Regular, GraphicsUnit.Pixel);
            using var big = new Font(TypeRamp.GdiFamily, 26f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
            using var probe = new Bitmap(1, 1);
            using var pg = Graphics.FromImage(probe);
            SizeF Measure(string s, Font f) => pg.MeasureString(s, f, PointF.Empty, StringFormat.GenericTypographic);

            float pad = 8 * scale, gap = 14 * scale, row = 18 * scale;
            var chosen = ItemsFor(d.OverlayStyle);
            // The frame time graph (Compact and Full only), with the game's last two seconds of frames; none to draw
            // until at least two are counted.
            var times = GraphIn(d.OverlayStyle) ? FpsService.CurrentFrameTimes() : null;
            bool graph = times is { Count: >= 2 };
            void DrawGraph(Graphics g, RectangleF area) =>
                Graph.Draw(g, area, times!, label, look.Accent, look.Dim, scale, "FRAME TIME");
            var draws = new List<Action<Graphics>>();
            float w, h;

            switch (d.OverlayStyle)
            {
                case "minimal":
                {
                    // Just the values, in each item's colour; FPS as "60 FPS".
                    var parts = new List<(string T, Font F, Color C, float Dy)>();
                    foreach (var (l, v, c) in Items(chosen, m, look, extra))
                    {
                        if (l == "FPS")
                        {
                            if (FpsService.Current() is not { } fr) continue;
                            parts.Add(((parts.Count > 0 ? "   " : "") + FpsText(fr), value, look.Accent, 0));
                            parts.Add((" FPS", label, look.Dim, 3.5f * scale));
                        }
                        else parts.Add(((parts.Count > 0 ? "   " : "") + v, value, c, 0));
                    }
                    if (parts.Count == 0)
                    {
                        // Only FPS chosen and nothing to count yet: show power, APU / total.
                        parts.Add((Num(m, "apu", "0.0", "") ?? "—", value, look.Callout, 0));
                        parts.Add((" / " + (DrawShown(m, " W") ?? "—"), value, look.Text, 0));
                    }
                    var placed = new List<(string T, Font F, Color C, float Dy, float X)>();
                    float x = pad;
                    foreach (var p in parts) { placed.Add((p.T, p.F, p.C, p.Dy, x)); x += Measure(p.T, p.F).Width; }
                    w = x + pad; h = pad * 2 + Measure("0", value).Height;
                    draws.Add(g => { foreach (var p in placed) Text(g, p.T, p.F, p.C, p.X, pad + p.Dy); });
                    break;
                }
                case "row":
                {
                    var items = Items(chosen, m, look, extra);
                    float x = pad;
                    var layout = new List<(string L, string V, Color C, float X, float LW)>();
                    foreach (var (l, v, c) in items)
                    {
                        float lw = Measure(l, label).Width + 5 * scale;
                        layout.Add((l, v, c, x, lw));
                        x += lw + Measure(v, value).Width + gap;
                    }
                    w = Math.Max(x - gap + pad, 40 * scale); h = pad * 2 + row;
                    draws.Add(g =>
                    {
                        foreach (var it in layout)
                        {
                            Text(g, it.L, label, it.C, it.X, pad + 3.5f * scale);
                            Text(g, it.V, value, look.Text, it.X + it.LW, pad);
                        }
                    });
                    break;
                }
                case "compact":
                {
                    var items = Items(chosen, m, look, extra);
                    float lw = items.Count == 0 ? 0 : items.Max(i => Measure(i.L, label).Width) + 12 * scale;
                    float vw = items.Count == 0 ? 0 : items.Max(i => Measure(i.V, value).Width);
                    float graphH = 38 * scale;
                    float listH = (graph && items.Count == 0 ? 0 : Math.Max(1, items.Count)) * row;
                    w = Math.Max(pad * 2 + lw + vw, (graph ? 140 : 40) * scale);
                    h = pad * 2 + listH + (graph ? (listH > 0 ? 4 * scale : 0) + graphH : 0);
                    float cw = w;
                    draws.Add(g =>
                    {
                        for (int i = 0; i < items.Count; i++)
                        {
                            Text(g, items[i].L, label, items[i].C, pad, pad + i * row + 3.5f * scale);
                            float vx = cw - pad - Measure(items[i].V, value).Width;
                            Text(g, items[i].V, value, look.Text, vx, pad + i * row);
                        }
                        if (graph) DrawGraph(g, new RectangleF(pad, pad + listH + (listH > 0 ? 4 * scale : 0), cw - pad * 2, graphH));
                    });
                    break;
                }
                default: // full
                {
                    bool Has(string id) => chosen.Contains(id);
                    bool temps = Has("temp");
                    var fps = Has("fps") ? FpsService.Current() : null;
                    // Headline: the frame rate, or APU watts when there's no frame rate (if chosen).
                    string? apu = fps is { } fv ? fv.Fps.ToString() : Has("apu") || Has("fps") ? Num(m, "apu", "0.0", "") ?? "—" : null;
                    string unit = fps is { } fu ? "FPS   1% low " + fu.Low + " · " + fu.FrameMs.ToString("0.0") + " ms" : "W  APU";
                    // A row with no label is a line of its own under the one before, in the group's colour ("Can't reach 45 FPS").
                    var groups = new List<(string T, Color C, List<(string K, string V)> Rows)>();
                    void Group(string title, Color c, params (bool Show, string K, string V)[] rows)
                    {
                        var shown = rows.Where(r => r.Show).Select(r => (r.K, r.V)).ToList();
                        if (shown.Count > 0) groups.Add((title, c, shown));
                    }
                    // Lossless Scaling's frame generation: what it puts on screen, under the game's rate in the headline.
                    string? lsShown = fps is { } fl ? LosslessRate(fl.Fps) : null;
                    Group("LOSSLESS SCALING", look.Accent, (lsShown != null, L10n.Get("OverlayOnScreen"), $"{lsShown} FPS · {LosslessScaling.FrameGenNow}×"));
                    // What the game's frames are held to: its Game preset and the frame rate limit (and whether it acts).
                    string? cap = FrameLimitText(extra.FrameLimit);
                    Group("GAME", look.Accent,
                        (extra.Preset != null, L10n.Get("GamePreset"), L10n.Get(extra.Preset == true ? "On" : "Off")),
                        (cap != null, L10n.Get("FrameRateLimit"), cap ?? ""),
                        (cap != null && extra.NotLimiting, "", L10n.Get("FrameLimitNotLimiting")));
                    Group("CPU", Blue, (Has("cpu"), L10n.Get("Load"), Num(m, "cpu", "0", "%") ?? "—"), (Has("cpu") && temps, L10n.Get("Temp"), Num(m, "cpuT", "0", " °C") ?? "—"),
                        (Has("cpu") && Has("clock"), L10n.Get("OverlayClock"), extra.CpuGhz is double ghz ? GhzText(ghz) : "—"));
                    Group("GPU", Pink, (Has("gpu"), L10n.Get("Load"), Num(m, "gpu", "0", "%") ?? "—"), (Has("gpu") && temps, L10n.Get("Temp"), Num(m, "gpuT", "0", " °C") ?? "—"));
                    // The power limit while Scarlett controls it: Dynamic's target or Battery life's time, the limit in
                    // force, and the line the in-game menu's Power tile has under it.
                    var p = extra.Power;
                    string? way = p?.Way switch { Power.PowerWays.DynamicId => L10n.Get("OverlayDynamicTarget"), Power.PowerWays.BatteryId => L10n.Get("OverlayBatteryLifeTarget"), _ => null };
                    string wayValue = p?.Target is int target ? target + " FPS" : p?.Left is int left ? L10n.Format("PowerWayLeft0", HoursText(left)) : "—";
                    string? status = PowerStatusText(p);
                    // Battery life against what the battery says now (Windows' estimate at the current draw).
                    string? estimate = p?.Way == Power.PowerWays.BatteryId && m["leftMin"] is JsonValue lv && lv.TryGetValue<int>(out var leftMin) ? HoursText(leftMin) : null;
                    Group("POWER", look.Callout,
                        (way != null, way ?? "", wayValue),
                        (p != null, L10n.Get("OverlayLimit"), p is { Applied: > 0 } ? p.Applied + " W" : "—"),
                        (status != null, "", status ?? ""),
                        (estimate != null, L10n.Get("OverlayBatteryEstimate"), estimate ?? ""),
                        (Has("apu"), "APU", Num(m, "apu", "0.0", " W") ?? "—"), (Has("draw"), L10n.Get("TotalDraw"), DrawShown(m, " W") ?? "—"), (Has("bat"), L10n.Get("BatteryLevel"), Battery(m)));
                    string? rpm = Num(m, "fan", "0", " RPM");
                    Group("SYSTEM", Purple, (Has("ram"), "RAM", (Num(m, "ram", "0.0", "") ?? "—") + " / " + (Num(m, "ramTotal", "0", " GB") ?? "—")),
                        (Has("vram"), "VRAM", VramText(extra, total: true) ?? "—"),
                        // The fan's speed, and its mode where the device has fan profiles (a mode alone where no speed is read).
                        (Has("fan") && (rpm != null || extra.FanMode == null), L10n.Get("Fan"), rpm ?? "—"),
                        (extra.FanMode != null, L10n.Get("FanMode"), extra.FanMode ?? ""),
                        (extra.Frozen > 0, L10n.Get("OverlayFrozenGames"), extra.Frozen.ToString()));
                    // As wide as the longest line needs, and never narrower than before.
                    float rowGap = 12 * scale;
                    float widest = groups.SelectMany(gr => gr.Rows).Select(r => r.K.Length == 0 ? Measure(r.V, value).Width
                        : Measure(r.K, value).Width + rowGap + Measure(r.V, value).Width).DefaultIfEmpty(0).Max();
                    var bigSize = apu == null ? SizeF.Empty : Measure(apu, big);
                    if (apu != null) widest = Math.Max(widest, bigSize.Width + 4 * scale + Measure(unit, label).Width);
                    w = Math.Max(220 * scale, widest + pad * 2);
                    float graphH = 44 * scale;
                    float top = apu == null ? pad : pad + bigSize.Height + 6 * scale;
                    float y0 = graph ? top + graphH + 8 * scale : top;
                    h = y0 + groups.Sum(gr => row * (gr.Rows.Count + 1) + 4 * scale) + pad;
                    if (graph && groups.Count == 0) h -= 8 * scale;
                    draws.Add(g =>
                    {
                        if (apu != null)
                        {
                            Text(g, apu, big, fps != null ? look.Accent : look.Callout, pad, pad);
                            Text(g, unit, label, look.Dim, pad + bigSize.Width + 4 * scale, pad + bigSize.Height - 16 * scale);
                        }
                        if (graph) DrawGraph(g, new RectangleF(pad, top, w - pad * 2, graphH));
                        float y = y0;
                        foreach (var gr in groups)
                        {
                            Text(g, gr.T, label, gr.C, pad, y + 3 * scale);
                            y += row;
                            foreach (var (k, v) in gr.Rows)
                            {
                                if (k.Length == 0) Text(g, v, value, gr.C, pad, y);
                                else
                                {
                                    Text(g, k, value, look.Dim, pad, y);
                                    Text(g, v, value, look.Text, w - pad - Measure(v, value).Width, y);
                                }
                                y += row;
                            }
                            y += 4 * scale;
                        }
                    });
                    break;
                }
            }

            var bmp = new Bitmap((int)Math.Ceiling(w), (int)Math.Ceiling(h), System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var gfx = Graphics.FromImage(bmp);
            gfx.SmoothingMode = SmoothingMode.AntiAlias;
            gfx.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            using (var bg = new SolidBrush(look.Pill))
            using (var path = Rounded(new RectangleF(0, 0, bmp.Width, bmp.Height), look.Radius * scale))
                gfx.FillPath(bg, path);
            foreach (var dr in draws) dr(gfx);
            return bmp;
        }

        private static void Text(Graphics g, string s, Font f, Color c, float x, float y)
        {
            using var b = new SolidBrush(c);
            g.DrawString(s, f, b, x, y, StringFormat.GenericTypographic);
        }

        private static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = radius * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ── Put the bitmap on screen ────────────────────────────────────

        private static void Present(Bitmap bmp, string pos)
        {
            var work = new RECT();
            SystemParametersInfo(0x0030 /*SPI_GETWORKAREA*/, 0, ref work, 0);
            int margin = (int)(12 * GetDpiForSystem() / 96f);
            int x = pos switch
            {
                "top-left" or "bottom-left" => work.Left + margin,
                "top" => work.Left + (work.Right - work.Left - bmp.Width) / 2,
                _ => work.Right - bmp.Width - margin,
            };
            x = QuickMenu.OverlayX(x, work.Left, margin, _sidebarWidth);
            int y = pos.StartsWith("bottom") ? work.Bottom - bmp.Height - margin : work.Top + margin;
            if (_statusStrip is { } strip)
                y = QuickStatus.OverlayY(x, y, bmp.Width, bmp.Height, strip.X, strip.Y, strip.Width, strip.Height, margin);

            IntPtr screen = GetDC(IntPtr.Zero), mem = CreateCompatibleDC(screen);
            IntPtr hbmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(mem, hbmp); // tokens: local (GetHbitmap background key, not a drawn color)
            try
            {
                var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
                var src = new POINT();
                var dst = new POINT { x = x, y = y };
                var blend = new BLENDFUNCTION { BlendOp = 0, SourceConstantAlpha = 255, AlphaFormat = 1 /*AC_SRC_ALPHA*/ };
                UpdateLayeredWindow(_hwnd, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            }
            finally
            {
                SelectObject(mem, old);
                DeleteObject(hbmp);
                DeleteDC(mem);
                ReleaseDC(IntPtr.Zero, screen);
            }
        }

        // ── Win32 ───────────────────────────────────────────────────────

        private delegate IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

        private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");
        [StructLayout(LayoutKind.Sequential)] private struct POWERBROADCAST_SETTING { public Guid PowerSetting; public uint DataLength; public uint Data; }
        [DllImport("user32.dll")] private static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid setting, uint flags);
        [DllImport("user32.dll")] private static extern bool UnregisterPowerSettingNotification(IntPtr handle);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEX
        {
            public uint cbSize, style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string? lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)] private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public POINT pt; }
        [StructLayout(LayoutKind.Sequential)] private struct POINT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(uint ex, string cls, string name, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] private static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr h, IntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
        [DllImport("user32.dll")] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT r, uint ini);
        [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("user32.dll")]
        private static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, ref POINT pos, ref SIZE size, IntPtr src, ref POINT srcPos, int key, ref BLENDFUNCTION blend, int flags);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    }
}
