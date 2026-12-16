using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // The game page's Performance strip: the game's preset as a row of small tiles between the buttons and About, in
    // the Command Center tiles' look (an icon and a name, the value large, a line under it). Which tiles show is
    // GamePerformanceStrip's, the cursor along them GamePageViewModel's; this draws them, fills in their values and
    // does what A and X do on them. A opens the Game preset editor (≡ Options' panels: GamePresetRequested) at the
    // tile's row; X on a power tile switches its way in place. Values are read without asking a driver or the display
    // (GamePresets.SeenForSummary, DynamicTargetSeen, AmdGraphics.LastShown), so drawing the strip again on every change
    // costs nothing.
    internal sealed partial class GamePageSurface
    {
        /// <summary>A tile of the strip, as drawn: its frame, icon, name, value and the line under the value.</summary>
        private sealed class PerformanceTileView
        {
            public required Border Frame;
            public required FontIcon Icon;
            public required TextBlock Name, Value, Sub;
        }

        /// <summary>
        /// A tile of the strip was pressed: the Game preset editor for the game, at that row (≡ Options' panels open it,
        /// GameOptionsPanels.OpenGamePreset).
        /// </summary>
        internal event Action<Game, PresetRow>? GamePresetRequested;

        private readonly Dictionary<string, PerformanceTileView> _performanceTiles = new();
        /// <summary>The layout places the strip (a theme's own game page may not: then the page has none).</summary>
        private bool _placesPerformance;
        private GamePerformanceState _performance = GamePerformanceState.None;
        /// <summary>What the strip was last drawn from: a refresh with the same leaves it be.</summary>
        private string? _performanceFrom;
        private TextBlock? _performanceTag, _performanceLine;
        private Border? _performanceTagPill;
        private StackPanel? _performanceRow;
        /// <summary>
        /// Counts GamePresets.Changed: a press on the strip that changed the preset (which raises it, drawing the strip
        /// again) doesn't draw it a second time.
        /// </summary>
        private int _presetChanges;

        private StackPanel GpPerformance => _ui.GpPerformance;

        /// <summary>
        /// The strip's tiles registered on gamepage.performance.tile, and the strip itself (its heading and its row), made
        /// once; whether the layout places it. Called by the constructor.
        /// </summary>
        private void BuildPerformanceStrip(LayoutPlan layout)
        {
            _placesPerformance = GamePageLayout.PlacesPerformance(layout);
            GamePerformanceTile<Border> Tile(string id, string glyph, string name, bool way = false)
            {
                var view = NewPerformanceTile(glyph, name);
                _performanceTiles[id] = view;
                view.Frame.Tapped += (_, _) => PressPerformanceTile(id);
                return new GamePerformanceTile<Border>(view.Frame, () => PressPerformanceTile(id), way ? () => CyclePerformanceWay(id) : null);
            }
            GamePerformanceStrip.AddBuiltInTiles(_registry, ShellContributions.GamePagePerformanceTiles,
                Tile(GamePerformanceStrip.Preset, "", L10n.Get("GamePreset")),
                Tile(GamePerformanceStrip.Battery, "", L10n.Get("OnBattery"), way: true),
                Tile(GamePerformanceStrip.Plugged, "", L10n.Get("PluggedIn"), way: true),
                Tile(GamePerformanceStrip.FrameLimit, "", L10n.Get("GamePageFrameLimit")),
                Tile(GamePerformanceStrip.Display, "", L10n.Get("Display")),
                Tile(GamePerformanceStrip.Graphics, "", L10n.Get("Graphics")),
                Tile(GamePerformanceStrip.FanCpu, "", L10n.Get("GamePageFanCpu")));

            // The heading: PERFORMANCE, the tag (game preset on, or normal settings) and, at the right, whose they are.
            var heading = new Grid { ColumnSpacing = 10 };
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.Children.Add(new TextBlock
            {
                Text = L10n.Get("GamePagePerformanceHeading"), FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold,
                CharacterSpacing = TypeRamp.OverlineSpacing, Foreground = new SolidColorBrush(Palette.TextTertiary), VerticalAlignment = VerticalAlignment.Center,
            });
            _performanceTag = new TextBlock { FontSize = TypeRamp.Caption, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing, VerticalAlignment = VerticalAlignment.Center };
            _performanceTagPill = new Border { Height = 20, Padding = new Thickness(8, 0, 8, 0), CornerRadius = Shape.PillCorner(20), Child = _performanceTag, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(_performanceTagPill, 1);
            heading.Children.Add(_performanceTagPill);
            _performanceLine = new TextBlock
            {
                FontSize = TypeRamp.BodySmall, Foreground = new SolidColorBrush(Palette.TextTertiary), TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(_performanceLine, 2);
            heading.Children.Add(_performanceLine);
            _performanceRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Metrics.GamePage.StripTileGap };
            GpPerformance.Children.Clear();
            GpPerformance.Children.Add(heading);
            GpPerformance.Children.Add(_performanceRow);
            GpPerformance.SizeChanged += (_, _) => FitPerformanceTiles();

            if (!_placesPerformance) return;
            // A preset changed anywhere (≡ Options, Command Center, Settings), or the settings a summary reads came in.
            Action changed = () =>
            {
                _presetChanges++;
                if (_model.IsOpen) RefreshPerformance();
            };
            _host.Lifetime.On(() => GamePresets.Changed += changed, () => GamePresets.Changed -= changed, "GamePresets.Changed (game page)");
        }

        /// <summary>The loading screen took the page: the strip steps aside with the description and the media (Refresh brings it back).</summary>
        private void HidePerformance()
        {
            GpPerformance.Visibility = Visibility.Collapsed;
            FitShortPage();
            _model.ShowPerformance(Array.Empty<(string, Action)>());
            _performanceFrom = null;
            _performanceInView = null;
        }

        /// <summary>A tile as the Command Center draws its tiles, smaller: the icon and name at the top, the value large, a line under it.</summary>
        private static PerformanceTileView NewPerformanceTile(string glyph, string name)
        {
            var icon = new FontIcon { Glyph = glyph, FontSize = TypeRamp.Label, Foreground = new SolidColorBrush(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center };
            var title = new TextBlock
            {
                Text = name, FontSize = TypeRamp.Label, FontWeight = TypeRamp.SemiBold, Foreground = new SolidColorBrush(Palette.TextSecondary),
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, VerticalAlignment = VerticalAlignment.Center,
            };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { icon, title } };
            var value = new TextBlock { FontSize = TypeRamp.Subtitle, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
            var sub = new TextBlock { FontSize = TypeRamp.Caption, Foreground = new SolidColorBrush(Palette.TextTertiary), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 };
            var frame = new Border
            {
                Height = Metrics.GamePage.StripTileHeight, Padding = new Thickness(10, 5, 10, 5), CornerRadius = Shape.CornerLarge,
                BorderThickness = Shape.FocusRingThickness, BorderBrush = NoRing,
                Child = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { head, value, sub } },
            };
            return new PerformanceTileView { Frame = frame, Icon = icon, Name = title, Value = value, Sub = sub };
        }

        /// <summary>
        /// What the strip is for now: the game the copy picked is, when it is one of the library's and not an app, the
        /// layout places the strip, and neither the download nor the loading screen is in its way; its preset; and what
        /// this device can set, as last read (until the first read is in, power and the frame rate limit only).
        /// </summary>
        private GamePerformanceState PerformanceState()
        {
            if (!_placesPerformance || !_model.IsOpen || _host.Launching || CurrentJob != null) return GamePerformanceState.None;
            if (CurrentCopy?.Game is not Game g || g.IsApp) return GamePerformanceState.None;
            var choices = GamePresets.SeenForSummary()?.Choices;
            // The driver's frame rate limit as last read, never read here: this runs on every refresh of the strip (the
            // page opening, its details loading, every preset change, each step in the editor), and a stale read of ADLX
            // costs a frame or more at a low power limit. Until the summaries' first read is in, the tile is absent; that
            // read raises GamePresets.Changed, which draws the strip again with it.
            bool frameLimit = !DeviceProfile.IsLivingRoom && AmdGraphics.LastShown.FrameLimit.Supported;
            return new GamePerformanceState(g, GamePresets.InForceHere, GamePresets.IsOn(g), GamePresets.Saved(g) != null,
                GamePresetEditor.PowerRows, frameLimit, choices?.Modes != null, choices?.Rsr == true, choices?.Fsr4 == true,
                choices?.FrameGen == true, choices?.CpuBoost == true, choices?.FanModes != null);
        }

        /// <summary>
        /// The strip drawn again for the page as it is: which tiles show and in what order (the registry's), their values,
        /// the heading, and the model's list (the cursor stays on the same tile, or goes back to the buttons with none).
        /// </summary>
        private void RefreshPerformance()
        {
            _performance = PerformanceState();
            var tiles = GamePerformanceStrip.Tiles(_registry, ShellContributions.GamePagePerformanceTiles, _performance);
            GpPerformance.Visibility = tiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            FitShortPage();
            _model.ShowPerformance(tiles);
            if (tiles.Count == 0)
            {
                _performanceFrom = null;
                return;
            }
            var g = _performance.Game!;
            var values = tiles.Select(t => (t.Id, Text: PerformanceValue(t.Id, g))).ToList();
            var from = string.Join("\n", values.Select(v => v.Id + "\t" + v.Text)) + "\n" + _performance + Palette.Accent + Palette.TextStrong;
            if (from == _performanceFrom) return;
            _performanceFrom = from;

            bool on = _performance.On;
            _performanceTag!.Text = L10n.Get(on ? "GamePageTagPresetOn" : "GamePageTagNormal");
            _performanceTag.Foreground = new SolidColorBrush(on ? Palette.Accent : Palette.TextSecondary);
            _performanceTagPill!.Background = new SolidColorBrush(on ? Palette.Alpha(Palette.Accent, Theming.Opacity.Strong) : Palette.LightAt(Theming.Opacity.Fill));
            _performanceLine!.Text = on ? L10n.Format("GamePresetInForceWhile0", g.Name)
                : _performance.Saved ? L10n.Format("GamePagePresetOff0", g.Name) : L10n.Format("GamePageNoPreset0", g.Name);

            _performanceRow!.Children.Clear();
            _performanceInView = null; // the tiles were put in again: the picked one is brought into view once more
            foreach (var (id, text) in values)
            {
                if (!_performanceTiles.TryGetValue(id, out var view))
                {
                    // A plugin's tile: its element as it made it.
                    if (_registry.Find(ShellContributions.GamePagePerformanceTiles, id)?.Value.View is Border own) _performanceRow.Children.Add(own);
                    continue;
                }
                bool makesOne = id == GamePerformanceStrip.Preset && _performance.MakesOne;
                view.Name.Text = makesOne ? L10n.Get("GamePageMakeOne") : L10n.Get(TileNameKey(id));
                view.Name.Foreground = new SolidColorBrush(makesOne ? Palette.TextStrong : Palette.TextSecondary);
                view.Icon.Foreground = new SolidColorBrush(makesOne ? Palette.Accent : Palette.TextSecondary);
                view.Value.Text = text.Value;
                view.Value.Visibility = makesOne ? Visibility.Collapsed : Visibility.Visible;
                view.Sub.Text = text.Sub;
                view.Sub.MaxLines = makesOne ? 2 : 1;
                view.Sub.TextWrapping = makesOne ? TextWrapping.WrapWholeWords : TextWrapping.NoWrap;
                // What follows the normal settings is dimmed: every tile but Game preset's while the preset isn't on.
                bool dim = text.Normal || (!on && id != GamePerformanceStrip.Preset);
                view.Value.Foreground = new SolidColorBrush(dim ? Palette.TextTertiary : Palette.TextStrong);
                view.Frame.Background = new SolidColorBrush(makesOne ? Palette.Alpha(Palette.Accent, Theming.Opacity.Strong) : Palette.ShadeAt(Theming.Opacity.Pill));
                _performanceRow.Children.Add(view.Frame);
            }
            FitPerformanceTiles();
            UpdatePerformanceFocus();
        }

        private static string TileNameKey(string id) => id switch
        {
            GamePerformanceStrip.Preset => "GamePreset",
            GamePerformanceStrip.Battery => "OnBattery",
            GamePerformanceStrip.Plugged => "PluggedIn",
            GamePerformanceStrip.FrameLimit => "GamePageFrameLimit",
            GamePerformanceStrip.Display => "Display",
            GamePerformanceStrip.Graphics => "Graphics",
            _ => "GamePageFanCpu",
        };

        /// <summary>
        /// A built-in tile's value, the line under it, and whether it follows the normal settings (dimmed, "Normal" under
        /// it): the preset's values, on or off, as the editor shows them; for a game with none, the normal settings.
        /// </summary>
        private static (string Value, string Sub, bool Normal) PerformanceValue(string id, Game g)
        {
            var saved = GamePresets.Saved(g);
            bool on = saved?.On == true;
            var seen = GamePresets.SeenForSummary();
            var normal = seen?.Normal ?? new PresetValues();
            var usable = saved == null ? new PresetValues() : seen is { } read ? GamePresets.Usable(saved, read.Choices, read.Normal) : saved.Values;
            string normalTag = L10n.Get("GamePresetNormalTag");
            // Only with the preset on does a value follow the normal one (as the editor's tags say): off, all of it is.
            bool Follows(PresetRow row) => on && (GamePresetEdits.Follows(saved!, row)
                || !GamePresetEditor.IsPower(row) && GamePresetEdits.Follows(new GamePreset { FrameLimit = saved!.FrameLimit, Values = usable }, row));
            static string Join(string? a, string? b) => string.IsNullOrEmpty(a) ? b ?? "" : string.IsNullOrEmpty(b) ? a : a + " · " + b;
            static string OnOff(bool? value) => value == null ? "–" : L10n.Get(value.Value ? "On" : "Off");

            switch (id)
            {
                case GamePerformanceStrip.Preset:
                    if (saved == null) return ("", L10n.Get("GamePageMakeOneDetail"), false);
                    return (L10n.Get(on ? "On" : "Off"), L10n.Get(on ? "GamePageTileOwn" : "GamePageTileKept"), false);
                case GamePerformanceStrip.Battery:
                case GamePerformanceStrip.Plugged:
                {
                    var source = id == GamePerformanceStrip.Plugged ? PowerSource.Plugged : PowerSource.Battery;
                    bool inForce = saved == null;
                    var power = inForce ? GamePresets.PowerInForce(g, source) : GamePresets.PowerOf(g, source);
                    int fps = power.Way == PowerWay.Dynamic ? GamePresets.DynamicTargetSeen(g, source, inForce) : 0;
                    bool follows = Follows(id == GamePerformanceStrip.Plugged ? PresetRow.Plugged : PresetRow.Battery);
                    return (GamePresetText.PowerValue(power, fps), Join(GamePresetText.WayName(power.Way), follows ? normalTag : null), follows);
                }
                case GamePerformanceStrip.FrameLimit:
                {
                    int? limit = saved == null ? FrameRateLimits.Target(null, SettingsStore.Data.DefaultFrameLimit) : GamePresets.FrameLimitOf(g);
                    int fps = limit ?? AmdGraphics.FrameLimitSeen;
                    bool follows = Follows(PresetRow.FrameLimit);
                    return (fps > 0 ? L10n.Format("PowerWayFps0", fps) : L10n.Get("Off"), follows ? normalTag : "", follows);
                }
                case GamePerformanceStrip.Display:
                {
                    int hz = usable.RefreshRate ?? normal.RefreshRate ?? 0;
                    int w = usable.Width ?? normal.Width ?? 0, h = usable.Height ?? normal.Height ?? 0;
                    bool follows = Follows(PresetRow.Resolution) && Follows(PresetRow.RefreshRate);
                    return (hz > 0 ? $"{hz} Hz" : "–", Join(w > 0 ? $"{w}×{h}" : null, follows ? normalTag : null), follows);
                }
                case GamePerformanceStrip.Graphics:
                {
                    var features = new List<string>();
                    if (usable.Rsr ?? normal.Rsr ?? false) features.Add("RSR");
                    if (usable.Fsr4 ?? normal.Fsr4 ?? false) features.Add(L10n.Get("Fsr4Upscaling"));
                    if (usable.FrameGen ?? normal.FrameGen ?? false) features.Add("AFMF");
                    var can = seen?.Choices;
                    bool follows = (can?.Rsr != true || Follows(PresetRow.Rsr)) && (can?.Fsr4 != true || Follows(PresetRow.Fsr4))
                        && (can?.FrameGen != true || Follows(PresetRow.FrameGen));
                    return (features.Count > 0 ? string.Join(" · ", features) : L10n.Get("Off"), follows ? normalTag : "", follows);
                }
                case GamePerformanceStrip.FanCpu:
                {
                    bool fan = seen?.Choices.FanModes != null, cpu = seen?.Choices.CpuBoost == true;
                    bool? boost = usable.CpuBoost ?? normal.CpuBoost;
                    string value = fan ? GamePresetText.FanName(usable.FanMode ?? normal.FanMode) ?? "–" : OnOff(boost);
                    string? detail = fan && cpu && boost is bool b ? L10n.Format(b ? "GamePresetPartOn0" : "GamePresetPartOff0", L10n.Get("CpuBoost")) : null;
                    bool follows = (!fan || Follows(PresetRow.FanMode)) && (!cpu || Follows(PresetRow.CpuBoost));
                    return (value, Join(detail, follows ? normalTag : null), follows);
                }
                default:
                    return ("", "", false);
            }
        }

        /// <summary>
        /// The tiles share the strip's width up to their widest (about 156 pixels each), "Make one" wider than the others,
        /// so a device with every tile fits them across the page and one with few keeps them their size.
        /// </summary>
        private void FitPerformanceTiles()
        {
            if (_performanceRow == null || _performanceRow.Children.Count == 0) return;
            double width = GpPerformance.ActualWidth;
            if (width <= 0) return;
            int count = _performanceRow.Children.Count;
            bool makesOne = _performance.MakesOne;
            double gap = Metrics.GamePage.StripTileGap, wide = makesOne ? Metrics.GamePage.StripWideShare : 0;
            double each = Math.Min(Metrics.GamePage.StripTileMaxWidth, (width - gap * (count - 1)) / (count + wide));
            foreach (var (id, view) in _performanceTiles)
                view.Frame.Width = Math.Max(0, id == GamePerformanceStrip.Preset && makesOne ? each * (1 + wide) : each);
        }

        /// <summary>The description's height as the page markup gives it, before a short page took some.</summary>
        private double? _descriptionHeight;
        /// <summary>The media thumbnails' share of their size: smaller on a short page while the strip shows.</summary>
        private double _thumbScale = 1;

        /// <summary>
        /// On a short page (the Ally's 720) the strip and the description with the media would reach the buttons: while
        /// the strip shows there, the description is shorter (it scrolls) and the thumbnails smaller. Elsewhere, as before.
        /// </summary>
        private void FitShortPage()
        {
            _descriptionHeight ??= GpDescFrame.Height;
            double page = GamePageOverlay.ActualHeight;
            bool tight = GpPerformance.Visibility == Visibility.Visible && page > 0 && page < Metrics.GamePage.ShortPageHeight;
            GpDescFrame.Height = tight ? Metrics.GamePage.ShortDescriptionHeight : _descriptionHeight.Value;
            double scale = tight ? Metrics.GamePage.ShortMediaScale : 1;
            if (scale == _thumbScale) return;
            _thumbScale = scale;
            foreach (var frame in _mediaFrames)
                if (frame.Child is FrameworkElement inner)
                {
                    inner.Width = ThumbWidth * scale;
                    inner.Height = ThumbHeight * scale;
                }
        }

        /// <summary>
        /// The tile last brought into view while the cursor is on the strip (null: it isn't, or the strip was drawn again
        /// since): the page's focus is updated on every press and refresh, and an animated bring-into-view each time cost
        /// a layout pass for nothing while the tile stayed the same.
        /// </summary>
        private string? _performanceInView;

        /// <summary>The ring on the tile picked while the cursor is on the strip, and that tile brought into view when it changed.</summary>
        private void UpdatePerformanceFocus()
        {
            string? picked = _model.Zone == GamePageZone.Performance ? _model.PerformanceTile : null;
            foreach (var (id, view) in _performanceTiles)
                view.Frame.BorderBrush = id == picked ? RingBrush : NoRing;
            if (picked == _performanceInView) return;
            _performanceInView = picked;
            if (picked != null && _performanceTiles.TryGetValue(picked, out var focused))
                focused.Frame.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true });
        }

        /// <summary>
        /// A on a tile: the editor at its row; on "Make one", the game's preset made first (a copy of the normal settings,
        /// on, said with a notice) and then the editor.
        /// </summary>
        private void PressPerformanceTile(string id)
        {
            if (_performance.Game is not Game g || GamePerformanceStrip.RowOf(id, _performance) is not PresetRow row) return;
            if (id == GamePerformanceStrip.Preset && _performance.MakesOne)
            {
                int changes = _presetChanges;
                var change = GamePresets.SetOnFromHome(g, true);
                if (change.Error != null)
                {
                    _host.ShowToast(change.Error, NoticeKind.Error);
                    return;
                }
                if (change.TurnedOn) _host.ShowToast(L10n.Format("GamePresetOnFor0", g.Name));
                if (_presetChanges == changes) RefreshPerformance(); // GamePresets.Changed drew it already
            }
            GamePresetRequested?.Invoke(g, row);
        }

        /// <summary>
        /// X on a power tile: its way switched in place, Manual → Dynamic → Battery life (on battery only), as X does on
        /// the editor's power rows; a refusal as a toast, the preset made and turned on by it said.
        /// </summary>
        private void CyclePerformanceWay(string id)
        {
            if (_performance.Game is not Game g || GamePerformanceStrip.RowOf(id, _performance) is not PresetRow row) return;
            int changes = _presetChanges;
            if (GamePresetEditor.CycleWay(g, row) is not { } change) return;
            if (change.Error != null)
            {
                _host.ShowToast(change.Error, NoticeKind.Error);
                return;
            }
            if (change.TurnedOn) _host.ShowToast(L10n.Format("GamePresetOnFor0", g.Name));
            if (_presetChanges == changes) RefreshPerformance(); // GamePresets.Changed drew it already
        }

        /// <summary>X on the strip: the picked tile's way, when it has one. False: X does nothing here.</summary>
        private bool PerformanceWay()
        {
            if (_model.PerformanceTile is not string id) return false;
            if (_registry.Find(ShellContributions.GamePagePerformanceTiles, id)?.Value.Way is not Action way) return false;
            way();
            return true;
        }

        /// <summary>The picked tile switches its way with X (a power tile).</summary>
        private bool PerformanceTileHasWay =>
            _model.PerformanceTile is string id && _registry.Find(ShellContributions.GamePagePerformanceTiles, id)?.Value.Way != null;

        /// <summary>A Game preset editor changed a game's preset (GameOptionsPanels.GamePresetEdited): an open page of it follows.</summary>
        internal void GamePresetEdited(Game g)
        {
            if (_model.IsOpen && _performance.Game?.Key == g.Key) RefreshPerformance();
        }
    }
}
