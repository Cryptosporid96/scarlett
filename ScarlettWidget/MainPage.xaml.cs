using Microsoft.Gaming.XboxGameBar;
using System;
using System.Collections.Generic;
using System.Linq;
using Windows.Data.Json;
using Windows.System;
using Windows.UI;
using Scarlett.Theming;
using OpacityStep = Scarlett.Theming.Opacity;
using Windows.UI.Text;
using Windows.UI.Xaml.Automation;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace ScarlettWidget
{
    /// <summary>
    /// Scarlett Command Center: quick, on-the-fly changes, laid out like Scarlett's in-game menu. The Power tile first,
    /// full width: LT / RT step Silent → Performance → Turbo → Manual from anywhere, and A holds it so Left / Right set the
    /// watts (Manual). Then quick tiles two across: Brightness and Volume (A holds them, Left / Right change them), then
    /// tiles that change on A: overlay style, RSR, FSR 4.1, AFMF, the frame rate limit, Game preset and desktop
    /// controls for the app behind Game Bar. The Menu button opens a tile's options. More settings, under the tiles,
    /// opens the rarer ones as a list (display, cooling, CPU boost, Lossless Scaling, stick lighting, charge limit and a
    /// few Windows tools). Battery and the button hints run along the foot.
    /// Values come from Scarlett every second (state.json); changes go back as commands.
    /// </summary>
    public sealed partial class MainPage : Page
    {
        private static readonly (string Id, string Label, int Watts)[] Modes =
        {
            ("windows", "Windows", 0), ("silent", "Silent", 13), ("perf", "Performance", 17), ("turbo", "Turbo", 25), ("manual", "Manual", -1),
        };
        /// <summary>What LT / RT step through (same order as the in-game menu's StepPowerMode).</summary>
        private static readonly string[] QuickModes = { "silent", "perf", "turbo", "manual" };
        /// <summary>
        /// Fan mode choices, in the app's order, when Scarlett doesn't send the device's own (sys.fanChoices, a Legion Go's).
        /// The ids are what the "fanMode" command takes and the state reports; they and the labels must match
        /// FanProfiles.Choices in the app (Scarlett/Services/Power/PerformanceControls.cs).
        /// </summary>
        private static readonly (string Id, string Label)[] AllyFanModes = { ("auto", "Automatic"), ("silent", "Silent"), ("performance", "Balanced"), ("turbo", "Turbo") };
        private (string Id, string Label)[] FanModes => DeviceFanModes(_state) ?? AllyFanModes;

        /// <summary>The device's fan choices as Scarlett sends them ([{ "id", "label" }]), or null when it doesn't.</summary>
        private static (string Id, string Label)[] DeviceFanModes(JsonObject st)
        {
            var list = st?.Obj("sys")?.Arr("fanChoices")?.Where(x => x.ValueType == JsonValueType.Object).Select(x => x.GetObject())
                .Select(o => (Id: o.Str("id"), Label: o.Str("label"))).Where(x => x.Id != null && x.Label != null).ToArray();
            return list != null && list.Length > 0 ? list : null;
        }
        /// <summary>
        /// Stick lighting colours, in Settings' order: the ids are what the "lighting" command takes and the state reports;
        /// they, the labels and the swatches must match StickLightingReports.Palette in the app (Scarlett/Services/StickLightingReports.cs)
        /// and its en-US names (StickColour*).
        /// </summary>
        private static readonly (string Id, string Label, byte R, byte G, byte B)[] StickColours =
        {
            ("red", "Red", 255, 0, 0), ("orange", "Orange", 255, 64, 0), ("yellow", "Yellow", 255, 180, 0), ("green", "Green", 0, 255, 0),
            ("cyan", "Cyan", 0, 255, 255), ("blue", "Blue", 0, 0, 255), ("purple", "Purple", 128, 0, 255), ("pink", "Pink", 255, 0, 96),
            ("white", "White", 255, 255, 255),
        };
        /// <summary>Stick lighting effects, as StickLightingReports.Effects in the app (ids) and its en-US names (StickEffect*).</summary>
        private static readonly (string Id, string Label)[] StickEffects = { ("static", "Static"), ("breathing", "Breathing"), ("colour-cycle", "Colour cycle"), ("rainbow", "Rainbow") };
        /// <summary>Stick lighting brightness, 1 to 3 (StickLightingLow / Medium / High in the app).</summary>
        private static readonly string[] StickLevels = { "Low", "Medium", "High" };
        /// <summary>Resolution steps by height ("720p", "1080p", …): the tile steps through the ones the display offers.</summary>
        private static readonly int[] ResolutionSteps = { 720, 800, 1080, 1200, 1440, 1600, 2160 };
        private int MinWatts => _state?.Int("minW") ?? 7; // per model, from the app
        private int MaxWatts => _state?.Int("maxW") ?? 35; // per model, from the app

        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private readonly List<Action<JsonObject>> _updaters = new List<Action<JsonObject>>();
        private readonly Dictionary<string, (object Value, DateTime At)> _pending = new Dictionary<string, (object, DateTime)>();
        private XboxGameBarWidget _widget;
        private JsonObject _state;
        private string _layoutKey;
        private string _sheet;
        private readonly Dictionary<Button, string> _tileSheets = new Dictionary<Button, string>();

        // Brushes are made fresh for each use: Game Bar opens the widget in a new view, on a new UI thread, each time,
        // and a brush made on an earlier view's thread can't be used there (InvalidComObjectException, RPC_E_WRONG_THREAD).
        // Static ones crashed the widget when it was opened a second time.
        // The colors are Scarlett's own tokens (Scarlett/Theming/Palette.cs). The page is Game Bar's title bar color; tiles
        // are a light step above it, as Game Bar's own controls are, and a sheet's rows a step lighter than the sheet.
        private static SolidColorBrush Muted => Paint(Palette.TextTertiary);
        private static SolidColorBrush Soft => Paint(Palette.TextSecondary);
        private static SolidColorBrush Caption => Paint(Palette.TextDim);
        /// <summary>The Power tile, quick tiles and More settings.</summary>
        private static SolidColorBrush TileBack => Paint(Palette.LightAt(OpacityStep.Subtle));
        /// <summary>The page, and the dark marks drawn on a light fill.</summary>
        private static SolidColorBrush PageBack => Paint(Palette.GameBarChrome);
        /// <summary>The faint edge round a tile; its focus ring takes its place.</summary>
        private static SolidColorBrush Edge => Paint(Palette.LightAt(OpacityStep.Subtle));
        private static SolidColorBrush ChipBack => Paint(Palette.LightAt(OpacityStep.Subtle));
        private static SolidColorBrush SecondaryBack => Paint(Palette.LightAt(OpacityStep.Fill));
        private static SolidColorBrush Track => Paint(Palette.LightAt(OpacityStep.Strong));
        private static SolidColorBrush Mark => Paint(Palette.LightAt(OpacityStep.Stronger));
        private static SolidColorBrush GlyphLine => Paint(Palette.LightAt(OpacityStep.Glyph));
        private static SolidColorBrush LightFill => Paint(Palette.OverlayLight);
        private static SolidColorBrush Accent => Paint(Palette.Accent);
        private static SolidColorBrush Text => Paint(Palette.Text);
        private static SolidColorBrush Ink => Paint(Palette.TextOnLight);
        private static SolidColorBrush Clear => Paint(Colors.Transparent);

        /// <summary>A tile or row that doesn't apply now (no reading from Scarlett, not supported), as the in-game menu dims them.</summary>
        private const double Dimmed = 0.45;

        public MainPage()
        {
            InitializeComponent();
            ApplyPalette();
            // LT / RT are taken in the preview (tunnelling) phase: the scroll viewer would otherwise page with them.
            // (LB / RB belong to Game Bar, which uses them to switch widgets.)
            PreviewKeyDown += OnPreviewKeyDown;
            AddHandler(KeyDownEvent, new KeyEventHandler(OnKeyDown), true);
            // The hints that depend on the focused control (A holds or selects, Menu has options).
            Root.GotFocus += (s, e) => UpdateHints(e.OriginalSource as DependencyObject);
            // Values glide only once the user has done something: a press with touch or the mouse, or a key (below).
            AddHandler(PointerPressedEvent, new PointerEventHandler((s, e) => _motion = true), true);
            SheetScrim.Tapped += (s, e) => CloseSheet(all: true);
            _timer.Tick += (s, e) => Refresh();
            Loaded += (s, e) =>
            {
                Log.Write("MainPage loaded " + Log.Since() + " " + ActualWidth + "x" + ActualHeight);
                if (Window.Current != null) Window.Current.VisibilityChanged += OnWindowVisibilityChanged;
                BeginOpen("opened");
                _timer.Start();
            };
            Unloaded += (s, e) =>
            {
                _timer.Stop();
                if (Window.Current != null) Window.Current.VisibilityChanged -= OnWindowVisibilityChanged;
            };
        }

        /// <summary>Game Bar hid the widget with itself and now shows it again: start over as on opening.</summary>
        private void OnWindowVisibilityChanged(object sender, Windows.UI.Core.VisibilityChangedEventArgs e)
        {
            if (e.Visible) BeginOpen("shown again");
        }

        protected override void OnNavigatedTo(NavigationEventArgs e) => _widget = e.Parameter as XboxGameBarWidget;

        private static SolidColorBrush Paint(Color color) => new SolidColorBrush(color);

        // The page's own colors and type, set here rather than in MainPage.xaml so they come from the tokens.
        private void ApplyPalette()
        {
            // The page is Game Bar's title bar color, so the title bar above and the widget read as one panel. Game Bar
            // draws next to nothing behind a widget, so a clear page showed the game through it.
            Root.Background = PageBack;
            Body.Padding = new Thickness(Metrics.GameMenu.CardPadX, Metrics.GameMenu.CardPadY, Metrics.GameMenu.CardPadX, Metrics.GameMenu.CardPadY);
            Body.Spacing = Metrics.GameMenu.QuickTileGap;
            // The foot has no band of its own, only a faint hairline above it.
            Foot.BorderBrush = Paint(Palette.LightAt(OpacityStep.Hairline));
            Foot.Padding = new Thickness(Metrics.GameMenu.CardPadX, 0, Metrics.GameMenu.CardPadX, 0);
            Status.FontSize = Error.FontSize = TypeRamp.BodySmall;
            Status.Foreground = Soft;
            Error.Foreground = Paint(Palette.Warning);
            SheetScrim.Background = Paint(Palette.ShadeAt(OpacityStep.Scrim));
            SheetPanel.Background = Paint(Palette.SurfaceRaised);
            SheetPanel.BorderBrush = Paint(Palette.LightAt(OpacityStep.Hairline));
            SheetPanel.CornerRadius = new CornerRadius(Shape.RadiusXXL, Shape.RadiusXXL, 0, 0);
            // Read by the buttons' templates when they are built, which is after this. A tile keeps its faint edge under
            // the pointer; buttons without a border don't show these.
            Resources["ButtonBackgroundPointerOver"] = Paint(Palette.LightAt(OpacityStep.Fill));
            Resources["ButtonBackgroundPressed"] = Paint(Palette.LightAt(OpacityStep.Stronger));
            Resources["ButtonForegroundPointerOver"] = Paint(Palette.Text);
            Resources["ButtonForegroundPressed"] = Paint(Palette.Text);
            Resources["ButtonBorderBrushPointerOver"] = Edge;
            Resources["ButtonBorderBrushPressed"] = Edge;
        }

        // ── Input ───────────────────────────────────────────────────────

        private void OnPreviewKeyDown(object sender, KeyRoutedEventArgs e)
        {
            _motion = true;
            if (_grabbed != null)
            {
                switch (e.Key)
                {
                    case VirtualKey.GamepadDPadLeft: case VirtualKey.GamepadLeftThumbstickLeft: case VirtualKey.Left:
                        _grabStep?.Invoke(-1); e.Handled = true; return;
                    case VirtualKey.GamepadDPadRight: case VirtualKey.GamepadLeftThumbstickRight: case VirtualKey.Right:
                        _grabStep?.Invoke(+1); e.Handled = true; return;
                    case VirtualKey.GamepadDPadUp: case VirtualKey.GamepadDPadDown: case VirtualKey.GamepadLeftThumbstickUp:
                    case VirtualKey.GamepadLeftThumbstickDown: case VirtualKey.Up: case VirtualKey.Down:
                        e.Handled = true; return; // stay on the tile while adjusting
                    case VirtualKey.GamepadB: case VirtualKey.Escape:
                        LetGo(); e.Handled = true; return;
                }
            }
            if (e.Key != VirtualKey.GamepadLeftTrigger && e.Key != VirtualKey.GamepadRightTrigger) return;
            e.Handled = true; // never let the triggers page the scroll viewer
            if (e.KeyStatus.WasKeyDown || _sheet != null || !CanSetModes(_state)) return; // one step per press, not while held
            StepMode(e.Key == VirtualKey.GamepadRightTrigger ? 1 : -1);
        }

        private void OnKeyDown(object sender, KeyRoutedEventArgs e)
        {
            if (_sheet != null && (e.Key == VirtualKey.GamepadB || e.Key == VirtualKey.Escape))
            {
                CloseSheet();
                e.Handled = true;
            }
            else if (_sheet == null && (e.Key == VirtualKey.GamepadMenu || e.Key == VirtualKey.Application || e.Key == VirtualKey.GamepadView)
                     && FocusManager.GetFocusedElement() is Button b && _tileSheets.TryGetValue(b, out var sheet))
            {
                OpenSheet(sheet);
                e.Handled = true;
            }
        }

        // ── Refresh from Scarlett ───────────────────────────────────────────

        // ── Opening ──
        private DateTime _openedUtc;        // when the widget was opened or shown again
        private DateTime _lastHeartbeat;
        private DateTime _stateWritten;     // when Scarlett wrote the state shown
        private bool _freshSinceOpen;       // Scarlett has written state since the widget opened
        private bool _paintedSinceOpen;
        private bool _fast;                 // looking at state.json every 100 ms while opening
        private bool _waiting;              // no state at all yet, a moment after opening

        /// <summary>
        /// The widget was opened or shown again. Scarlett only writes state while the widget is open, so what's on disk is
        /// old: show it at once anyway, say hello so Scarlett's command watcher writes fresh state straight away, and look
        /// for it every 100 ms until it arrives. (It used to wait for both sides' 1 s timers and show "Waiting for Scarlett".)
        /// </summary>
        private void BeginOpen(string why)
        {
            _openedUtc = DateTime.UtcNow;
            _motion = false;
            _freshSinceOpen = false;
            _paintedSinceOpen = false;
            Log.Write(why + " " + Log.Since());
            Bridge.Heartbeat(); // first, so Scarlett counts the widget as open when the hello arrives
            _lastHeartbeat = _openedUtc;
            Bridge.Send(Bridge.Cmd("hello"));
            SetFast(true);
            Refresh();
        }

        private void SetFast(bool fast)
        {
            if (_fast == fast) return;
            _fast = fast;
            _timer.Interval = TimeSpan.FromMilliseconds(fast ? 100 : 1000);
        }

        private void Refresh()
        {
            if (Window.Current != null && !Window.Current.Visible)
            {
                SetFast(false);
                return; // hidden with Game Bar: nothing to show, and no heartbeat (Scarlett stops writing)
            }
            var now = DateTime.UtcNow;
            if (now - _lastHeartbeat >= TimeSpan.FromMilliseconds(900))
            {
                Bridge.Heartbeat();
                _lastHeartbeat = now;
            }
            bool opening = !_freshSinceOpen && now - _openedUtc < TimeSpan.FromSeconds(3);
            // While opening, read the state again only once Scarlett has written it.
            if (_fast && opening && _state != null && Bridge.StateWritten() == _stateWritten) return;

            var s = Bridge.ReadState(out var written);
            if (s != null && !_freshSinceOpen && written >= _openedUtc)
            {
                _freshSinceOpen = true;
                Log.Write("first fresh state " + Log.Since() + " (" + (long)(now - _openedUtc).TotalMilliseconds + " ms after opening)");
            }
            if (_fast && (_freshSinceOpen || !opening)) SetFast(false);
            // Old state is shown while opening (Scarlett answers within a moment); after that only state Scarlett wrote
            // in the last 6 s counts, else Scarlett isn't running.
            bool fresh = s != null && now - written <= TimeSpan.FromSeconds(6);
            if (!fresh && !(opening && s != null)) s = null;
            _state = s;
            _stateWritten = written;
            _waiting = s == null && opening;
            // A theme's values, as Scarlett applied them: only a Scarlett that has a theme in use sends them, and one
            // without (or an older Scarlett) counts as none, the widget's own values. New ones build the page again.
            bool restyled = s != null && ThemeValues.Use(s.Obj("theme"));
            // Scarlett's color choices: the focus ring is the highlight the user picked (Settings → System → Colors), under
            // a theme's accent and highlight where it gives them. Older Scarlett versions don't send them, which counts as
            // the defaults.
            if (s != null) ThemeValues.ShowColors(s.Str("accent"), s.Str("highlight"));

            string key = LayoutKey(s);
            if (key != _layoutKey || restyled)
            {
                _layoutKey = key;
                if (restyled) ApplyPalette();
                Build();
            }
            else if (!Palette.FocusRing.Equals(_ringColor) || !Palette.Accent.Equals(_accentColor))
            {
                // A new highlight or accent: repaint in place (the marks and chevrons take it from the next update).
                _ringColor = Palette.FocusRing;
                _accentColor = Palette.Accent;
                RepaintRings(Body);
                if (_sheet != null) FillSheet();
            }
            if (s == null)
            {
                Status.Text = "";
                SetError("");
                return;
            }
            if (!_paintedSinceOpen)
            {
                _paintedSinceOpen = true;
                Log.Write("first paint (" + (fresh && written >= _openedUtc ? "fresh" : "stale, " + (long)(now - written).TotalSeconds + " s old") + ") " + Log.Since());
            }

            // Battery, as the in-game menu's top line has it: the charge, and the time left or that it's charging.
            var m = s.Obj("m");
            Status.Text = m.Int("bat") is int bat
                ? bat + "%" + (m.Bool("charging") == true ? Loc.T(" · charging") : m.Int("leftMin") is int left ? Loc.F(" · {0} left", Duration(left)) : "")
                : "";
            SetError(s.Str("err") ?? "");
            Apply(s);
        }

        private void Apply(JsonObject s)
        {
            if (s == null) return;
            foreach (var u in _updaters) u(s);
            foreach (var u in _sheetUpdaters) u(s);
            UpdateHints(FocusManager.GetFocusedElement() as DependencyObject);
        }

        /// <summary>An error from Scarlett (or a step to take) takes the status's place in the foot while it shows.</summary>
        private void SetError(string text)
        {
            Error.Text = Loc.T(text);
            Status.Visibility = text.Length > 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private static string Duration(int minutes) => minutes >= 60 ? (minutes / 60) + " h " + (minutes % 60).ToString("00") : minutes + " min";

        /// <summary>The power source in use now: changes always go to the profile that's active.</summary>
        private static string EditSource(JsonObject s) => s?.Str("src") ?? "battery";

        /// <summary>On a living-room PC Scarlett changes the display only from its in-game menu, where unconfirmed modes revert.</summary>
        private static bool DisplayLocked(JsonObject s) => s?.Obj("disp")?.Bool("locked") == true;

        private static bool CanSetModes(JsonObject s) => s != null && s.Bool("supported") != false && s.Bool("scarlett") == true;

        private static bool HasGame(JsonObject s) => s?.Obj("game") != null;

        /// <summary>True when the running game has Game preset on (Scarlett's state says so; an older Scarlett's by its own power limits).</summary>
        private bool ProfileOn(JsonObject s)
        {
            if (Pending("profile") is bool p) return p;
            if (s.Obj("preset")?.Bool("on") is bool on) return on;
            var g = s.Obj("watts")?.Obj("game");
            return g != null && ((g.Int("battery") ?? -1) >= 0 || (g.Int("plugged") ?? -1) >= 0);
        }

        /// <summary>The watts in effect for the profile being edited (0 = Windows decides).</summary>
        private int EditWatts(JsonObject s)
        {
            if (Pending("watts") is int p) return p;
            var src = EditSource(s);
            var w = s.Obj("watts");
            if (HasGame(s) && ProfileOn(s) && w?.Obj("game")?.Int(src) is int gw && gw >= 0) return gw;
            return w?.Obj("default")?.Int(src) ?? 0;
        }

        /// <summary>The edited profile is in Manual mode (kept even when its watts match a preset).</summary>
        private bool EditManual(JsonObject s)
        {
            if (Pending("manual") is bool p) return p;
            var man = s.Obj("watts")?.Obj("manual");
            var scope = HasGame(s) && ProfileOn(s) ? "game" : "default";
            return man?.Obj(scope)?.Bool(EditSource(s)) == true;
        }

        /// <summary>The last Manual watts of the profile being edited (0 if never set), remembered by Scarlett.</summary>
        private int LastManual(JsonObject s)
        {
            if (Pending("lastManual") is int p) return p;
            string scope = HasGame(s) && ProfileOn(s) ? "game" : "default";
            return s?.Obj("watts")?.Obj("lastManual")?.Obj(scope)?.Int(EditSource(s)) ?? 0;
        }

        private string EditMode(JsonObject s)
        {
            int w = EditWatts(s);
            return w > 0 && EditManual(s) ? "manual" : ModeOf(s, w);
        }

        private static string ModeOf(JsonObject s, int watts)
        {
            foreach (var m in Modes) if (LevelWatts(s, m.Id) == watts) return m.Id;
            return "manual";
        }

        /// <summary>
        /// The watts a mode stands for: the device's own power levels where Scarlett sends them ("levels", a Legion Go's,
        /// whose Silent can be Lenovo's 7 W), otherwise <see cref="Modes"/>' (LevelWatts.State in the app).
        /// </summary>
        private static int LevelWatts(JsonObject s, string id) =>
            s.Obj("levels").Int(id) is int w && w > 0 ? w : Modes.First(m => m.Id == id).Watts;

        /// <summary>
        /// The way of control Scarlett's menu switched the profile in use to ("dynamic" or "battery", from "dyn"), or null
        /// in Manual. The widget doesn't switch them; a watts change made here goes back to Manual, so while it is pending
        /// the tile shows Manual at once.
        /// </summary>
        private string WayOn(JsonObject s)
        {
            if (Pending("watts") != null) return null;
            string way = s?.Obj("dyn")?.Str("way");
            return way == "dynamic" || way == "battery" ? way : null;
        }

        private static string WayName(string way) => Loc.T(way == "battery" ? "Battery life" : "Dynamic");

        private object Pending(string key) =>
            _pending.TryGetValue(key, out var v) && DateTime.UtcNow - v.At < TimeSpan.FromSeconds(2.5) ? v.Value : null;

        private void Hold(string key, object value) => _pending[key] = (value, DateTime.UtcNow);

        // ── Commands ────────────────────────────────────────────────────

        private void SetWatts(int watts, bool manual)
        {
            Hold("watts", watts);
            Hold("manual", manual);
            if (manual && watts > 0) Hold("lastManual", watts);
            string scope = HasGame(_state) && ProfileOn(_state) ? "game" : "default";
            Bridge.Send(Bridge.Cmd("watts").With("scope", scope).With("src", EditSource(_state)).With("w", watts).With("manual", manual));
            Apply(_state);
        }

        /// <summary>Game preset on or off for the running game: Scarlett puts its saved settings in force, or the normal ones back.</summary>
        private void SetProfile(bool on)
        {
            Hold("profile", on);
            Bridge.Send(Bridge.Cmd("preset").With("on", on));
            Apply(_state);
        }

        private void SetMode(string id)
        {
            if (id == "manual")
            {
                // Manual goes back to the last Manual watts of this profile (the game's, or your defaults),
                // else keeps the current watts (or 15 W). It stays Manual whatever the value.
                int last = LastManual(_state), cur = EditWatts(_state);
                SetWatts(last > 0 ? last : cur > 0 ? cur : 15, true);
            }
            else SetWatts(LevelWatts(_state, id), false);
        }

        /// <summary>
        /// LT / RT (and Left / Right on the held Power tile): one step along Silent → Performance → Turbo → Manual, applied
        /// right away; stops at the ends. False when it was at an end already.
        /// </summary>
        private bool StepMode(int dir)
        {
            int i = Array.IndexOf(QuickModes, EditMode(_state));
            int next = i < 0 ? (dir > 0 ? 0 : QuickModes.Length - 1) : Math.Max(0, Math.Min(QuickModes.Length - 1, i + dir));
            if (next == i) return false;
            SetMode(QuickModes[next]);
            return true;
        }

        /// <summary>The display's resolutions at the standard steps (720p, 1080p, 1440p, 4K…), smallest first.</summary>
        private static List<(int W, int H)> ResolutionCycle(JsonObject s)
        {
            var modes = s?.Obj("disp")?.Arr("modes")?.Select(x => x.GetString().Split('x')).Select(p => (W: int.Parse(p[0]), H: int.Parse(p[1]))).ToList()
                        ?? new List<(int W, int H)>();
            return modes.Where(m => ResolutionSteps.Contains(m.H)).GroupBy(m => m.H).Select(g => g.OrderByDescending(m => m.W).First()).OrderBy(m => m.H).ToList();
        }

        private (int W, int H)? CurrentResolution(JsonObject s)
        {
            if (Pending("res") is string p) { var a = p.Split('x'); return (int.Parse(a[0]), int.Parse(a[1])); }
            var d = s?.Obj("disp");
            return d?.Int("w") is int w && d.Int("h") is int h ? (w, h) : ((int, int)?)null;
        }

        /// <summary>
        /// Resolution in More settings: the next step up (or down), wrapping round (720p ↔ 1080p on the Ally, more on a
        /// bigger display). With fewer than two steps, the display sheet instead.
        /// </summary>
        private void CycleResolution(int dir)
        {
            var steps = ResolutionCycle(_state);
            if (steps.Count < 2) { OpenSheet("display"); return; }
            var cur = CurrentResolution(_state);
            int i = cur.HasValue ? steps.FindIndex(m => m.H == cur.Value.H) : -1;
            var next = i >= 0 ? steps[(i + dir + steps.Count) % steps.Count]
                : dir > 0 ? steps.FirstOrDefault(m => cur == null || m.H > cur.Value.H) : steps.LastOrDefault(m => cur == null || m.H < cur.Value.H);
            if (next.H == 0) next = dir > 0 ? steps[0] : steps[steps.Count - 1];
            Hold("res", next.W + "x" + next.H);
            Bridge.Send(Bridge.Cmd("display").With("w", next.W).With("h", next.H).With("hz", _state.Obj("disp")?.Int("hz") ?? 0));
            Apply(_state);
        }

        /// <summary>Overlay tile: Off → Minimal → Row → Compact → Full → Off.</summary>
        private void CycleOverlay()
        {
            string cur = Ov(_state, "style") as string ?? "off";
            int i = Array.FindIndex(OverlayStyles, x => x.Id == cur);
            SendOverlay("style", OverlayStyles[(i + 1) % OverlayStyles.Length].Id);
        }

        /// <summary>An AMD driver feature ("rsr", "fsr4", "framegen", "sharpen") from Scarlett, preferring a change just made here.</summary>
        private (bool Supported, bool On, int Sharp, int Min, int Max) Gfx(JsonObject s, string what)
        {
            var f = s?.Obj("gfx")?.Obj(what);
            bool on = Pending("gfx." + what) as bool? ?? f?.Bool("on") == true;
            int sharp = Pending("gfx." + what + ".sharp") as int? ?? f?.Int("sharp") ?? 0;
            return (f?.Bool("sup") == true, on, sharp, f?.Int("min") ?? 0, f?.Int("max") ?? 100);
        }

        private void SetGfx(string what, bool? on = null, int? sharp = null)
        {
            var cmd = Bridge.Cmd("gfx").With("what", what);
            if (on is bool o) { Hold("gfx." + what, o); cmd.With("on", o); }
            if (sharp is int v) { Hold("gfx." + what + ".sharp", v); cmd.With("sharp", v); }
            Bridge.Send(cmd);
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        /// <summary>The frame rate cap in force (0 = off), preferring a change just made here.</summary>
        private int FrameLimit(JsonObject s)
        {
            var frtc = s?.Obj("gfx")?.Obj("frtc");
            return Pending("gfx.frtc") as int? ?? (frtc?.Bool("on") == true ? frtc.Int("fps") ?? 0 : 0);
        }

        /// <summary>
        /// The caps the tile and the sheet offer: Off, then 30, 40, 45 and 60 FPS and the refresh rate, inside the driver's
        /// range, and the cap in force if it is another.
        /// </summary>
        private List<int> FrameCaps(JsonObject s)
        {
            var frtc = s?.Obj("gfx")?.Obj("frtc");
            int min = frtc?.Int("min") ?? 0, max = frtc?.Int("max") ?? 0, hz = s?.Obj("disp")?.Int("hz") ?? 0;
            var caps = new[] { 30, 40, 45, 60, hz, FrameLimit(s) }.Where(v => v > 0 && (max <= 0 || (v >= min && v <= max))).Distinct().OrderBy(v => v);
            return new[] { 0 }.Concat(caps).ToList();
        }

        /// <summary>FPS limit tile: the next cap, wrapping from the highest back to Off.</summary>
        private void StepFrameLimit()
        {
            var caps = FrameCaps(_state);
            SetFrameLimit(caps[(caps.IndexOf(FrameLimit(_state)) + 1) % caps.Count]);
        }

        private void SetFrameLimit(int fps)
        {
            Hold("gfx.frtc", fps);
            var cmd = Bridge.Cmd("gfx").With("what", "frtc").With("on", fps > 0);
            if (fps > 0) cmd.With("fps", fps);
            Bridge.Send(cmd);
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        /// <summary>The fan mode id in force ("auto" when Scarlett doesn't say), preferring a change just made here.</summary>
        private string FanMode(JsonObject s) => Pending("fanMode") as string ?? s?.Obj("sys")?.Str("fanMode") ?? "auto";

        private string FanModeLabel(string id) => FanModes.FirstOrDefault(x => x.Id == id).Label ?? "Automatic";

        private void SetFanMode(string id)
        {
            Hold("fanMode", id);
            Bridge.Send(Bridge.Cmd("fanMode").With("v", id));
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        /// <summary>Whether CPU boost is on, preferring a change just made here.</summary>
        private bool Boost(JsonObject s) => Pending("boost") as bool? ?? s?.Obj("sys")?.Bool("boost") == true;

        /// <summary>Fan mode in More settings: Automatic → Silent → Balanced → Turbo, wrapping round either way.</summary>
        private void StepFanMode(int dir)
        {
            int i = Array.FindIndex(FanModes, x => x.Id == FanMode(_state));
            SetFanMode(FanModes[(Math.Max(0, i) + dir + FanModes.Length) % FanModes.Length].Id);
        }

        // ── Desktop controls ──

        /// <summary>Whether desktop controls are on for the app behind Game Bar, preferring a change just made here.</summary>
        private bool DesktopOn(JsonObject s) => Pending("desk") as bool? ?? s?.Obj("desk")?.Bool("on") == true;

        /// <summary>The app desktop controls are turned on or off for ("Microsoft Edge").</summary>
        private static string DesktopApp(JsonObject s) => s?.Obj("desk")?.Str("app") ?? "";

        /// <summary>Turn desktop controls on or off for that app (Scarlett saves it and says so on screen).</summary>
        private void ToggleDesktop()
        {
            Hold("desk", !DesktopOn(_state));
            Bridge.Send(Bridge.Cmd("desktop"));
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        private void SetBoost(bool on)
        {
            Hold("boost", on);
            Bridge.Send(Bridge.Cmd("boost").With("on", on));
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        // ── Stick lighting ──

        /// <summary>The stick lighting setting ("on", "brightness", "colour", "effect"), preferring a change just made here.</summary>
        private object Light(JsonObject s, string key)
        {
            var p = Pending("lighting." + key);
            if (p != null) return p;
            var l = s?.Obj("lighting");
            if (key == "on") return l?.Bool("on") ?? true;
            if (key == "brightness") return l?.Int("brightness") ?? StickLevels.Length;
            if (key == "colour") return l?.Str(key) ?? "white";
            if (key == "lastCustomColour") return l?.Str(key) ?? CustomColourPrefix + "255,255,255";
            return l?.Str(key) ?? "static";
        }

        /// <summary>The app that sets the lights instead of Scarlett, or null when Scarlett may set them.</summary>
        private static string LightingHeldBy(JsonObject s) => s?.Obj("lighting")?.Str("heldBy");

        private const string CustomColourPrefix = "custom:";

        private static bool TryCustomColour(string id, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if(!id.StartsWith(CustomColourPrefix, StringComparison.Ordinal)) return false;
            string[] parts = id.Substring(CustomColourPrefix.Length).Split(',');
            return parts.Length == 3
                && byte.TryParse(parts[0], out r)
                && byte.TryParse(parts[1], out g)
                && byte.TryParse(parts[2], out b);
        }

        private static string StickColourLabel(string id) => TryCustomColour(id, out _, out _, out _) ? "Custom" : StickColours.FirstOrDefault(x => x.Id == id).Label ?? "White";

        private static string StickEffectLabel(string id) => StickEffects.FirstOrDefault(x => x.Id == id).Label ?? "Static";

        /// <summary>Colour cycle and rainbow choose their own colours: only static and breathing use the one chosen.</summary>
        private static bool EffectUsesColour(string effect) => effect == "static" || effect == "breathing";

        /// <summary>Off, the colour (static) or the effect; the app that has the lights while another app sets them.</summary>
        private string LightingValue(JsonObject s)
        {
            if (LightingHeldBy(s) is string held) return held;
            if (!(bool)Light(s, "on")) return "Off";
            string effect = (string)Light(s, "effect");
            return effect == "static" ? StickColourLabel((string)Light(s, "colour")) : StickEffectLabel(effect);
        }

        /// <summary>Lighting tile: lights on or off. While another app has the lights, the sheet says who instead.</summary>
        private void ToggleLighting()
        {
            if (LightingHeldBy(_state) != null) { OpenSheet("lighting"); return; }
            SetLighting("on", !(bool)Light(_state, "on"));
        }

        private void SetLighting(string key, object value)
        {
            Hold("lighting." + key, value);
            var cmd = Bridge.Cmd("lighting");
            if (value is bool b) cmd.With(key, b);
            else if (value is int n) cmd.With(key, n);
            else cmd.With(key, (string)value);
            Bridge.Send(cmd);
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        // ── Lossless Scaling ──

        /// <summary>"Scale when the game starts", for the game in front (kept per game by Scarlett).</summary>
        private void SetScaleOnStart(bool on)
        {
            Hold("lossless.scaleOnStart", on);
            Bridge.Send(Bridge.Cmd("lossless").With("op", "scaleOnStart").With("on", on));
            if (_sheet != null) FillSheet();
        }

        /// <summary>Lossless Scaling frame generation choices: off, then LSFG 3 at a fixed multiplier.</summary>
        private static readonly int[] FrameGens = { 0, 2, 3, 4 };

        private static string Times(int x) => x > 0 ? x + "×" : "Off";

        /// <summary>
        /// Lossless Scaling frame generation for the game in front: a choice just made here, the one Scarlett is switching
        /// to (shown as the value while it works), else what Scarlett has on for the game (0: off, as far as it knows).
        /// </summary>
        private int LosslessFrameGen(JsonObject s)
        {
            if (Pending("lossless.fg") is int p) return p;
            var l = s?.Obj("lossless");
            if (l?.Str("fgStatus") == "switching") return l.Int("fgTarget") ?? 0;
            return l?.Int("fg") ?? 0;
        }

        /// <summary>
        /// Frame generation for the game in front ("Off", "2×"): the choice itself from the moment it is made, while
        /// Scarlett switches in the background, or how the last switch failed (for a minute); else what Scarlett last did
        /// with the Scale shortcut (the in-game menu's wording), or whether Lossless Scaling runs.
        /// </summary>
        private string LosslessValue(JsonObject s)
        {
            var l = s?.Obj("lossless");
            int target = -1;
            if (Pending("lossless.fg") is int p) target = p;
            else if (l?.Str("fgStatus") == "switching") target = l.Int("fgTarget") ?? 0;
            if (target >= 0) return Times(target);
            switch (l?.Str("fgStatus"))
            {
                case "could-not-close": return Loc.T("Couldn't close it");
                case "settings-unchanged": return Loc.T("Settings not changed");
                case "did-not-start": return Loc.T("Didn't start");
                case "not-in-front": return Loc.T("Game wasn't in front");
                case "no-shortcut": return Loc.T("Can't press its shortcut");
            }
            int fg = l?.Int("fg") ?? 0;
            if (fg > 0) return Times(fg);
            switch (l?.Str("status"))
            {
                case "asked-scale": return Loc.T("Asked to scale");
                case "did-not-start": return Loc.T("Didn't start");
                case "not-in-front": return Loc.T("Game wasn't in front");
                case "no-shortcut": return Loc.T("Can't press its shortcut");
                case "looks-scaled": return Loc.T("Looked scaled already");
            }
            if (HasGame(s) && l?.Bool("editable") == true) return Loc.T("Off");
            return Loc.T(l?.Bool("running") == true ? "Running" : "Not running");
        }

        /// <summary>
        /// Lossless Scaling tile: A switches frame generation from Off to 2×, and from any multiplier to Off. Each change
        /// restarts Lossless Scaling, so A doesn't step through 3× and 4×; the sheet has every choice.
        /// With no game, a settings file Scarlett can't change, or a shortcut it can't press, the sheet says why.
        /// </summary>
        private void LosslessScale()
        {
            var l = _state?.Obj("lossless");
            if (!HasGame(_state) || l == null || l.Bool("editable") != true) { OpenSheet("lossless"); return; }
            int next = LosslessFrameGen(_state) > 0 ? 0 : 2;
            if (next > 0 && l.Bool("canPress") == false) { OpenSheet("lossless"); return; }
            SetLosslessFrameGen(next);
        }

        /// <summary>Frame generation for the game in front: Scarlett applies it once the choices stop (it restarts Lossless Scaling).</summary>
        private void SetLosslessFrameGen(int x)
        {
            Hold("lossless.fg", x);
            Bridge.Send(Bridge.Cmd("lossless").With("op", "frameGen").With("x", x));
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        /// <summary>
        /// "Scale this game": Scarlett starts Lossless Scaling if needed, puts the game back in front (Game Bar goes) and
        /// presses its shortcut, with its settings as they are (for upscaling alone).
        /// </summary>
        private void LosslessScalePlain()
        {
            if (!HasGame(_state) || _state.Obj("lossless")?.Bool("canPress") == false) return;
            if (_sheet != null) CloseSheet(all: true);
            Bridge.Send(Bridge.Cmd("lossless").With("op", "scale"));
        }

        private void ToggleGfx(string what)
        {
            var g = Gfx(_state, what);
            if (!g.Supported) { OpenSheet("gfx"); return; }
            SetGfx(what, on: !g.On);
        }

        private static void Action_(string name) => Bridge.Send(Bridge.Cmd("action").With("name", name));

        // ── Layout ──────────────────────────────────────────────────────

        // The in-game menu's measurements: its quick tiles (here two across, to fit the widget) and their gap.
        private static double QuickTileGap => Metrics.GameMenu.QuickTileGap;
        private static double QuickTileHeight => (Metrics.GameMenu.ResumeHeight + Metrics.GameMenu.ActionTileHeight) / 2;
        private const int QuickTileColumns = 2;
        // Fixed drawing sizes, as the in-game menu has them.
        private const double TileBarHeight = 4, MarkWidth = 22, MarkGap = 6, RowHeight = 46, KnobSize = 14, DotSize = 6, TrackHeight = 6;
        private const double GlyphStroke = 1.5, HintGlyphSize = 22, SmallGlyphWidth = 28, SmallGlyphHeight = 20;
        private const double CardRowGap = 8;
        /// <summary>Room for ‹ and › beside a held tile's value: a chevron and the gap to it.</summary>
        private const double ChevronRoom = 12 + 8;
        /// <summary>How far above or below a slider's bar a press still counts as on the bar.</summary>
        private const double BarReach = 12;
        private const string TakeControlName = "Use Scarlett performance control";

        /// <summary>
        /// What decides which controls the page has, and only that: values, notes and colors change in place. So the page is
        /// built once as it opens, and again only when a tile comes or goes (a game starts with Scarlett in control, an app
        /// comes in behind Game Bar…). The state painted while opening is Scarlett's last, which has the same parts as the
        /// fresh state that follows, so opening doesn't build the page twice.
        /// </summary>
        private string LayoutKey(JsonObject s)
        {
            // No state at all (the first run ever): the common tiles, with "—" for their values, while Scarlett answers.
            if (s == null) return _waiting ? "default" : "none";
            string key = "state";
            if (s.Bool("supported") == true) key += "|power";
            if (s.Obj("disp")?.Int("bright") != null) key += "|brightness";
            // FSR 4.1 only where the driver has it (the AMD preview drivers with FSR 4 so far), and the frame rate limit.
            if (Gfx(s, "fsr4").Supported) key += "|fsr4";
            if (s.Obj("gfx")?.Obj("frtc")?.Bool("sup") == true) key += "|fps";
            // Game preset, while a game runs and Scarlett controls performance.
            if (HasGame(s) && CanSetModes(s)) key += "|profile";
            // Desktop controls, while there is an app behind Game Bar they can be turned on or off for.
            if (s.Obj("desk") != null) key += "|desk";
            return key;
        }

        private void Build()
        {
            // A rebuild (a game starts or ends, an app comes in behind Game Bar...) used to drop you back at the top with
            // any option sheet closed. Remember where you were, to put you back there.
            string focusName = FocusManager.GetFocusedElement() is Control had && IsInside(had, Body) ? AutomationProperties.GetName(had) : null;
            string sheet = _sheet, back = _sheetBack, backFocus = _sheetBackFocus;
            if (sheet != null) focusName = _sheetOpener != null ? AutomationProperties.GetName(_sheetOpener) : null;
            double offset = Scroll.VerticalOffset;

            _updaters.Clear();
            LetGo();
            _tileSheets.Clear();
            _holdable.Clear();
            Body.Children.Clear();
            Hints.Children.Clear();
            _hintsNormal = _hintsHeld = _powerHint = _optionsHint = null;
            _selectLabel = null;
            CloseSheet(all: true);
            _ringColor = Palette.FocusRing;
            _accentColor = Palette.Accent;
            var s = _state;
            if (s == null && !_waiting)
            {
                Body.Children.Add(new Border { Padding = new Thickness(4, 14, 4, 0), Child = Note("Scarlett isn't running or hasn't answered yet. The Command Center works together with the Scarlett app.") });
                return;
            }

            if (s == null || s.Bool("supported") == true) Body.Children.Add(PowerTile());
            Body.Children.Add(QuickTiles(s));
            Body.Children.Add(MoreRow());
            BuildHints();
            Apply(s);

            // Once the new controls are laid out: the same scroll position, focus on the same control, and its sheet
            // open again if one was (only if the control that opened it is still there).
            if (focusName == null && sheet == null && offset <= 0) return;
            _ = Dispatcher.RunAsync(Windows.UI.Core.CoreDispatcherPriority.Low, () =>
            {
                Scroll.ChangeView(null, offset, null, true);
                var again = focusName == null ? null : FindByName(Body, focusName);
                if (again == null || !again.Focus(FocusState.Keyboard)) return;
                if (sheet == null || _sheet != null || _state == null) return;
                if (back != null)
                {
                    OpenSheet(back);
                    SheetButtons(Sheet).FirstOrDefault(x => AutomationProperties.GetName(x) == backFocus)?.Focus(FocusState.Keyboard);
                }
                OpenSheet(sheet);
            });
        }

        // ── Colors and motion ───────────────────────────────────────────

        private Color _ringColor, _accentColor;   // the highlight and accent the page is drawn with

        /// <summary>The highlight or accent changed in Scarlett: the rings follow in place (a held tile's stays the accent).</summary>
        private void RepaintRings(DependencyObject root)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Control c && c.UseSystemFocusVisuals) c.FocusVisualPrimaryBrush = Paint(c == _grabbed ? Palette.Accent : Palette.FocusRing);
                RepaintRings(child);
            }
        }

        /// <summary>
        /// Bars and knobs glide only after the user changes something (a key or a press since the widget opened); before
        /// that they jump to their values, so the page doesn't move as it opens.
        /// </summary>
        private bool _motion;

        private void ScaleTo(UIElement el, double fraction)
        {
            if (_motion != (el.ScaleTransition != null)) el.ScaleTransition = _motion ? new Vector3Transition { Duration = Motion.Fast } : null;
            el.Scale = new System.Numerics.Vector3((float)Math.Max(0, Math.Min(1, fraction)), 1, 1);
        }

        private void MoveTo(UIElement el, double x)
        {
            if (_motion != (el.TranslationTransition != null)) el.TranslationTransition = _motion ? new Vector3Transition { Duration = Motion.Fast } : null;
            el.Translation = new System.Numerics.Vector3((float)x, 0, 0);
        }

        // ── Hints ───────────────────────────────────────────────────────

        private FrameworkElement _hintsNormal, _hintsHeld, _powerHint, _optionsHint;
        private TextBlock _selectLabel;
        /// <summary>The tiles A takes hold of (while the function says it can), for the A hint: Hold rather than Select.</summary>
        private readonly Dictionary<Button, Func<bool>> _holdable = new Dictionary<Button, Func<bool>>();

        /// <summary>
        /// The foot's button hints, as the in-game menu's: LT / RT for power (while Scarlett controls it), A (Hold on a tile
        /// A takes hold of, else Select), and Menu for options while the focused tile has some; while a tile is held, how
        /// to adjust it and let go instead.
        /// </summary>
        private void BuildHints()
        {
            var normal = HintLine();
            _powerHint = Hint("Power", "LT / RT", out _);
            normal.Children.Add(_powerHint);
            normal.Children.Add(Hint("Select", "A", out _selectLabel));
            _optionsHint = Hint("Options", "☰", out _);
            normal.Children.Add(_optionsHint);
            var held = HintLine();
            held.Children.Add(Hint("Adjust", "‹ ›", out _));
            held.Children.Add(Hint("Done", "A", out _));
            _hintsNormal = normal;
            _hintsHeld = held;
            Hints.Children.Add(normal);
            Hints.Children.Add(held);
            UpdateHints(FocusManager.GetFocusedElement() as DependencyObject);
        }

        private void UpdateHints(DependencyObject focused)
        {
            if (_hintsNormal == null || _hintsHeld == null) return;
            bool held = _grabbed != null;
            _hintsNormal.Visibility = held ? Visibility.Collapsed : Visibility.Visible;
            _hintsHeld.Visibility = held ? Visibility.Visible : Visibility.Collapsed;
            _powerHint.Visibility = CanSetModes(_state) ? Visibility.Visible : Visibility.Collapsed;
            var button = focused as Button;
            _selectLabel.Text = button != null && _holdable.TryGetValue(button, out var can) && can() ? Loc.T("Hold") : Loc.T("Select");
            _optionsHint.Visibility = button != null && _tileSheets.ContainsKey(button) ? Visibility.Visible : Visibility.Collapsed;
        }

        private static StackPanel HintLine() => new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 14, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
        };

        private static FrameworkElement Hint(string label, string key, out TextBlock text)
        {
            text = new TextBlock { Text = Loc.T(label), FontSize = TypeRamp.BodySmall, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center };
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { HintGlyph(key), text } };
        }

        /// <summary>A controller button in the hints, as the in-game menu draws them: round for one letter, a rounded box for longer labels.</summary>
        private static Border HintGlyph(string key) => new Border
        {
            MinWidth = HintGlyphSize, Height = HintGlyphSize, CornerRadius = new CornerRadius(key.Length == 1 ? Shape.Pill(HintGlyphSize) : Shape.RadiusSmall),
            BorderThickness = new Thickness(GlyphStroke), BorderBrush = GlyphLine, Padding = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = key, FontSize = TypeRamp.Caption, FontWeight = FontWeights.SemiBold, Foreground = Text,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight,
            },
        };

        /// <summary>LT / RT on the Power tile, as the in-game menu's: a small outlined box.</summary>
        private static Border SmallGlyph(string key) => new Border
        {
            MinWidth = SmallGlyphWidth, Height = SmallGlyphHeight, CornerRadius = new CornerRadius(Shape.RadiusSmall), BorderThickness = new Thickness(GlyphStroke),
            BorderBrush = GlyphLine, Padding = new Thickness(5, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = key, FontSize = TypeRamp.Caption, FontWeight = FontWeights.Bold, Foreground = Text,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, TextLineBounds = TextLineBounds.Tight,
            },
        };

        // ── Focus and holding ───────────────────────────────────────────

        /// <summary>
        /// Scarlett's focus: a ring in the highlight color (white by default) round whatever the controller is on. Tiles
        /// and rows carry it on their own edge, as the in-game menu draws it; small controls (choices) just outside.
        /// </summary>
        private static T Ring<T>(T c, bool outside = false) where T : Control
        {
            c.UseSystemFocusVisuals = true;
            c.FocusVisualPrimaryBrush = Paint(Palette.FocusRing);
            c.FocusVisualPrimaryThickness = new Thickness(Shape.FocusRingWidthLarge);
            c.FocusVisualSecondaryThickness = new Thickness(0);
            c.FocusVisualMargin = new Thickness(outside ? -Shape.RingGap : 0);
            return c;
        }

        /// <summary>The ring in the accent instead: on a light fill, where a white ring wouldn't show, and on a held tile.</summary>
        private static void AccentRing(Control c, bool on) => c.FocusVisualPrimaryBrush = Paint(on ? Palette.Accent : Palette.FocusRing);

        private Button _grabbed;            // the tile A holds: Left / Right change it
        private Action<int> _grabStep;
        private Action<bool> _grabShow;

        /// <summary>Take hold of a tile: its ‹ › light up and its ring turns to the accent; the foot says how to adjust it.</summary>
        private void Grab(Button b, Action<int> step, Action<bool> show)
        {
            LetGo();
            _grabbed = b;
            _grabStep = step;
            _grabShow = show;
            show(true);
            UpdateHints(b);
        }

        private void LetGo()
        {
            if (_grabbed == null) return;
            var show = _grabShow;
            _grabbed = null;
            _grabStep = null;
            _grabShow = null;
            show?.Invoke(false);
            UpdateHints(FocusManager.GetFocusedElement() as DependencyObject);
        }

        /// <summary>
        /// Makes a tile a slider: A takes hold of it (Left / Right then change it; A, B or moving the focus away let go).
        /// With touch or a mouse, pressing on its bar (or near it) and dragging sets the value under the pointer, through
        /// <paramref name="setAt"/> (the pointer's x on the bar, and the bar's width); a tap elsewhere on the tile goes to
        /// <paramref name="tap"/> (where across the tile, 0 to 1) or does nothing, so a click can't change the value by
        /// surprise. <paramref name="instead"/> can take A (and taps) for something else first: true when it did.
        /// </summary>
        private void Grabbable(Button b, FrameworkElement bar, Action<double, double> setAt, Action<int> step, Action<bool> show,
                               Action<double> tap = null, Func<bool> instead = null)
        {
            bool pointer = false, onBar = false, dragging = false;
            double pressAt = 0;
            void SetFrom(PointerRoutedEventArgs e)
            {
                double w = bar.ActualWidth;
                if (w > 0 && _state != null) setAt(e.GetCurrentPoint(bar).Position.X, w);
            }
            b.AddHandler(PointerPressedEvent, new PointerEventHandler((o, e) =>
            {
                var point = e.GetCurrentPoint(bar);
                if (e.Pointer.PointerDeviceType == Windows.Devices.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed) return;
                pointer = true;
                pressAt = b.ActualWidth > 0 ? e.GetCurrentPoint(b).Position.X / b.ActualWidth : 0.5;
                onBar = bar.ActualHeight > 0 && point.Position.Y >= -BarReach && point.Position.Y <= bar.ActualHeight + BarReach;
                dragging = onBar;
                if (dragging) SetFrom(e);
            }), true);
            b.AddHandler(PointerMovedEvent, new PointerEventHandler((o, e) => { if (dragging) SetFrom(e); }), true);
            b.AddHandler(PointerReleasedEvent, new PointerEventHandler((o, e) => dragging = false), true);
            b.AddHandler(PointerCaptureLostEvent, new PointerEventHandler((o, e) => dragging = false), true);
            // A (or Enter / Space) clicks the button too, after this: only those take hold.
            b.PreviewKeyDown += (o, e) => pointer = false;
            b.Click += (o, e) =>
            {
                bool tapped = pointer, barTap = onBar;
                pointer = false;
                if (_state == null || (instead != null && instead())) return;
                if (tapped) { if (!barTap) tap?.Invoke(pressAt); return; }
                if (_grabbed == b) LetGo();
                else Grab(b, step, show);
            };
            b.LostFocus += (o, e) => { if (_grabbed == b) LetGo(); };
        }

        /// <summary>‹ or ›, beside a value that Left / Right change while its tile is held.</summary>
        private static TextBlock Chevron(string c, double size) => new TextBlock
        {
            Text = c, FontSize = size, FontWeight = FontWeights.Bold, Foreground = Caption,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -3, 0, 0),
        };

        // ── Tiles ───────────────────────────────────────────────────────

        /// <summary>A tile's button: the in-game menu's quick tile surface, with a faint edge where the focus ring goes.</summary>
        private static Button TileButton(UIElement content, Thickness padding) => Ring(new Button
        {
            Content = content, Padding = padding, CornerRadius = new CornerRadius(Shape.RadiusXL),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch,
            Background = TileBack, Foreground = Text, BorderBrush = Edge, BorderThickness = new Thickness(Shape.FocusRingWidthLarge),
        });

        /// <summary>A control in a sheet's list, as the in-game menu's rows: a step lighter than the sheet; the focus ring on its edge.</summary>
        private static Button Row(UIElement content) => Ring(new Button
        {
            Content = content, MinHeight = RowHeight, Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(Shape.RadiusLarge),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Center,
            Background = ChipBack, Foreground = Text, BorderBrush = Clear, BorderThickness = new Thickness(Shape.FocusRingWidthLarge),
        });

        private static TextBlock RowName(string label) => new TextBlock
        {
            Text = Loc.T(label), FontSize = TypeRamp.BodyLarge, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        /// <summary>The parts of a quick tile that change: its value, the ‹ › shown while A holds it, and its bar for a range.</summary>
        private sealed class TileView
        {
            public Button Button;
            public TextBlock Value, Less, More;
            public Border Fill;
            public FrameworkElement Bar;

            public void Held(bool on)
            {
                Less.Visibility = More.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
                Less.Foreground = More.Foreground = Paint(Palette.Accent);
                AccentRing(Button, on);
                Fit();
            }

            /// <summary>The value trims with an ellipsis inside the tile, and makes room for ‹ › while the tile is held.</summary>
            public void Fit()
            {
                if (Button.ActualWidth <= 0) return;
                bool held = Less.Visibility == Visibility.Visible;
                double room = Button.ActualWidth - Button.Padding.Left - Button.Padding.Right - Button.BorderThickness.Left - Button.BorderThickness.Right;
                Value.MaxWidth = Math.Max(30, room - (held ? 2 * ChevronRoom : 0));
            }
        }

        /// <summary>
        /// A quick tile as the in-game menu draws them: its icon and name small at the top, its value large under them ("—"
        /// until Scarlett says), and a thin bar under that for a value with a range.
        /// </summary>
        private static TileView NewTile(string glyph, string label, bool bar)
        {
            var view = new TileView();
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.BodyLarge, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center });
            var name = new TextBlock
            {
                Text = Loc.T(label), FontSize = TypeRamp.BodySmall, FontWeight = FontWeights.SemiBold, Foreground = Soft,
                TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(name, 1);
            head.Children.Add(name);

            view.Value = new TextBlock { Text = "—", FontSize = TypeRamp.TitleSmall, FontWeight = FontWeights.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            view.Less = Chevron("‹", TypeRamp.Title);
            view.More = Chevron("›", TypeRamp.Title);
            view.Less.Visibility = view.More.Visibility = Visibility.Collapsed;
            var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { view.Less, view.Value, view.More } };

            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(head);
            Grid.SetRow(valueRow, 2);
            content.Children.Add(valueRow);
            if (bar)
            {
                view.Fill = new Border
                {
                    CornerRadius = new CornerRadius(Shape.Pill(TileBarHeight)), Background = LightFill, Scale = new System.Numerics.Vector3(0, 1, 1),
                };
                var track = new Grid
                {
                    Height = TileBarHeight,
                    Children = { new Border { CornerRadius = new CornerRadius(Shape.Pill(TileBarHeight)), Background = Track }, view.Fill },
                };
                Grid.SetRow(track, 3);
                content.Children.Add(track);
                view.Bar = track;
            }
            view.Button = TileButton(content, new Thickness(14, 7, 14, 9));
            AutomationProperties.SetName(view.Button, label);
            view.Button.SizeChanged += (o, e) => view.Fit();
            return view;
        }

        /// <summary>
        /// The tiles under the Power tile, two across: Brightness and Volume (held with A), Overlay, RSR, FSR 4.1, AFMF, the
        /// frame rate limit, Game preset and desktop controls. Each is left out where the device or Scarlett doesn't
        /// have it; with no state at all yet, the common ones.
        /// </summary>
        private FrameworkElement QuickTiles(JsonObject s)
        {
            var grid = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap };
            for (int c = 0; c < QuickTileColumns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            int cell = 0;
            void Place(FrameworkElement el)
            {
                if (grid.RowDefinitions.Count <= cell / QuickTileColumns) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(QuickTileHeight) });
                Grid.SetRow(el, cell / QuickTileColumns);
                Grid.SetColumn(el, cell % QuickTileColumns);
                grid.Children.Add(el);
                cell++;
            }

            if (s == null || s.Obj("disp")?.Int("bright") != null)
                Place(SliderTile("\uE706", "Brightness", "brightness", st => st.Obj("disp")?.Int("bright"), 10, v => v + "%",
                    v => Bridge.Send(Bridge.Cmd("brightness").With("v", v))));
            Place(SliderTile("\uE767", "Volume", "volume", st => st.Obj("sys")?.Int("vol"), 5, v => v.ToString(),
                v => Bridge.Send(Bridge.Cmd("volume").With("v", v))));
            Place(Tile("\uE9D9", "Overlay", st => OverlayName(Ov(st, "style") as string ?? "off"), CycleOverlay, "overlay"));
            if (s == null) return grid;
            Place(Tile("\uE740", "RSR", st => GfxValue(st, "rsr"), () => ToggleGfx("rsr"), "gfx", st => Gfx(st, "rsr").Supported));
            if (Gfx(s, "fsr4").Supported)
                Place(Tile("\uE740", "FSR 4.1", st => GfxValue(st, "fsr4"), () => ToggleGfx("fsr4"), "gfx"));
            Place(Tile("\uE786", "AFMF", st => GfxValue(st, "framegen"), () => ToggleGfx("framegen"), "gfx", st => Gfx(st, "framegen").Supported));
            if (s.Obj("gfx")?.Obj("frtc")?.Bool("sup") == true)
                Place(Tile("\uE916", "FPS limit", st => FrameLimit(st) > 0 ? FrameLimit(st) + " FPS" : "Off", StepFrameLimit, "gfx"));
            // Game preset: on, the game keeps its own settings; off, it uses the normal ones.
            if (HasGame(s) && CanSetModes(s))
                Place(Tile("\uE7FC", "Game preset", st => ProfileOn(st) ? "On" : "Off", () => SetProfile(!ProfileOn(_state)), null));
            // The controller as mouse and keyboard in the app behind Game Bar.
            if (s.Obj("desk") != null)
                Place(Tile("\uE962", "Desktop controls", st => DesktopOn(st) ? "On" : "Off", ToggleDesktop, "desk"));
            return grid;
        }

        private string GfxValue(JsonObject st, string what)
        {
            var g = Gfx(st, what);
            return !g.Supported ? "Not available" : g.On ? "On" : "Off";
        }

        /// <summary>
        /// A quick tile that changes on A (steps to the next value, or turns on or off); Menu (or a right click) opens its
        /// options sheet, where it has one. It dims while <paramref name="enabled"/> says it doesn't apply.
        /// </summary>
        private Button Tile(string glyph, string label, Func<JsonObject, string> value, Action press, string sheet, Func<JsonObject, bool> enabled = null)
        {
            var view = NewTile(glyph, label, bar: false);
            var b = view.Button;
            b.Click += (o, e) => { if (_state != null) press(); };
            if (sheet != null)
            {
                b.RightTapped += (o, e) => { if (_state != null) OpenSheet(sheet); e.Handled = true; };
                _tileSheets[b] = sheet;
            }
            _updaters.Add(st =>
            {
                view.Value.Text = Loc.T(value(st));
                b.Opacity = enabled == null || enabled(st) ? 1 : Dimmed;
            });
            return b;
        }

        /// <summary>
        /// A quick tile for a value from 0 to 100 (brightness, volume) with a bar under it: A takes hold of it, Left / Right
        /// change it by <paramref name="step"/> (knocking against the ends), A or B let go. With touch or a mouse,
        /// pressing on the bar and dragging sets the value there.
        /// </summary>
        private Button SliderTile(string glyph, string label, string key, Func<JsonObject, int?> get, int step, Func<int, string> format, Action<int> set)
        {
            var view = NewTile(glyph, label, bar: true);
            int Current() => Pending(key) as int? ?? get(_state) ?? 50;
            void SetTo(int v)
            {
                if (v == Current()) return;
                Hold(key, v);
                set(v);
                Apply(_state);
            }
            void Change(int d)
            {
                int cur = Current();
                int v = Math.Max(0, Math.Min(100, cur + d));
                if (v == cur) { Bump(view.Value, d); return; }
                SetTo(v);
            }
            Grabbable(view.Button, view.Bar, (x, width) => SetTo((int)Math.Round(Math.Max(0, Math.Min(1, x / width)) * 100)), dir => Change(dir * step), view.Held);
            _holdable[view.Button] = () => _state != null;
            _updaters.Add(st =>
            {
                int? v = Pending(key) as int? ?? get(st);
                view.Value.Text = v is int x ? format(x) : "—";
                ScaleTo(view.Fill, (v ?? 0) / 100.0);
                view.Button.Opacity = v.HasValue ? 1 : Dimmed;
            });
            return view.Button;
        }

        /// <summary>The way to the rarer settings, under the tiles: a card-style row whose A opens them in a sheet.</summary>
        private Button MoreRow()
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(RowName("More settings"));
            var chev = new FontIcon { Glyph = "\uE76C", FontSize = TypeRamp.Label, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chev, 1);
            g.Children.Add(chev);
            var b = TileButton(g, new Thickness(14, 8, 14, 8));
            b.MinHeight = RowHeight;
            b.VerticalContentAlignment = VerticalAlignment.Center;
            AutomationProperties.SetName(b, Loc.T("More settings"));
            b.Click += (o, e) => { if (_state != null) OpenSheet("more"); };
            return b;
        }

        private void ToggleRefresh()
        {
            var d = _state?.Obj("disp");
            var rates = d?.Arr("rates")?.Select(x => (int)x.GetNumber()).ToList() ?? new List<int>();
            if (rates.Count < 2) return;
            int cur = d.Int("hz") ?? rates[0];
            int next = cur == rates.Max() ? rates.Min() : rates.Max();
            Bridge.Send(Bridge.Cmd("display").With("hz", next));
        }

        // ── Power ───────────────────────────────────────────────────────

        /// <summary>The other device control apps Scarlett reports running (G-Helper...); empty from an older Scarlett.</summary>
        private static List<string> AlsoRunning(JsonObject s) =>
            s?.Arr("also")?.Where(x => x.ValueType == JsonValueType.String).Select(x => x.GetString()).ToList() ?? new List<string>();

        /// <summary>Whatever has the device while Scarlett doesn't: Armoury Crate, or an app run in its place (G-Helper...).</summary>
        private static string Owner(JsonObject s)
        {
            string owner = s?.Str("owner");
            return string.IsNullOrEmpty(owner) ? "Armoury Crate" : owner; // an older Scarlett doesn't say
        }

        private double Fraction(int watts) => (watts - MinWatts) / (double)(MaxWatts - MinWatts);

        /// <summary>
        /// The Power tile, full width at the top: LT · Power · RT across its head, the mode large with a mark per mode (the
        /// one in use lit in the accent), then the watts between ‹ › and the power limit's track: a dot where each preset mode
        /// sits, one at the last Manual watts, and a knob at the watts in force. LT / RT step the mode from anywhere. A holds
        /// the tile: Left / Right then change the watts 1 W at a time (switching to Manual), A or B let go. With touch or a
        /// mouse, pressing on the track sets the watts there, and a tap elsewhere on its left or right half steps the mode.
        /// While another app controls performance the tile names it, and A opens the choice to hand control to Scarlett.
        /// </summary>
        private Button PowerTile()
        {
            var head = new Grid();
            var lt = SmallGlyph("LT");
            lt.HorizontalAlignment = HorizontalAlignment.Left;
            var rt = SmallGlyph("RT");
            rt.HorizontalAlignment = HorizontalAlignment.Right;
            head.Children.Add(lt);
            head.Children.Add(new TextBlock
            {
                Text = Loc.T("Power"), FontSize = TypeRamp.BodySmall, FontWeight = FontWeights.SemiBold, Foreground = Soft,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            });
            head.Children.Add(rt);

            var mode = new TextBlock
            {
                Text = "—", FontSize = TypeRamp.Title, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis,
            };
            var marks = new StackPanel { Orientation = Orientation.Horizontal, Spacing = MarkGap, HorizontalAlignment = HorizontalAlignment.Center };
            var markEls = new List<Border>();
            foreach (var id in QuickModes)
            {
                var mark = new Border { Width = MarkWidth, Height = TileBarHeight, CornerRadius = new CornerRadius(Shape.Pill(TileBarHeight)), Background = Mark };
                AutomationProperties.SetName(mark, Loc.T(Modes.First(m => m.Id == id).Label));
                markEls.Add(mark);
                marks.Children.Add(mark);
            }

            // "‹ 25 W ›": the chevrons say Left / Right change the watts, and light up while the tile is held.
            var watts = new TextBlock { Text = "—", FontSize = TypeRamp.Subtitle, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center };
            var less = Chevron("‹", TypeRamp.TitleSmall);
            var more = Chevron("›", TypeRamp.TitleSmall);
            var wattsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { less, watts, more } };

            var track = new Grid { Height = KnobSize + 2 };
            track.Children.Add(new Border { Height = TrackHeight, CornerRadius = new CornerRadius(Shape.Pill(TrackHeight)), Background = Track, VerticalAlignment = VerticalAlignment.Center });
            var fill = new Border
            {
                Height = TrackHeight, CornerRadius = new CornerRadius(Shape.Pill(TrackHeight)), Background = LightFill, VerticalAlignment = VerticalAlignment.Center,
                Scale = new System.Numerics.Vector3(0, 1, 1),
            };
            track.Children.Add(fill);
            Border Dot() => new Border
            {
                Width = DotSize, Height = DotSize, CornerRadius = new CornerRadius(Shape.Pill(DotSize)),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
            };
            var presets = Modes.Where(m => m.Watts > 0).ToList();
            var dots = presets.Select(_ => Dot()).ToList();
            foreach (var d in dots) track.Children.Add(d);
            // Manual's dot sits at the last Manual watts for this profile, so it moves as you adjust.
            var manualDot = Dot();
            track.Children.Add(manualDot);
            var knob = new Border
            {
                Width = KnobSize, Height = KnobSize, CornerRadius = new CornerRadius(Shape.Pill(KnobSize)), Background = LightFill,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed,
            };
            track.Children.Add(knob);

            // The power limit, hidden while another app controls performance; then other control apps, or who is in control.
            var limit = new StackPanel { Spacing = 4, Children = { wattsRow, track } };
            var note = new TextBlock
            {
                FontSize = TypeRamp.Label, Foreground = Muted, TextWrapping = TextWrapping.WrapWholeWords, TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center, Visibility = Visibility.Collapsed,
            };
            var content = new StackPanel { Spacing = 6, Children = { head, mode, marks, limit, note } };
            var b = TileButton(content, new Thickness(14, 8, 14, 12));
            AutomationProperties.SetName(b, Loc.T("Power"));

            int w = 0, manualW = 0;
            double X(double f) => KnobSize / 2 + Math.Max(0, track.ActualWidth - KnobSize) * Math.Max(0, Math.Min(1, f));
            // The knob and fill glide to new watts (once the user has changed something); the dots follow straight away.
            void Place()
            {
                double width = track.ActualWidth;
                if (width <= 0) return;
                double at = X(w > 0 ? Fraction(w) : 0);
                ScaleTo(fill, w > 0 ? at / width : 0);
                MoveTo(knob, at - KnobSize / 2);
                knob.Visibility = w > 0 ? Visibility.Visible : Visibility.Collapsed;
                for (int k = 0; k < dots.Count; k++)
                {
                    int level = LevelWatts(_state, presets[k].Id);
                    dots[k].Margin = new Thickness(X(Fraction(level)) - DotSize / 2, 0, 0, 0);
                    dots[k].Background = w > 0 && level <= w ? PageBack : Caption; // dark on the light fill
                }
                manualDot.Visibility = manualW > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (manualW > 0)
                {
                    manualDot.Margin = new Thickness(X(Fraction(manualW)) - DotSize / 2, 0, 0, 0);
                    manualDot.Background = w > 0 && manualW <= w ? PageBack : Caption;
                }
            }
            track.SizeChanged += (o, e) => Place();

            Grabbable(b, track, (x, width) =>
            {
                if (!CanSetModes(_state)) return;
                double f = (x - KnobSize / 2) / Math.Max(1, width - KnobSize);
                int to = (int)Math.Round(MinWatts + Math.Max(0, Math.Min(1, f)) * (MaxWatts - MinWatts));
                if (to != EditWatts(_state) || !EditManual(_state)) SetWatts(to, true);
            }, dir => { if (CanSetModes(_state)) NudgePower(dir, watts); }, on =>
            {
                less.Foreground = more.Foreground = on ? Accent : Caption;
                AccentRing(b, on);
            }, tap: at => StepMode(at < 0.5 ? -1 : 1), instead: () =>
            {
                if (CanSetModes(_state)) return false;
                OpenSheet("control");
                return true;
            });
            _holdable[b] = () => CanSetModes(_state);

            _updaters.Add(st =>
            {
                bool ours = st.Bool("scarlett") == true;
                var others = AlsoRunning(st);
                string also = others.Count > 0 ? Loc.F("Also running: {0}.", string.Join(", ", others)) : "";
                // Dynamic or Battery life (switched in Scarlett's menu): named, no mode lit, the limit in force as it moves.
                string way = ours ? WayOn(st) : null;
                mode.Text = !ours ? Owner(st) : way != null ? WayName(way) : Loc.T(Modes.First(x => x.Id == EditMode(st)).Label);
                marks.Visibility = limit.Visibility = ours ? Visibility.Visible : Visibility.Collapsed;
                note.Text = ours
                    ? (also.Length > 0 ? also + " " + (others.Count == 1 ? Loc.T("It can change what Scarlett sets.") : Loc.T("They can change what Scarlett sets.")) : "")
                    : Loc.T("In control of performance. A lets Scarlett control it instead.") + (also.Length > 0 ? " " + also : "");
                note.Visibility = note.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                string lit = ours && way == null ? EditMode(st) : null;
                for (int i = 0; i < QuickModes.Length; i++) markEls[i].Background = QuickModes[i] == lit ? Accent : Mark;
                w = way != null && st.Int("applied") is int applied && applied > 0 ? applied : EditWatts(st);
                manualW = LastManual(st);
                watts.Text = w > 0 ? w + " W" : "—"; // Windows mode: Windows sets the limit
                Place();
            });
            return b;
        }

        /// <summary>While held: one watt left or right, switching to Manual (from Windows mode it starts at 15 W).</summary>
        private void NudgePower(int dir, UIElement bumpOn)
        {
            int w = EditWatts(_state);
            int from = w > 0 ? w : 15;
            int to = Math.Max(MinWatts, Math.Min(MaxWatts, from + dir));
            if (to == from && w > 0) { Bump(bumpOn, dir); return; }
            SetWatts(to, true);
        }

        /// <summary>Pushed past an end: the value knocks against it and springs back.</summary>
        private static void Bump(UIElement el, int dir)
        {
            if (el == null) return;
            if (el.TranslationTransition == null) el.TranslationTransition = new Vector3Transition { Duration = Motion.Quick };
            el.Translation = new System.Numerics.Vector3(dir * 6, 0, 0);
            var timer = new DispatcherTimer { Interval = Motion.Quick };
            timer.Tick += (o, e) => { timer.Stop(); el.Translation = System.Numerics.Vector3.Zero; };
            timer.Start();
            ElementSoundPlayer.Play(ElementSoundKind.Hide);
        }

        // ── More settings ───────────────────────────────────────────────

        private int ChargeLimit(JsonObject st) => Pending("charge") as int? ?? st.Obj("sys")?.Int("charge") ?? 100;

        /// <summary>The device's charge limits as Scarlett sends them (sys.chargeChoices), or the Ally's.</summary>
        private int[] ChargeLimits
        {
            get
            {
                var limits = _state?.Obj("sys")?.Arr("chargeChoices")?.Where(x => x.ValueType == JsonValueType.Number).Select(x => (int)x.GetNumber()).ToArray();
                return limits != null && limits.Length > 0 ? limits : new[] { 60, 80, 100 };
            }
        }

        private void SetCharge(int v)
        {
            Hold("charge", v);
            Bridge.Send(Bridge.Cmd("charge").With("v", v));
            Apply(_state);
            if (_sheet != null) FillSheet();
        }

        private void StepCharge(int dir)
        {
            int i = Array.IndexOf(ChargeLimits, ChargeLimit(_state));
            int next = i < 0 ? ChargeLimits.Length - 1 : Math.Max(0, Math.Min(ChargeLimits.Length - 1, i + dir));
            if (next != i) SetCharge(ChargeLimits[next]);
        }

        /// <summary>
        /// A row in the More settings sheet: its name and value (kept current), then › where A opens its options. Left /
        /// Right change it in place where <paramref name="step"/> can; without options, A changes it too.
        /// </summary>
        private void MoreSetting(StackPanel list, string label, Func<JsonObject, string> value, Action<int> step, string sheet)
        {
            var g = new Grid { ColumnSpacing = 10 };
            foreach (var width in new[] { new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto })
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
            g.Children.Add(RowName(label));
            var val = new TextBlock { FontSize = TypeRamp.BodyLarge, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            Grid.SetColumn(val, 1);
            g.Children.Add(val);
            if (sheet != null)
            {
                var chev = new FontIcon { Glyph = "\uE76C", FontSize = TypeRamp.Label, Foreground = Muted, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(chev, 2);
                g.Children.Add(chev);
            }
            var b = Row(g);
            b.Tag = "chip";
            AutomationProperties.SetName(b, label);
            b.Click += (o, e) =>
            {
                if (sheet != null) OpenSheet(sheet);
                else step?.Invoke(1);
            };
            if (step != null)
                b.PreviewKeyDown += (o, e) =>
                {
                    switch (e.Key)
                    {
                        case VirtualKey.GamepadDPadLeft: case VirtualKey.GamepadLeftThumbstickLeft: case VirtualKey.Left:
                            step(-1); e.Handled = true; break;
                        case VirtualKey.GamepadDPadRight: case VirtualKey.GamepadLeftThumbstickRight: case VirtualKey.Right:
                            step(1); e.Handled = true; break;
                    }
                };
            Action<JsonObject> update = st => val.Text = Loc.T(value(st));
            update(_state);
            _sheetUpdaters.Add(update);
            list.Children.Add(b);
        }

        /// <summary>An action in the More settings sheet (Keyboard, Screenshot, Task Manager): icon, name, and A to run it.</summary>
        private void MoreAction(StackPanel list, string glyph, string label, string action)
        {
            var g = new Grid { ColumnSpacing = 12 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.TitleSmall, Foreground = Soft, VerticalAlignment = VerticalAlignment.Center });
            var name = RowName(label);
            Grid.SetColumn(name, 1);
            g.Children.Add(name);
            var b = Row(g);
            b.Tag = "chip";
            AutomationProperties.SetName(b, label);
            b.Click += (o, e) => Action_(action);
            list.Children.Add(b);
        }

        /// <summary>
        /// The rarer settings, as a list in a sheet: the display, cooling and boost, Lossless Scaling, stick lighting, the
        /// charge limit, then Windows tools. Each is left out where the device or Scarlett doesn't have it, as their tiles were.
        /// </summary>
        private void FillMoreSheet(JsonObject st)
        {
            SheetHeader("\uE713", "More settings");
            Sheet.Children.Add(Note("Left and Right change a setting here; A opens its options."));
            var list = new StackPanel { Spacing = CardRowGap };
            if (!DisplayLocked(st))
            {
                MoreSetting(list, "Resolution", s => CurrentResolution(s)?.H is int h ? h + "p" : "—", CycleResolution, "display");
                MoreSetting(list, "Refresh rate", s => (s.Obj("disp")?.Int("hz") ?? 0) + " Hz", _ => ToggleRefresh(), "display");
            }
            // Fan mode and CPU boost: Scarlett's only while it controls performance, each one choice for the device, not
            // per game. Only where Scarlett reports them.
            var sys = st.Obj("sys");
            if (CanSetModes(st) && sys?.Str("fanMode") != null)
                MoreSetting(list, "Fan mode", s => FanModeLabel(FanMode(s)), StepFanMode, "fan");
            if (CanSetModes(st) && sys?.Bool("boost") != null)
                MoreSetting(list, "CPU boost", s => Boost(s) ? "On" : "Off", _ => SetBoost(!Boost(_state)), "boost");
            if (st.Obj("lossless") != null)
                MoreSetting(list, "Lossless Scaling", LosslessValue, _ => LosslessScale(), "lossless");
            if (st.Obj("lighting") != null)
                MoreSetting(list, "Stick lighting", LightingValue, _ => ToggleLighting(), "lighting");
            if (st.Bool("supported") == true)
                MoreSetting(list, "Charge limit", s => ChargeLimit(s) + "%", StepCharge, "charge");
            Sheet.Children.Add(list);

            var tools = new StackPanel { Spacing = CardRowGap };
            MoreAction(tools, "\uE765", "Keyboard", "keyboard");
            MoreAction(tools, "\uE722", "Screenshot", "screenshot");
            MoreAction(tools, "\uE9F9", "Task Manager", "taskmgr");
            Sheet.Children.Add(new StackPanel { Spacing = CardRowGap, Children = { Caps("Tools"), tools } });
        }

        // ── Sheets ──────────────────────────────────────────────────────

        private static readonly (string Id, string Label)[] OverlayStyles = { ("off", "Off"), ("minimal", "Minimal"), ("row", "Row"), ("compact", "Compact"), ("full", "Full") };
        private static readonly (string Id, string Label)[] OverlayPositions = { ("top-left", "Top left"), ("top", "Top"), ("top-right", "Top right"), ("bottom-left", "Bottom left"), ("bottom-right", "Bottom right") };
        private static readonly (string Id, string Label)[] OverlayItems =
            {
                ("fps", "FPS"), ("framelimit", "Frame limit"), ("preset", "Game preset"), ("cpu", "CPU"), ("gpu", "GPU"), ("temp", "Temps"),
                ("clock", "Clock speed"), ("power", "Power limit"), ("apu", "APU power"), ("draw", "Total draw"), ("ram", "RAM"),
                ("vram", "Video memory"), ("bat", "Battery"), ("fan", "Fan"), ("frozen", "Frozen games"),
            };
        private string _overlayEdit; // which style's items the overlay sheet edits

        private static string OverlayName(string id) => Loc.T(OverlayStyles.FirstOrDefault(x => x.Id == id).Label ?? "Off");

        /// <summary>An overlay setting, preferring a change the widget just made.</summary>
        private object Ov(JsonObject st, string key)
        {
            var p = Pending("ov." + key);
            if (p != null) return p;
            return st?.Obj("ov")?.Str(key);
        }

        /// <summary>What an overlay style shows, preferring a change the widget just made.</summary>
        private List<string> OvItems(JsonObject st, string style) =>
            Pending("ov.items." + style) as List<string>
            ?? st?.Obj("ov")?.Obj("styleItems")?.Arr(style)?.Select(x => x.GetString()).ToList()
            ?? new List<string>();

        private void SendOverlay(string key, string value)
        {
            Hold("ov." + key, value);
            Bridge.Send(Bridge.Cmd("overlay").With(key, value));
            Apply(_state);
            if (_sheet == "overlay") FillSheet();
        }

        private void ToggleOverlayItem(string style, string item)
        {
            var next = new List<string>(OvItems(_state, style));
            if (!next.Remove(item)) next.Add(item);
            Hold("ov.items." + style, OverlayItems.Select(i => i.Id).Where(next.Contains).ToList());
            Bridge.Send(Bridge.Cmd("overlay").With("toggle", item).With("for", style));
            if (_sheet == "overlay") FillSheet();
        }

        private Control _sheetOpener;
        /// <summary>The More settings list, while one of its option sheets is open over it, and the row that opened that.</summary>
        private string _sheetBack, _sheetBackFocus;
        /// <summary>Keep the open sheet's values current (More settings' rows), as _updaters do the page's.</summary>
        private readonly List<Action<JsonObject>> _sheetUpdaters = new List<Action<JsonObject>>();

        private void OpenSheet(string id)
        {
            // From More settings an option sheet takes its place, and B goes back to the list (on the row it came from).
            if (_sheet == "more" && id != "more")
            {
                _sheetBack = _sheet;
                _sheetBackFocus = FocusManager.GetFocusedElement() is Control from ? AutomationProperties.GetName(from) : null;
            }
            else
            {
                if (_sheet == null) _sheetOpener = FocusManager.GetFocusedElement() as Control;
                _sheetBack = _sheetBackFocus = null;
            }
            _sheet = id;
            SheetHost.Visibility = Visibility.Visible;
            // Everything behind the sheet is off limits until it closes, so focus can't wander out of it.
            Scroll.IsEnabled = false;
            FillSheet();
            FindFirstButton(Sheet)?.Focus(FocusState.Programmatic);
        }

        /// <summary>
        /// B (or Done): an option sheet opened from More settings goes back to the list; otherwise, or with
        /// <paramref name="all"/>, the sheet closes and focus goes back to what opened it.
        /// </summary>
        private void CloseSheet(bool all = false)
        {
            if (_sheet == null) return;
            if (!all && _sheetBack != null)
            {
                string focus = _sheetBackFocus;
                _sheet = _sheetBack;
                _sheetBack = _sheetBackFocus = null;
                FillSheet();
                var row = SheetButtons(Sheet).FirstOrDefault(x => AutomationProperties.GetName(x) == focus) ?? FindFirstButton(Sheet);
                row?.Focus(FocusState.Keyboard);
                return;
            }
            _sheet = null;
            _sheetBack = _sheetBackFocus = null;
            _sheetUpdaters.Clear();
            SheetHost.Visibility = Visibility.Collapsed;
            Sheet.Children.Clear();
            Scroll.IsEnabled = true;
            // Back to the tile that opened it (if it's still there), so B returns you where you were.
            if (_sheetOpener != null && _sheetOpener.IsLoaded && _sheetOpener.Focus(FocusState.Keyboard)) { }
            else FindFirstFocusable(Body)?.Focus(FocusState.Keyboard);
            _sheetOpener = null;
        }

        /// <summary>Every button in the sheet, in order (to put focus back on the same one after the sheet is rebuilt).</summary>
        private static List<Button> SheetButtons(Panel p, List<Button> into = null)
        {
            into = into ?? new List<Button>();
            foreach (var c in p.Children)
            {
                if (c is Button b) into.Add(b);
                else if (c is Panel inner) SheetButtons(inner, into);
                else if (c is Border border && border.Child is Panel bp) SheetButtons(bp, into);
                else if (c is ContentControl cc && cc.Content is Panel cp) SheetButtons(cp, into);
            }
            return into;
        }

        private static bool IsInside(DependencyObject d, DependencyObject ancestor)
        {
            for (var p = d; p != null; p = VisualTreeHelper.GetParent(p))
                if (p == ancestor) return true;
            return false;
        }

        /// <summary>The visible, focusable control under root with this accessible name (tiles, rows and sliders all have one).</summary>
        private static Control FindByName(DependencyObject root, string name)
        {
            int n = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < n; i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is Control c && c.IsEnabled && c.IsTabStop && c.Visibility == Visibility.Visible && AutomationProperties.GetName(c) == name) return c;
                if (FindByName(child, name) is Control found) return found;
            }
            return null;
        }

        private static Control FindFirstFocusable(Panel p)
        {
            foreach (var c in p.Children)
            {
                if (c is Control ctl && ctl.IsEnabled && ctl.IsTabStop && ctl.Visibility == Visibility.Visible) return ctl;
                if (c is Panel inner && FindFirstFocusable(inner) is Control found) return found;
            }
            return null;
        }

        private static Button FindFirstButton(Panel p)
        {
            foreach (var c in p.Children)
            {
                if (c is Button b && b.IsEnabled && b.Tag as string == "chip") return b;
                if (c is Panel inner && FindFirstButton(inner) is Button found) return found;
            }
            return null;
        }

        private void FillSheet()
        {
            // Rebuilding throws away the button you just pressed: remember where focus was, and put it back after.
            int focused = -1;
            if (FocusManager.GetFocusedElement() is Button had) focused = SheetButtons(Sheet).IndexOf(had);
            FillSheetContent();
            if (_sheet == null) return;
            var buttons = SheetButtons(Sheet).Where(b => b.IsEnabled).ToList();
            if (focused >= 0 && buttons.Count > 0) buttons[Math.Min(focused, buttons.Count - 1)].Focus(FocusState.Keyboard);
        }

        private void FillSheetContent()
        {
            Sheet.Children.Clear();
            _sheetUpdaters.Clear();
            var st = _state;
            if (st == null) { CloseSheet(all: true); return; }
            switch (_sheet)
            {
                case "more":
                    FillMoreSheet(st);
                    break;
                case "control":
                {
                    // Another app has performance: A on the Power tile opens this, the choice to let Scarlett control it.
                    SheetHeader("\uE7E8", "Power");
                    if (CanSetModes(st)) { Sheet.Children.Add(Note("Scarlett controls performance.")); break; }
                    string owner = Owner(st);
                    var others = AlsoRunning(st);
                    Sheet.Children.Add(Note(Loc.F("{0} is in control, so modes and game presets can't be set from here. Scarlett can take over power modes and game presets from it.", owner)
                        + (others.Count > 0 ? " " + Loc.F("Also running: {0}.", string.Join(", ", others)) : "")));
                    var take = Wide(TakeControlName, () =>
                    {
                        Bridge.Send(Bridge.Cmd("scarlettControl").With("on", true));
                        CloseSheet(all: true);
                    });
                    AutomationProperties.SetName(take, Loc.T(TakeControlName));
                    Sheet.Children.Add(take);
                    break;
                }
                case "overlay":
                {
                    SheetHeader("", "Performance overlay");
                    Sheet.Children.Add(Note("Drawn on top of the game by Scarlett, so it shows up in screenshots and recordings too."));
                    string fps = st.Obj("ov")?.Str("fps");
                    if (fps == "setup" || fps == "signin")
                    {
                        // An earlier setup still waiting for a sign-out is finished by the same button, at once.
                        Sheet.Children.Add(Note(fps == "setup"
                            ? "The frame counter needs a one-time setup: Windows asks for admin permission once."
                            : "Frame counter set up. Sign out and back in (or restart) to turn it on, or approve once more to turn it on now."));
                        Sheet.Children.Add(Wide("Set up frame counter", () => { Bridge.Send(Bridge.Cmd("fpsSetup")); SetError("Approve the admin prompt on screen…"); }));
                    }
                    string style = Ov(st, "style") as string ?? "off";
                    Group("Style", OverlayStyles.Select(x => Chip(x.Label, style == x.Id, () => SendOverlay("style", x.Id))));
                    string pos = Ov(st, "pos") as string ?? "top-right";
                    Group("Position", OverlayPositions.Select(x => Chip(x.Label, pos == x.Id, () => SendOverlay("pos", x.Id))));
                    string size = Ov(st, "size") as string ?? "M";
                    Group("Size", new[] { ("S", "Small"), ("M", "Medium"), ("L", "Large") }.Select(x => Chip(x.Item2, size == x.Item1, () => SendOverlay("size", x.Item1))));
                    // What each style shows: pick the style to edit (the current one first), then its items.
                    var editable = OverlayStyles.Where(x => x.Id != "off").ToArray();
                    if (_overlayEdit == null || _overlayEdit == "off") _overlayEdit = style != "off" ? style : "row";
                    Group("Edit what a style shows", editable.Select(x => Chip(x.Label, _overlayEdit == x.Id, () => { _overlayEdit = x.Id; FillSheet(); })));
                    var items = OvItems(st, _overlayEdit);
                    Group(Loc.F("{0} shows", OverlayName(_overlayEdit)), OverlayItems.Select(x => Chip(x.Label, items.Contains(x.Id), () => ToggleOverlayItem(_overlayEdit, x.Id))));
                    break;
                }
                case "gfx":
                {
                    SheetHeader("\uE740", "AMD graphics");
                    var rsr = Gfx(st, "rsr");
                    var fsr4 = Gfx(st, "fsr4");
                    var fg = Gfx(st, "framegen");
                    var ris = Gfx(st, "sharpen");
                    var frtc = st.Obj("gfx")?.Obj("frtc");
                    bool limits = frtc?.Bool("sup") == true;
                    if (!rsr.Supported && !fsr4.Supported && !fg.Supported && !ris.Supported && !limits)
                    {
                        Sheet.Children.Add(Note("These need an AMD Radeon graphics driver with ADLX support."));
                        break;
                    }
                    if (fsr4.Supported)
                    {
                        Sheet.Children.Add(Note("FSR 4.1 upgrades games made with FSR 3.1 or newer to AMD's FSR 4.1 upscaler, for a sharper picture. Turn on FSR in the game's own settings too. It can cost a few frames."));
                        Group("FSR 4.1", new[] { Chip("On", fsr4.On, () => SetGfx("fsr4", on: true)), Chip("Off", !fsr4.On, () => SetGfx("fsr4", on: false)) });
                    }
                    if (rsr.Supported)
                    {
                        Sheet.Children.Add(Note("RSR (Radeon Super Resolution) upscales games that run full screen at a lower resolution than the display. Lower the game's resolution, or change Resolution in More settings."));
                        Group("RSR", new[] { Chip("On", rsr.On, () => SetGfx("rsr", on: true)), Chip("Off", !rsr.On, () => SetGfx("rsr", on: false)) });
                        if (rsr.On) Group("RSR sharpness", Levels(rsr.Min, rsr.Max).Select(v => Chip(Percent(v, rsr.Min, rsr.Max) + "%", Near(rsr.Sharp, v, rsr.Min, rsr.Max), () => SetGfx("rsr", sharp: v))));
                    }
                    if (fg.Supported)
                        Group("Frame generation (AFMF)", new[] { Chip("On", fg.On, () => SetGfx("framegen", on: true)), Chip("Off", !fg.On, () => SetGfx("framegen", on: false)) });
                    if (ris.Supported)
                    {
                        Group("Image sharpening", new[] { Chip("On", ris.On, () => SetGfx("sharpen", on: true)), Chip("Off", !ris.On, () => SetGfx("sharpen", on: false)) });
                        if (ris.On) Group("Sharpening amount", Levels(ris.Min, ris.Max).Select(v => Chip(Percent(v, ris.Min, ris.Max) + "%", Near(ris.Sharp, v, ris.Min, ris.Max), () => SetGfx("sharpen", sharp: v))));
                    }
                    if (limits)
                    {
                        // The driver's frame rate limit, with the same caps the FPS limit tile steps through.
                        int cur = FrameLimit(st);
                        Group("Frame rate limit", FrameCaps(st).Select(v => Chip(v == 0 ? "Off" : v + " FPS", v == cur, () => SetFrameLimit(v))));
                    }
                    break;
                }
                case "fan":
                {
                    SheetHeader("", "Cooling");
                    Sheet.Children.Add(Note(st?.Obj("sys")?.Str("fanNote") ?? "Automatic follows the power limit. Silent, Balanced or Turbo keeps the fans on that profile at any limit."));
                    string cur = FanMode(st);
                    Group("Fan mode", FanModes.Select(x => Chip(x.Label, x.Id == cur, () => SetFanMode(x.Id))));
                    break;
                }
                case "desk":
                {
                    SheetHeader("\uE962", "Desktop controls");
                    string app = DesktopApp(st);
                    Sheet.Children.Add(Note(app.Length > 0 ? Loc.F("The controller works as a mouse and keyboard in {0}: the right stick moves the pointer, the left one scrolls. Hold Menu there to see the layout.", app) : Loc.T("The controller works as a mouse and keyboard: the right stick moves the pointer, the left one scrolls. Hold Menu there to see the layout.")));
                    bool on = DesktopOn(st);
                    Group(app.Length > 0 ? Loc.F("In {0}", app) : "Desktop controls", new[] { Chip("On", on, () => { if (!DesktopOn(_state)) ToggleDesktop(); }), Chip("Off", !on, () => { if (DesktopOn(_state)) ToggleDesktop(); }) });
                    break;
                }
                case "boost":
                {
                    SheetHeader("\uE945", "CPU boost");
                    Sheet.Children.Add(Note("Lets the processor run above its base clock. Off runs cooler and quieter, and saves battery."));
                    bool on = Boost(st);
                    Group("CPU boost", new[] { Chip("On", on, () => SetBoost(true)), Chip("Off", !on, () => SetBoost(false)) });
                    break;
                }
                case "lighting":
                {
                    SheetHeader("\uEA80", "Stick lighting");
                    var l = st.Obj("lighting");
                    if (l == null) { Sheet.Children.Add(Note("Scarlett can't set the stick lighting on this device.")); break; }
                    if (LightingHeldBy(st) is string held)
                    {
                        // As Settings → System → Stick lighting says it: Scarlett leaves the lights to that app.
                        Sheet.Children.Add(Note(l.Bool("heldInControl") == true
                            ? Loc.F("Set by {0}. Needs Scarlett performance control.", held)
                            : Loc.F("Set by {0}, which is running beside Scarlett.", held)));
                        break;
                    }
                    Sheet.Children.Add(Note(Loc.T("The light rings around the sticks.")
                        + (l.Bool("set") == false && Pending("lighting.on") == null ? " " + Loc.T("Left as it is until you change something here.") : "")));
                    bool on = (bool)Light(st, "on");
                    int level = (int)Light(st, "brightness");
                    string colour = (string)Light(st, "colour"), effect = (string)Light(st, "effect");
                    Group("Stick lighting", new[] { Chip("On", on, () => SetLighting("on", true)), Chip("Off", !on, () => SetLighting("on", false)) });
                    Group("Brightness", StickLevels.Select((x, i) => Chip(x, i + 1 == level, () => SetLighting("brightness", i + 1))));
                    if (!EffectUsesColour(effect)) Sheet.Children.Add(Note("Colour cycle and Rainbow choose their own colours."));
                    var colours = StickColours.Select(x => Swatch(Chip(x.Label, x.Id == colour, () => SetLighting("colour", x.Id)), x.R, x.G, x.B)).ToList();

                    bool isCustom = TryCustomColour(colour, out byte cr, out byte cg, out byte cb);
                    string lastCustom = (string)Light(st, "lastCustomColour");
                    if (!TryCustomColour(lastCustom, out cr, out cg, out cb))
                    {
                        lastCustom = CustomColourPrefix + "255,255,255";
                        cr = cg = cb = 255;
                    }

                    colours.Add(Swatch(Chip("Custom", isCustom, () => SetLighting("colour", lastCustom)), cr, cg, cb));
                    Group("Colour", colours);
                    Group("Effect", StickEffects.Select(x => Chip(x.Label, x.Id == effect, () => SetLighting("effect", x.Id))));
                    break;
                }
                case "lossless":
                {
                    SheetHeader("\uE9A6", "Lossless Scaling");
                    var l = st.Obj("lossless");
                    if (l == null) { Sheet.Children.Add(Note("Lossless Scaling wasn't found.")); break; }
                    var game = st.Obj("game")?.Str("name");
                    bool canPress = l.Bool("canPress") != false;
                    bool editable = l.Bool("editable") == true;
                    if (game == null) Sheet.Children.Add(Note("Start a game to use Lossless Scaling with it. Scarlett starts Lossless Scaling if it isn't running, goes back to the game and presses its shortcut."));
                    else if (!canPress) Sheet.Children.Add(Note(Loc.F("Scarlett can't press Lossless Scaling's shortcut ({0}). Set a letter, number or F key for it in Lossless Scaling.", l.Str("shortcut"))));
                    else
                    {
                        if (editable)
                        {
                            int fg = LosslessFrameGen(st);
                            Sheet.Children.Add(Note(Loc.F("Frame generation for {0}. Each change restarts Lossless Scaling with it, which takes a few seconds. ", game)
                                + Loc.T("Its own frame counter is turned off: the overlay shows the game's frame rate and the one on screen.")));
                            Group("Frame generation", FrameGens.Select(x => Chip(Times(x), x == fg, () => SetLosslessFrameGen(x))));
                            string now = LosslessValue(st);
                            if (now == Loc.T("Couldn't close it") || now == Loc.T("Settings not changed") || now == Loc.T("Didn't start") || now == Loc.T("Game wasn't in front"))
                                Sheet.Children.Add(Note(now));
                        }
                        else Sheet.Children.Add(Note("Scarlett can't change Lossless Scaling's settings file, so choose frame generation in its own window. Open Lossless Scaling once, then try again."));
                        Sheet.Children.Add(Note(Loc.F("Scale this game presses its shortcut ({0}) with its settings as they are, for upscaling. Choose again to stop.", l.Str("shortcut"))));
                        Sheet.Children.Add(Wide("Scale this game", LosslessScalePlain, primary: !editable));
                    }
                    if (game != null)
                    {
                        bool auto = Pending("lossless.scaleOnStart") as bool? ?? l.Bool("scaleOnStart") == true;
                        Group(Loc.F("Scale when {0} starts", game), new[] { Chip("On", auto, () => SetScaleOnStart(true)), Chip("Off", !auto, () => SetScaleOnStart(false)) });
                    }
                    // Driver frame generation on top of Lossless Scaling's generates frames twice over (as the in-game menu warns).
                    if (Gfx(st, "framegen").On)
                        Sheet.Children.Add(Note("AMD Fluid Motion Frames is on as well. Generating frames with both at once usually looks worse: turn one of them off."));
                    Sheet.Children.Add(Wide("Open Lossless Scaling", () => { CloseSheet(all: true); Bridge.Send(Bridge.Cmd("lossless").With("op", "open")); }, primary: false));
                    break;
                }
                case "display":
                {
                    SheetHeader("", "Display");
                    var d = st.Obj("disp");
                    string cur = d?.Int("w") + "x" + d?.Int("h");
                    var modes = d?.Arr("modes")?.Select(x => x.GetString()).ToList() ?? new List<string>();
                    Group("Resolution", modes.Select((m, i) => Chip(m.Replace("x", " × ") + (i == 0 ? " " + Loc.T("(native)") : ""), m == cur, () =>
                    {
                        var p = m.Split('x');
                        Bridge.Send(Bridge.Cmd("display").With("w", int.Parse(p[0])).With("h", int.Parse(p[1])).With("hz", d.Int("hz") ?? 0));
                        CloseSheet();
                    }, wide: true)));
                    var rates = d?.Arr("rates")?.Select(x => (int)x.GetNumber()).ToList() ?? new List<int>();
                    Group("Refresh rate", rates.Select(r => Chip(r + " Hz", r == d.Int("hz"), () => { Bridge.Send(Bridge.Cmd("display").With("hz", r)); CloseSheet(); })));
                    break;
                }
                case "charge":
                {
                    SheetHeader("", "Battery care");
                    Sheet.Children.Add(Note(st?.Obj("sys")?.Str("chargeNote") ?? "Stops charging at this level to keep the battery healthy when you play plugged in."));
                    int cur = ChargeLimit(st);
                    Group("Charge limit", ChargeLimits.Reverse().Select(v => Chip(v + "%", v == cur, () => SetCharge(v))));
                    break;
                }
            }
        }

        /// <summary>Five evenly spaced values across a driver range (for sharpness chips).</summary>
        private static int[] Levels(int min, int max) => Enumerable.Range(0, 5).Select(i => min + (max - min) * i / 4).ToArray();

        private static int Percent(int v, int min, int max) => max > min ? (int)Math.Round(100.0 * (v - min) / (max - min)) : 0;

        private static bool Near(int current, int level, int min, int max) => Math.Abs(current - level) <= Math.Max(1, (max - min) / 8);

        /// <summary>A sheet's title, as the in-game menu's pickers have it, with Done (B) at its end for touch and the mouse.</summary>
        private void SheetHeader(string glyph, string title)
        {
            var g = new Grid();
            g.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new FontIcon { Glyph = glyph, FontSize = TypeRamp.TitleSmall, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = Loc.T(title), FontSize = TypeRamp.Title, FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center },
                },
            });
            var done = Ring(new Button
            {
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Height = SheetDoneHeight, CornerRadius = new CornerRadius(Shape.RadiusMedium),
                Background = ChipBack, Foreground = Text, BorderThickness = new Thickness(0), Padding = new Thickness(6, 0, 10, 0),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { HintGlyph("B"), new TextBlock { Text = Loc.T("Done"), FontSize = TypeRamp.BodySmall, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center } },
                },
            }, outside: true);
            done.Click += (o, e) => CloseSheet();
            g.Children.Add(done);
            Sheet.Children.Add(g);
        }

        private const double SheetDoneHeight = 32, ChoiceHeight = 40, ChoiceWidth = 113, WideChoiceWidth = 150, ChoiceGap = 6, WideHeight = 44, SwatchSize = 12;

        /// <summary>A labelled set of choices, wrapping across the sheet.</summary>
        private void Group(string label, IEnumerable<Button> chips)
        {
            var list = chips.ToList();
            bool wide = list.Any(c => c.Tag as string == "chip" && (c.Content as string)?.Length > 12);
            var wrap = new VariableSizedWrapGrid { Orientation = Orientation.Horizontal, ItemHeight = ChoiceHeight, ItemWidth = wide ? WideChoiceWidth : ChoiceWidth };
            foreach (var c in list) wrap.Children.Add(c);
            Sheet.Children.Add(new StackPanel { Spacing = CardRowGap, Children = { Caps(label), wrap } });
        }

        /// <summary>A choice, as the in-game menu's choice bars draw them: the one in use on the light selection fill (its ring in the accent).</summary>
        private static Button Chip(string label, bool on, Action pick, bool wide = false)
        {
            var b = Ring(new Button
            {
                Content = Loc.T(label), Tag = "chip", HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch, Margin = new Thickness(0, 0, ChoiceGap, ChoiceGap),
                CornerRadius = new CornerRadius(Shape.RadiusMedium), FontSize = TypeRamp.BodySmall, FontWeight = FontWeights.SemiBold, Padding = new Thickness(6, 0, 6, 0),
                Background = on ? Paint(Palette.Selection) : ChipBack, Foreground = on ? Ink : Text, BorderThickness = new Thickness(0),
            }, outside: true);
            AccentRing(b, on);
            b.Click += (o, e) => pick();
            return b;
        }

        /// <summary>A chip with a dot of its colour before the label (the stick lighting palette).</summary>
        private static Button Swatch(Button chip, byte r, byte g, byte b)
        {
            var label = chip.Content as string;
            chip.Content = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 7, HorizontalAlignment = HorizontalAlignment.Center,
                Children =
                {
                    new Border
                    {
                        Width = SwatchSize, Height = SwatchSize, CornerRadius = new CornerRadius(Shape.Pill(SwatchSize)), BorderBrush = Caption, BorderThickness = new Thickness(1),
                        Background = Paint(Color.FromArgb(0xFF, r, g, b)), VerticalAlignment = VerticalAlignment.Center, // tokens: local (the lighting colour itself, as the app's palette)
                    },
                    new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center },
                },
            };
            AutomationProperties.SetName(chip, label);
            return chip;
        }

        /// <summary>A full-width action button: the light fill of Scarlett's main buttons for the main action, like "Set up frame counter".</summary>
        private static Button Wide(string label, Action click, bool primary = true)
        {
            var b = Ring(new Button
            {
                Content = Loc.T(label), Tag = "chip", HorizontalAlignment = HorizontalAlignment.Stretch, Height = WideHeight, CornerRadius = new CornerRadius(Shape.RadiusLarge),
                Background = primary ? Paint(Palette.ButtonPrimary) : SecondaryBack, Foreground = primary ? Ink : Text,
                FontSize = TypeRamp.Body, FontWeight = FontWeights.SemiBold, BorderThickness = new Thickness(0),
            }, outside: true);
            AccentRing(b, primary);
            b.Click += (o, e) => click();
            return b;
        }

        // ── Small pieces ────────────────────────────────────────────────

        /// <summary>A section label in small capitals, as the in-game menu titles its cards.</summary>
        private static TextBlock Caps(string text) => new TextBlock
        {
            Text = Loc.T(text).ToUpperInvariant(), FontSize = TypeRamp.Label, FontWeight = FontWeights.Bold, CharacterSpacing = TypeRamp.OverlineSpacing,
            Foreground = Muted, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        private static TextBlock Note(string text) => new TextBlock { Text = Loc.T(text), TextWrapping = TextWrapping.WrapWholeWords, Foreground = Muted, FontSize = TypeRamp.BodySmall, Margin = new Thickness(0, 0, 0, 2) };
    }

    /// <summary>
    /// Texts for the widget in the user's language. T returns the English text it is given, unless Windows' first
    /// preferred language is Spanish and the text is in the table below. F is T with {0}, {1} filled in.
    /// Short on purpose: the widget has little room, as in English.
    /// </summary>
    internal static class Loc
    {
        private static readonly bool Spanish = DetectSpanish();

        private static bool DetectSpanish()
        {
            try
            {
                foreach (var tag in global::Windows.System.UserProfile.GlobalizationPreferences.Languages)
                    return tag.StartsWith("es", StringComparison.OrdinalIgnoreCase);
            }
            catch { }
            return false;
        }

        public static string T(string en)
        {
            if (!Spanish || string.IsNullOrEmpty(en)) return en;
            string es;
            return Es.TryGetValue(en, out es) ? es : en;
        }

        public static string F(string en, params object[] args)
        {
            try { return string.Format(T(en), args); }
            catch (FormatException) { return string.Format(en, args); }
        }

        private static readonly Dictionary<string, string> Es = new Dictionary<string, string>
        {
            ["Windows"] = "Windows",
            ["Silent"] = "Silencioso",
            ["Performance"] = "Rendimiento",
            ["Turbo"] = "Turbo",
            ["Manual"] = "Manual",
            ["Automatic"] = "Automático",
            ["Red"] = "Rojo",
            ["Orange"] = "Naranja",
            ["Yellow"] = "Amarillo",
            ["Green"] = "Verde",
            ["Cyan"] = "Cian",
            ["Blue"] = "Azul",
            ["Purple"] = "Morado",
            ["Pink"] = "Rosa",
            ["White"] = "Blanco",
            ["Custom"] = "A medida",
            ["Static"] = "Fijo",
            ["Breathing"] = "Respiración",
            ["Colour cycle"] = "Ciclo color",
            ["Rainbow"] = "Arcoíris",
            ["Low"] = "Bajo",
            ["Medium"] = "Medio",
            ["High"] = "Alto",
            [" · charging"] = " · cargando",
            [" · {0} left"] = " · quedan {0}",
            ["Battery life"] = "Duración bat.",
            ["Dynamic"] = "Dinámico",
            ["Off"] = "Desact.",
            ["On"] = "Act.",
            ["Not available"] = "No disp.",
            ["Couldn't close it"] = "No se cerró",
            ["Settings not changed"] = "Sin cambios",
            ["Didn't start"] = "No inició",
            ["Game wasn't in front"] = "Juego no activo",
            ["Can't press its shortcut"] = "Sin atajo",
            ["Asked to scale"] = "Escalado pedido",
            ["Looked scaled already"] = "Ya escalado",
            ["Running"] = "Activo",
            ["Not running"] = "Inactivo",
            ["Use Scarlett performance control"] = "Usar control de Scarlett",
            ["Scarlett isn't running or hasn't answered yet. The Command Center works together with the Scarlett app."] = "Scarlett no se está ejecutando o aún no ha respondido. Command Center funciona junto con la app Scarlett.",
            ["Power"] = "Energía",
            ["Select"] = "Elegir",
            ["Options"] = "Opciones",
            ["Adjust"] = "Ajustar",
            ["Done"] = "Hecho",
            ["Hold"] = "Mantener",
            ["Brightness"] = "Brillo",
            ["Volume"] = "Volumen",
            ["Overlay"] = "Superpos.",
            ["RSR"] = "RSR",
            ["FSR 4.1"] = "FSR 4.1",
            ["AFMF"] = "AFMF",
            ["FPS limit"] = "Límite FPS",
            ["Game preset"] = "Preajuste",
            ["Desktop controls"] = "Escritorio",
            ["More settings"] = "Más ajustes",
            ["Also running: {0}."] = "También en ejecución: {0}.",
            ["It can change what Scarlett sets."] = "Puede cambiar lo que fija Scarlett.",
            ["They can change what Scarlett sets."] = "Pueden cambiar lo que fija Scarlett.",
            ["In control of performance. A lets Scarlett control it instead."] = "Controla el rendimiento. A deja que lo controle Scarlett.",
            ["Left and Right change a setting here; A opens its options."] = "Izquierda y Derecha cambian un ajuste aquí; A abre sus opciones.",
            ["Resolution"] = "Resolución",
            ["Refresh rate"] = "Frec. actualiz.",
            ["Fan mode"] = "Modo ventilador",
            ["CPU boost"] = "Turbo de CPU",
            ["Lossless Scaling"] = "Lossless Scaling",
            ["Stick lighting"] = "Luces sticks",
            ["Charge limit"] = "Límite de carga",
            ["Keyboard"] = "Teclado",
            ["Screenshot"] = "Captura",
            ["Task Manager"] = "Adm. tareas",
            ["Tools"] = "Herramientas",
            ["Minimal"] = "Mínimo",
            ["Row"] = "Fila",
            ["Compact"] = "Compacto",
            ["Full"] = "Completo",
            ["Top left"] = "Arriba izq.",
            ["Top"] = "Arriba",
            ["Top right"] = "Arriba der.",
            ["Bottom left"] = "Abajo izq.",
            ["Bottom right"] = "Abajo der.",
            ["FPS"] = "FPS",
            ["CPU"] = "CPU",
            ["GPU"] = "GPU",
            ["Temps"] = "Temp.",
            ["APU power"] = "Pot. APU",
            ["Total draw"] = "Consumo",
            ["RAM"] = "RAM",
            ["Battery"] = "Batería",
            ["Fan"] = "Ventilador",
            ["Scarlett controls performance."] = "Scarlett controla el rendimiento.",
            ["{0} is in control, so modes and game presets can't be set from here. Scarlett can take over power modes and game presets from it."] = "{0} tiene el control, así que aquí no se pueden cambiar los modos ni los preajustes de juego. Scarlett puede tomar de ahí el control de los modos de energía y los preajustes.",
            ["Performance overlay"] = "Superpos. rendimiento",
            ["Drawn on top of the game by Scarlett, so it shows up in screenshots and recordings too."] = "Scarlett lo dibuja sobre el juego, así que sale también en capturas y grabaciones.",
            ["The frame counter needs a one-time setup: Windows asks for admin permission once."] = "El contador de fotogramas necesita una configuración única: Windows pide permiso de administrador una vez.",
            ["Frame counter set up. Sign out and back in (or restart) to turn it on, or approve once more to turn it on now."] = "Contador de fotogramas configurado. Cierra sesión y vuelve a entrar (o reinicia) para activarlo, o aprueba una vez más para activarlo ya.",
            ["Set up frame counter"] = "Configurar contador FPS",
            ["Approve the admin prompt on screen…"] = "Aprueba el aviso de administrador en pantalla…",
            ["Style"] = "Estilo",
            ["Position"] = "Posición",
            ["Size"] = "Tamaño",
            ["Small"] = "Pequeño",
            ["Large"] = "Grande",
            ["Edit what a style shows"] = "Editar qué muestra cada estilo",
            ["{0} shows"] = "Qué muestra {0}",
            ["AMD graphics"] = "Gráficos AMD",
            ["These need an AMD Radeon graphics driver with ADLX support."] = "Necesitan un controlador gráfico AMD Radeon con compatibilidad ADLX.",
            ["FSR 4.1 upgrades games made with FSR 3.1 or newer to AMD's FSR 4.1 upscaler, for a sharper picture. Turn on FSR in the game's own settings too. It can cost a few frames."] = "FSR 4.1 mejora los juegos hechos con FSR 3.1 o posterior al escalador FSR 4.1 de AMD, para una imagen más nítida. Activa también FSR en los ajustes del propio juego. Puede costar algunos fotogramas.",
            ["RSR (Radeon Super Resolution) upscales games that run full screen at a lower resolution than the display. Lower the game's resolution, or change Resolution in More settings."] = "RSR (Radeon Super Resolution) escala los juegos que se ejecutan a pantalla completa con una resolución inferior a la de la pantalla. Baja la resolución del juego o cambia Resolución en Más ajustes.",
            ["RSR sharpness"] = "Nitidez RSR",
            ["Frame generation (AFMF)"] = "Gen. fotogramas (AFMF)",
            ["Image sharpening"] = "Nitidez de imagen",
            ["Sharpening amount"] = "Cantidad de nitidez",
            ["Frame rate limit"] = "Límite de FPS",
            ["Cooling"] = "Refrigeración",
            ["Automatic follows the power limit. Silent, Performance or Turbo keeps the fans on that profile at any limit."] = "Automático sigue el límite de potencia. Silencioso, Rendimiento o Turbo mantienen los ventiladores en ese perfil con cualquier límite.",
            ["The controller works as a mouse and keyboard in {0}: the right stick moves the pointer, the left one scrolls. Hold Menu there to see the layout."] = "El mando funciona como ratón y teclado en {0}: el stick derecho mueve el puntero y el izquierdo desplaza. Mantén Menu ahí para ver la disposición.",
            ["The controller works as a mouse and keyboard: the right stick moves the pointer, the left one scrolls. Hold Menu there to see the layout."] = "El mando funciona como ratón y teclado: el stick derecho mueve el puntero y el izquierdo desplaza. Mantén Menu ahí para ver la disposición.",
            ["In {0}"] = "En {0}",
            ["Lets the processor run above its base clock. Off runs cooler and quieter, and saves battery."] = "Deja que el procesador funcione por encima de su reloj base. Desactivado va más fresco y silencioso, y ahorra batería.",
            ["Scarlett can't set the stick lighting on this device."] = "Scarlett no puede definir las luces de los sticks en este dispositivo.",
            ["Set by {0}. Needs Scarlett performance control."] = "Definido por {0}. Necesita el control de rendimiento de Scarlett.",
            ["Set by {0}, which is running beside Scarlett."] = "Definido por {0}, que se ejecuta junto a Scarlett.",
            ["The light rings around the sticks."] = "Los anillos de luz alrededor de los sticks.",
            ["Left as it is until you change something here."] = "Se queda como está hasta que cambies algo aquí.",
            ["Colour cycle and Rainbow choose their own colours."] = "Ciclo color y Arcoíris eligen sus propios colores.",
            ["Colour"] = "Color",
            ["Effect"] = "Efecto",
            ["Lossless Scaling wasn't found."] = "No se encontró Lossless Scaling.",
            ["Start a game to use Lossless Scaling with it. Scarlett starts Lossless Scaling if it isn't running, goes back to the game and presses its shortcut."] = "Inicia un juego para usar Lossless Scaling con él. Scarlett inicia Lossless Scaling si no se está ejecutando, vuelve al juego y pulsa su atajo.",
            ["Scarlett can't press Lossless Scaling's shortcut ({0}). Set a letter, number or F key for it in Lossless Scaling."] = "Scarlett no puede pulsar el atajo de Lossless Scaling ({0}). Define una letra, un número o una tecla F para él en Lossless Scaling.",
            ["Frame generation for {0}. Each change restarts Lossless Scaling with it, which takes a few seconds. "] = "Generación de fotogramas para {0}. Cada cambio reinicia Lossless Scaling con él, lo que tarda unos segundos. ",
            ["Its own frame counter is turned off: the overlay shows the game's frame rate and the one on screen."] = "Su propio contador de fotogramas se desactiva: la superposición muestra la tasa de fotogramas del juego y la que hay en pantalla.",
            ["Frame generation"] = "Gen. fotogramas",
            ["Scarlett can't change Lossless Scaling's settings file, so choose frame generation in its own window. Open Lossless Scaling once, then try again."] = "Scarlett no puede cambiar el archivo de ajustes de Lossless Scaling, así que elige la generación de fotogramas en su propia ventana. Abre Lossless Scaling una vez y vuelve a intentarlo.",
            ["Scale this game presses its shortcut ({0}) with its settings as they are, for upscaling. Choose again to stop."] = "Escalar este juego pulsa su atajo ({0}) con sus ajustes tal como están, para escalar. Elige de nuevo para detener.",
            ["Scale this game"] = "Escalar este juego",
            ["Scale when {0} starts"] = "Escalar al iniciar {0}",
            ["AMD Fluid Motion Frames is on as well. Generating frames with both at once usually looks worse: turn one of them off."] = "AMD Fluid Motion Frames también está activado. Generar fotogramas con ambos a la vez suele verse peor: desactiva uno de ellos.",
            ["Open Lossless Scaling"] = "Abrir Lossless Scaling",
            ["Display"] = "Pantalla",
            ["(native)"] = "(nativa)",
            ["Battery care"] = "Cuidado de batería",
            ["Stops charging at this level to keep the battery healthy when you play plugged in."] = "Deja de cargar en este nivel para cuidar la batería cuando juegas enchufado.",
        };
    }
}
