using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using static Scarlett.Surfaces.GameMenuState;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The card's Command Center tab (Quick access beside a game or app, over Home and on the desktop): a board of quick
    /// tiles two across, each setting once, Normal (one column) or Wide (both), in the player's order
    /// (<see cref="CommandCenterBoard"/>, the model's <see cref="GameMenuViewModel.Board"/>). Menu edits it: A picks a tile
    /// up and the D-pad moves it, Y makes it Wide or Normal, X removes it, and a panel opens beside the card with every
    /// tile not on the board, under its heading, drawn as it is on the board; A on one of those adds it, and Reset to
    /// default (its last row) asks first. Menu again or B is done; the board is saved in the settings when the edit ends.
    /// The quick tiles' parts (one per ID, at either size) are here too: the full menu's Game tab draws the same tiles
    /// (BuildQuickTileGrid), Normal, as it always has.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        // The card's foot: its usual hints, those on Command Center (Menu edits), and those while the board is edited, the
        // cursor on the board or in the panel beside it (SidebarHints, ShowCardHints).
        private FrameworkElement? _cardHintsNormal, _cardHintsBoard, _cardHintsEdit, _cardHintsPanel;
        // Where the lines of hints sit, one over the other (SidebarHints); the two edit lines go in when first needed.
        private Grid? _cardHintsHost;
        // The board's tiles as last drawn (what shows where the card is), and which tile each of the board's items is.
        private IReadOnlyList<BoardTile> _boardShown = Array.Empty<BoardTile>();
        private readonly Dictionary<MenuItem, string> _boardKeys = new();
        // While the board is edited: the panel beside the card, its list (it follows the card's width), and what each of
        // its items is (a tile's ID, or the Reset to default row).
        private Border? _boardPanel;
        private StackPanel? _boardPanelList;
        private readonly Dictionary<MenuItem, string> _panelKeys = new();
        private const string ResetRowKey = "#reset";

        // ── The board, saved ────────────────────────────────────────────

        /// <summary>The board as the settings have it (none saved: the default; unknown tiles left out).</summary>
        private static IReadOnlyList<BoardTile> SavedCommandCenterBoard() =>
            CommandCenterBoard.Load(SettingsStore.Data.CommandCenterTiles?.Select(t => new BoardTile(t.Id ?? "", t.Wide ? TileSize.Wide : TileSize.Normal)));

        /// <summary>Save the board if it has been edited since it was loaded or last saved: the default is saved as nothing.</summary>
        private void SaveCommandCenterBoard()
        {
            if (_model.TakeBoardChange() is not { } board) return;
            SettingsStore.Data.CommandCenterTiles = CommandCenterBoard.ToSaved(board)?.Select(t => new CommandCenterTile { Id = t.Id, Wide = t.Wide }).ToList();
            SettingsStore.Save();
            DebugLogger.Log($"[GameMenu] Command Center board saved: {string.Join(", ", board.Select(t => t.Wide ? t.Id + " (wide)" : t.Id))}");
        }

        // ── The tab ─────────────────────────────────────────────────────

        /// <summary>
        /// The card's Command Center tab: its heading, the Game preset switch beside a library game, and the board; while
        /// it is edited, the panel of tiles to add beside the card. The Full menu row, where it is offered, comes after
        /// (FillMenuRows).
        /// </summary>
        private void BuildQuickPerformanceTab()
        {
            _boardKeys.Clear();
            string heading = TabName(MenuTab.Performance) + (_model.Editing ? " · " + L10n.Get("Editing") : "");
            var board = BuildCommandCenterBoard();
            var column = new StackPanel
            {
                Spacing = QuickTileGap, Width = MenuListWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 24),
                Children = { QuickTabHeading(heading) },
            };
            // Game preset sits above the board, not on it: it is never moved, resized or removed, and isn't offered to add.
            // Its item comes after the tiles', so the cursor still starts on the board's first tile; Up from the top row
            // reaches it, the D-pad going by where things are on screen (MoveSpatial). Left out while the board is edited.
            _menuPresetSwitchShown = _menuTileDevice is { } device && PresetSwitchShows(device);
            if (_menuPresetSwitchShown)
            {
                var (presetSwitch, drawPreset, presetWords) = NewGamePresetSwitch();
                column.Children.Add(presetSwitch);
                column.Children.Add(board);
                AddGamePresetItem(presetSwitch, drawPreset, presetWords);
            }
            else column.Children.Add(board);
            _menuList = column; // follows the sidebar's width (FitMenuList)
            _menuBody!.Children.Add(new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
            // After the board's items, so the cursor starts on the board and the panel's items follow its tiles.
            if (_model.Editing) ShowBoardPanel(_menuTileDevice ?? MenuTileDevice(_menuState));
        }

        /// <summary>
        /// The board part: the model's board as it shows where the card is, laid two across (LayTiles), each tile drawn by
        /// its ID at its size. While editing, A on a tile picks it up (MakeEditable).
        /// </summary>
        private Grid BuildCommandCenterBoard()
        {
            var device = MenuTileDevice(_menuState);
            var shown = _model.PickBoard(device, _model.Context);
            _menuTileIds = shown.Select(t => t.Id).ToList();
            _menuTileDevice = device;
            _menuTileContext = _model.Context;
            _boardShown = shown;
            _lsTileChoice = null; // a Lossless Scaling pick lasts while the board stands

            bool editing = _model.Editing;
            return LayTiles(shown, (item, id) =>
            {
                _boardKeys[item] = id;
                if (editing) MakeEditable(item, id);
            });
        }

        /// <summary>
        /// <paramref name="tiles"/> laid two across as the board lays them (CommandCenterBoard.Layout), each drawn by its ID
        /// at its size, each row as tall as its tallest tile: the board, and each heading's tiles in the edit panel.
        /// <paramref name="added"/> hears of each tile's item and ID.
        /// </summary>
        private Grid LayTiles(IReadOnlyList<BoardTile> tiles, Action<MenuItem, string> added)
        {
            var cells = CommandCenterBoard.Layout(tiles);
            var grid = new Grid { RowSpacing = QuickTileGap, ColumnSpacing = QuickTileGap, VerticalAlignment = VerticalAlignment.Top };
            for (int c = 0; c < CommandCenterBoard.Columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int r = 0; r < CommandCenterBoard.Rows(cells); r++)
            {
                double height = cells.Where(x => x.Row == r).Max(x => BoardTileHeight(x.Tile));
                grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(height) });
            }
            foreach (var cell in cells)
            {
                void Place(FrameworkElement el, int _)
                {
                    Grid.SetRow(el, cell.Row);
                    Grid.SetColumn(el, cell.Column);
                    Grid.SetColumnSpan(el, cell.Span);
                    grid.Children.Add(el);
                }
                if (AddBoardTile(cell.Tile, Place) is { } item) added(item, cell.Tile.Id);
            }
            return grid;
        }

        /// <summary>A tile's height on the board: the Wide Power tile has its watts under the mode; the rest a tile row's.</summary>
        private static double BoardTileHeight(BoardTile tile) =>
            tile.Id == GameMenuViewModel.PowerTile && tile.Wide ? Metrics.GameMenu.QuickPowerTileHeight : QuickTileHeight;

        /// <summary>One of the board's tiles, by its ID, at its size (null: an ID nothing draws).</summary>
        private MenuItem? AddBoardTile(BoardTile tile, Action<FrameworkElement, int> place)
        {
            if (tile.Id == GameMenuViewModel.PowerTile) return tile.Wide ? PowerSliderTile(place) : PowerTile(place, span: 1);
            return QuickTileSpecFor(tile.Id) is { } spec ? AddQuickTile(spec, tile.Wide, place) : null;
        }

        /// <summary>
        /// While editing, a tile doesn't change its setting: A (or a tap) picks it up or drops it, and its edge is a little
        /// brighter so the board reads as being arranged. The one picked up has the held look (green ring, ‹ ›).
        /// </summary>
        private void MakeEditable(MenuItem item, string id)
        {
            if (_tourMenuShowing) return;
            item.Activate = () => PickUpBoardTile(id);
            item.Adjust = null;
            item.Grab = false;
            item.Commit = null;
            DropWayControl(item);
            item.Idle = Paint(Palette.LightAt(Theming.Opacity.Stronger));
            if (_model.Carried == id) item.Grabbed?.Invoke(true);
        }

        /// <summary>The tile picked up while editing: drawn held, its ring green.</summary>
        private bool IsCarried(MenuItem item) =>
            _model.Carried is { } carried && _boardKeys.TryGetValue(item, out var key) && key == carried;

        // ── The tiles' parts ────────────────────────────────────────────

        /// <summary>
        /// What a quick tile shows and does, by its ID: its icon and name, its value (and a sample for the tour), a fraction
        /// for a value with a range, when it is dimmed, and either what Left / Right do while A holds it (a slider) or what A
        /// does, and what A does as it lets go of a held tile (a choice applied once picked: Lossless Scaling's frame
        /// generation). Each does what its settings row does. A Normal tile may carry a short note under its value while
        /// there is one (Note: null hides it).
        /// </summary>
        private sealed record QuickTileSpec(string Glyph, string Label, Func<JsonObject, string> Value, (string Value, double? Fraction) Sample,
            Func<JsonObject, double?>? Fraction = null, Func<JsonObject, bool>? Enabled = null, Action<int>? Grab = null, Action? Toggle = null,
            Action? Commit = null, Func<JsonObject, string?>? Note = null);

        /// <summary>The tile <paramref name="id"/>'s spec (the Power tile has its own parts: PowerTile, PowerSliderTile).</summary>
        private QuickTileSpec? QuickTileSpecFor(string id)
        {
            static string OnOff(bool on) => L10n.Get(on ? "On" : "Off");
            return id switch
            {
                GameMenuViewModel.BrightnessTile => new("", L10n.Get("Brightness"), st => MenuBrightness(st) is double b ? $"{b:0}%" : "—", ("60%", 0.6),
                    Fraction: st => MenuBrightness(st) / 100, Enabled: st => MenuBrightness(st) != null, Grab: MenuStepBrightness),
                GameMenuViewModel.VolumeTile => new("", L10n.Get("Volume"), st => MenuVolume(st) is double v ? $"{v:0}" : "—", ("50", 0.5),
                    Fraction: st => MenuVolume(st) / 100, Enabled: st => MenuVolume(st) != null, Grab: MenuStepVolume),
                GameMenuViewModel.OverlayTile => new("", L10n.Get("Overlay"), MenuOverlayStyleName, (L10n.Get("Off"), null), Toggle: MenuCycleOverlayStyle),
                GameMenuViewModel.RsrTile => new("", "RSR", _ => OnOff(AmdGraphics.Shown().Rsr.On), (OnOff(false), null), Toggle: MenuToggleRsr),
                GameMenuViewModel.Fsr4Tile => new("", "FSR 4.1", _ => OnOff(AmdGraphics.Shown().Fsr4.On), (OnOff(false), null), Toggle: MenuToggleFsr4),
                GameMenuViewModel.FrameGenTile => new("", "AFMF", _ => OnOff(AmdGraphics.Shown().FrameGen.On), (OnOff(false), null), Toggle: MenuToggleFrameGen),
                GameMenuViewModel.FrameLimitTile => new("", L10n.Get("FrameRateLimit"), st => MenuFrameLimitLabel(MenuFrameLimit(st)), ("60 FPS", null), Toggle: MenuPickFrameLimit,
                    Note: MenuFrameLimitNote),
                GameMenuViewModel.DesktopControlsTile => new("", L10n.Get("DesktopControls"), st => OnOff(Bool(Obj(st, "desk"), "on") == true), (OnOff(false), null), Toggle: MenuToggleDesktopControls),
                GameMenuViewModel.RefreshRateTile => new("", L10n.Get("RefreshRate"), st => Num(Obj(st, "disp"), "hz") is double hz ? $"{hz:0} Hz" : "—", ("120 Hz", null), Toggle: MenuPickRefreshRate),
                GameMenuViewModel.ResolutionTile => new("", L10n.Get("Resolution"), MenuResolutionLabel, ("1920 × 1080", null), Toggle: MenuPickResolution),
                GameMenuViewModel.RsrSharpnessTile => new("", L10n.Get("RSRSharpness"), _ => MenuRsrSharpnessLabel(), ("80%", 0.8),
                    Fraction: _ => MenuRsrSharpness() ?? 0, Enabled: _ => AmdGraphics.Shown().Rsr.On, Grab: MenuStepRsrSharpness),
                GameMenuViewModel.PowerDrawTile => new("", L10n.Get("PowerDrawNow"), st => Num(Obj(st, "m"), "draw") is double draw ? $"{draw:0.0} W" : "—", ("14.2 W", null)),
                GameMenuViewModel.CpuBoostTile => new("", L10n.Get("CpuBoost"), st => Bool(Obj(st, "sys"), "boost") is bool b ? OnOff(b) : "—", (OnOff(true), null),
                    Enabled: st => Bool(Obj(st, "sys"), "boost") != null, Toggle: MenuToggleCpuBoost),
                GameMenuViewModel.FanModeTile => new("", L10n.Get("FanMode"), st => L10n.Get(Services.Devices.Handheld.Current.Thermal?.KeyFor(Str(Obj(st, "sys"), "fanMode")) ?? FanProfiles.KeyFor(Str(Obj(st, "sys"), "fanMode"))), (L10n.Get("Automatic"), null),
                    Toggle: MenuCycleFanMode),
                GameMenuViewModel.ChargeLimitTile => new("", L10n.Get("ChargeLimit"), MenuChargeLimitLabel, ("80%", null), Toggle: MenuCycleChargeLimit),
                GameMenuViewModel.OverlayPositionTile => new("", L10n.Get("OverlayPosition"), MenuOverlayPositionName, (L10n.Get("TopRight"), null),
                    Enabled: MenuOverlayShowing, Toggle: MenuPickOverlayPosition),
                GameMenuViewModel.LosslessTile => LosslessTileSpec(),
                GameMenuViewModel.WifiTile or GameMenuViewModel.BluetoothTile or GameMenuViewModel.AirplaneModeTile
                    or GameMenuViewModel.WindowsSettingsTile => ConnectionTileSpec(id),
                // The built-in controls as they are now (held off for another controller or not); A turns them the other way for this connection.
                GameMenuViewModel.BuiltInControlsTile => new("\uE7FC", L10n.Get("BuiltInControls"), _ => OnOff(!ExternalControllerSwitch.BuiltInOff), (OnOff(false), null),
                    Toggle: ExternalControllerSwitch.Toggle),
                GameMenuViewModel.MicrophoneTile or GameMenuViewModel.KeyboardTile or GameMenuViewModel.RecordTile => ActionTileSpec(id),
                GameMenuViewModel.DiscordTile or GameMenuViewModel.DiscordMuteTile or GameMenuViewModel.DiscordDeafenTile
                    or GameMenuViewModel.DiscordOverlayTile => DiscordTileSpec(id),
                _ => null,
            };
        }

        /// <summary>
        /// A quick tile from its spec, put in place by <paramref name="place"/>: Normal, its name over its value (a thin
        /// bar under a value with a range); Wide, the same across both columns, or for a value with a range a slider (its
        /// name and value over a track with a thumb). A holds a slider (Left / Right change it, knocking against the ends;
        /// A or B let go); A runs the others.
        /// </summary>
        private MenuItem AddQuickTile(QuickTileSpec spec, bool wide, Action<FrameworkElement, int> place)
        {
            bool slider = wide && spec.Fraction != null && spec.Grab != null;
            var view = slider ? NewWideSliderTile(spec.Label, spec.Glyph) : NewMenuTile(spec.Label, spec.Glyph, bar: spec.Fraction != null, note: spec.Note != null && spec.Fraction == null);
            view.Holdable = spec.Grab != null;
            place(view.El, wide ? CommandCenterBoard.Columns : 1);
            // Knock against the end when the value can't go further, as the settings sliders do.
            Action<int>? step = spec.Grab == null ? null : dir =>
            {
                var before = _menuState is { } s0 ? spec.Value(s0) : null;
                spec.Grab(dir);
                ApplyMenuState();
                if (_menuState is { } s1 && before == spec.Value(s1)) SliderMotion.Bump((UIElement?)view.Track ?? view.Value, dir);
            };
            var item = AddItem(view.El, 1, 0, spec.Toggle, step, st =>
            {
                view.Value.Text = spec.Value(st);
                view.El.Opacity = spec.Enabled?.Invoke(st) ?? true ? 1 : 0.45;
                if (spec.Fraction != null) view.SetFraction(spec.Fraction(st));
                if (spec.Note != null) view.ShowNote(spec.Note(st));
            });
            item.Tile = true;
            item.Grab = spec.Grab != null;
            item.Grabbed = view.Held;
            item.Commit = spec.Commit;
            item.Idle = Paint(MenuTileEdge);
            item.Fit(view.Name);
            if (_tourMenuShowing)
            {
                view.Value.Text = spec.Sample.Value;
                view.SetFraction(spec.Sample.Fraction);
            }
            return item;
        }

        /// <summary>
        /// A Wide slider tile: its icon and name on the left of the top line and its value on the right (‹ › beside it while
        /// held), and under them a track whose fill and thumb show the value.
        /// </summary>
        private MenuTileView NewWideSliderTile(string label, string glyph)
        {
            var view = new MenuTileView { Sub = new TextBlock() };
            var head = new Grid { ColumnSpacing = 8 };
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.ColumnDefinitions.Add(new ColumnDefinition());
            head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            head.Children.Add(new FontIcon { Glyph = glyph, FontSize = TypeRamp.BodyLarge, Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Center });
            // One line with "…"; on the lit tile a name that doesn't fit scrolls.
            var name = new FitText
            {
                Overflow = TextOverflow.Scroll, VerticalAlignment = VerticalAlignment.Center,
                Block = { Text = label, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Foreground = Paint(Palette.TextSecondary) },
            };
            Grid.SetColumn(name, 1);
            head.Children.Add(name);
            view.Name = name;
            view.Value = new TextBlock { FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            view.Less = TileChevron("‹");
            view.More = TileChevron("›");
            var valueRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { view.Less, view.Value, view.More } };
            Grid.SetColumn(valueRow, 2);
            head.Children.Add(valueRow);

            var track = NewSliderTrack(view);
            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(head);
            Grid.SetRow(track, 2);
            content.Children.Add(track);
            view.El = new Border { CornerRadius = Shape.CornerXL, Padding = QuickTilePadding, Background = TileFill, Child = content };
            view.El.SizeChanged += (_, _) => view.Fit();
            return view;
        }

        /// <summary>
        /// A slider's track part for a tile: a bar with a fill that grows on the compositor and a thumb that slides along it
        /// (<see cref="MenuTileView.SetFraction"/> moves both).
        /// </summary>
        private static Grid NewSliderTrack(MenuTileView view)
        {
            double knob = Metrics.GameMenu.QuickSliderKnobSize, bar = Metrics.GameMenu.QuickSliderBarHeight;
            view.Fill = new Border
            {
                Height = bar, CornerRadius = Shape.PillCorner(bar), Background = Paint(Palette.OverlayLight), VerticalAlignment = VerticalAlignment.Center,
                Scale = new System.Numerics.Vector3(0, 1, 1), ScaleTransition = new Vector3Transition { Duration = Motion.Fast },
            };
            view.Knob = new Border
            {
                Width = knob, Height = knob, CornerRadius = Shape.PillCorner(knob), Background = Paint(Palette.OverlayLight),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                TranslationTransition = new Vector3Transition { Duration = Motion.Fast },
            };
            var track = new Grid
            {
                Height = knob,
                Children =
                {
                    new Border { Height = bar, CornerRadius = Shape.PillCorner(bar), Background = Paint(Palette.LightAt(Theming.Opacity.Strong)), VerticalAlignment = VerticalAlignment.Center },
                    view.Fill, view.Knob,
                },
            };
            view.Track = track;
            track.SizeChanged += (_, _) => view.PlaceKnob();
            return track;
        }

        /// <summary>
        /// The Power tile Wide, as the Command Center widget had it: "Power" between LT and RT, the mode large with its
        /// marks (LT / RT step it, as anywhere on the tab), and under them the power limit's watts (‹ › while held) over a
        /// slider. A holds the tile: Left / Right then change the watts 1 W at a time, which switches the mode to Manual
        /// (MenuStepManualWatts, as the Manual power limit row does), knocking against the model's lowest and highest. X
        /// switches the way of control (MenuCycleWay): in Dynamic or Battery life the mode names the way, the limit in
        /// force takes the marks' row, and the slider is the frame rate target (DynamicTarget.Lowest to the highest) or the
        /// time left (the shortest to the longest that can be asked for now), which Left / Right step. While another app
        /// controls performance it names that app and has no slider.
        /// </summary>
        private MenuItem PowerSliderTile(Action<FrameworkElement, int> place)
        {
            var view = new MenuTileView { Sub = new TextBlock(), Holdable = true };
            var mode = new TextBlock
            {
                FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            var marks = PowerModeMarks(out var light);
            var wayLine = PowerWayLine();
            view.Value = new TextBlock { FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.Bold, VerticalAlignment = VerticalAlignment.Center };
            view.Less = TileChevron("‹");
            view.More = TileChevron("›");
            var watts = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Center, Children = { view.Less, view.Value, view.More } };
            var track = NewSliderTrack(view);
            var limit = new StackPanel { Spacing = 2, Children = { watts, track } };
            var head = PowerTileHead();

            var content = new Grid { RowSpacing = 4 };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition());
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.Children.Add(head.Head);
            Grid.SetRow(mode, 1);
            content.Children.Add(mode);
            Grid.SetRow(marks, 2);
            content.Children.Add(marks);
            Grid.SetRow(wayLine, 2);
            content.Children.Add(wayLine);
            Grid.SetRow(limit, 4);
            content.Children.Add(limit);
            view.El = new Border { CornerRadius = Shape.CornerXL, Padding = QuickTilePadding, Background = TileFill, Child = content };
            view.El.SizeChanged += (_, _) => view.Fit();
            place(view.El, CommandCenterBoard.Columns);

            Action<int> step = dir =>
            {
                if (_menuState is not { } s0) return;
                var before = MenuModeLabel(s0);
                string way = MenuWay(s0);
                if (way == PowerWays.ManualId) MenuStepManualWatts(dir);
                else MenuStepWay(way, dir);
                if (_menuState is { } s1 && before == MenuModeLabel(s1)) SliderMotion.Bump(track, dir);
            };
            MenuItem? item = null;
            var wayHint = WayHint(() => item, head);
            var showWay = PowerWayShown(marks, wayLine);
            item = AddItem(view.El, 1, 0, null, step, st =>
            {
                bool ours = Bool(st, "scarlett") != false;
                string way = MenuWay(st);
                showWay(way);
                limit.Visibility = ours ? Visibility.Visible : Visibility.Collapsed;
                if (way == PowerWays.ManualId)
                {
                    string now = MenuMode(st);
                    int w = MenuWatts(st);
                    mode.Text = ours ? L10n.Get(MenuModes.First(x => x.Id == now).Key) : PowerService.OemSoftware;
                    light(ours ? now : null);
                    view.Value.Text = w > 0 ? $"{w} W" : "—";
                    view.SetFraction(w > 0 ? MenuManualShare(w) : 0);
                }
                else
                {
                    mode.Text = MenuWayName(way);
                    wayLine.Text = MenuWayLine(st, way);
                    view.Value.Text = MenuWayValue(st, way) ?? "—";
                    view.SetFraction(MenuWayShare(st, way) ?? 0);
                }
                wayHint(st);
            });
            item.Tile = true;
            item.Grab = true;
            item.Grabbed = view.Held;
            item.Idle = Paint(MenuTileEdge);
            AddWayControl(item, head);
            if (_tourMenuShowing)
            {
                mode.Text = L10n.Get("Performance");
                light("perf");
                view.Value.Text = "17 W";
                view.SetFraction(MenuManualShare(17));
            }
            return item;
        }

        // ── Game preset ─────────────────────────────────────────────────

        // Whether the Game preset switch is on the tab as last built: the state can say it should come or go (RefreshMenuState).
        private bool _menuPresetSwitchShown;

        /// <summary>The Game preset switch shows above the board on <paramref name="device"/>: beside a library game where Scarlett controls performance, not while the board is edited.</summary>
        private bool PresetSwitchShows(GameMenuDevice device) =>
            !_model.Editing && GameMenuEntries.ShowsPresetSwitch(new GameMenuTileContext(device, _menuTileContext));

        /// <summary>The game Game preset is for: the running game the state names, or the one the menu is over.</summary>
        private string MenuPresetGameName(JsonObject? st) => Str(Obj(st, "game"), "name") ?? _menuGame?.Name ?? "";

        /// <summary>
        /// The Game preset switch: across the card's width with the tiles' fill and corners, its icon, "Game preset" with the
        /// game's name under it, and at its end the switch the settings rows have (NewMenuSwitch). Draw shows the state.
        /// Words: the name and the game's, one line each with "…", scrolling while the switch is lit.
        /// </summary>
        private (Border El, Action<JsonObject> Draw, FitText[] Words) NewGamePresetSwitch()
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.Children.Add(new FontIcon { Glyph = "\uE7FC", FontSize = TypeRamp.BodyLarge, Foreground = Paint(MenuMuted), VerticalAlignment = VerticalAlignment.Center });
            var name = new FitText
            {
                Overflow = TextOverflow.Scroll,
                Block = { Text = L10n.Get("GamePreset"), FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold },
            };
            var game = new FitText
            {
                Overflow = TextOverflow.Scroll,
                Block = { Text = MenuPresetGameName(_menuState), FontSize = TypeRamp.BodySmall, Foreground = Paint(Palette.TextSecondary) },
            };
            var text = new StackPanel { Spacing = 1, VerticalAlignment = VerticalAlignment.Center, Children = { name, game } };
            Grid.SetColumn(text, 1);
            g.Children.Add(text);
            var track = NewMenuSwitch(out var set);
            track.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(track, 2);
            g.Children.Add(track);
            var el = new Border { CornerRadius = Shape.CornerXL, Padding = new Thickness(14, 10, 14, 10), Background = TileFill, Child = g };
            if (_tourMenuShowing) set(true);
            return (el, st =>
            {
                set(MenuPresetOn(st));
                if (MenuPresetGameName(st) is { Length: > 0 } now) game.Text = now;
            }, new[] { name, game });
        }

        /// <summary>The Game preset switch as an item of the tab: A (or a tap) turns it on or off (MenuToggleGamePreset).</summary>
        private void AddGamePresetItem(Border el, Action<JsonObject> draw, FitText[] words)
        {
            var item = AddItem(el, 0, 0, MenuToggleGamePreset, null, draw).Fit(words);
            item.Tile = true;
            item.Idle = Paint(MenuTileEdge);
            item.Title = L10n.Get("GamePreset");
            item.Detail = L10n.Format("GamePresetDescription0", MenuPresetGameName(_menuState));
        }

        /// <summary>A tile's name, as the log says it.</summary>
        private string BoardTileName(string id) => id switch
        {
            GameMenuViewModel.PowerTile => L10n.Get("Power"),
            GameMenuViewModel.LosslessTile => LosslessTileName, // named even with no game in front (its spec needs one)
            _ => QuickTileSpecFor(id)?.Label ?? id,
        };

        /// <summary>
        /// A row of the card's (Full menu, and the edit panel's Reset to default): an icon or glyph, then its name, on a
        /// faint fill. <paramref name="name"/>: one line with "…", scrolling on the lit row (for its item's Fit).
        /// </summary>
        private static Border QuickActionRow(FrameworkElement lead, string label, out FitText name)
        {
            var g = new Grid { ColumnSpacing = 10 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(lead);
            name = new FitText
            {
                Overflow = TextOverflow.Scroll, VerticalAlignment = VerticalAlignment.Center,
                Block = { Text = label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold },
            };
            Grid.SetColumn(name, 1);
            g.Children.Add(name);
            return new Border
            {
                CornerRadius = Shape.CornerLarge, Padding = new Thickness(14, 10, 14, 10),
                Background = Paint(Palette.LightAt(Theming.Opacity.Subtle)), Child = g,
            };
        }

        // ── Editing ─────────────────────────────────────────────────────

        /// <summary>
        /// Menu on Command Center: the board is edited and the panel of tiles to add opens beside the card. The cursor stays
        /// on the board's tile it was on, else goes to the board's first (from the Game preset switch, which hides), else to
        /// the panel's first when the board shows none.
        /// </summary>
        private void StartBoardEdit()
        {
            if (_tourMenuShowing || ThemePreview.Holds(PreviewGate.QuickAccessChange)) return;
            string? at = CursorKey(_boardKeys);
            if (!_model.StartEditing()) return;
            SetMenuGrab(null);
            DebugLogger.Log("[GameMenu] editing the Command Center board");
            ReadMicrophoneForBoardEdit();
            var device = _menuTileDevice ?? MenuTileDevice(_menuState);
            string? firstToAdd = _model.BoardPanel(device, _model.Context).SelectMany(g => g.Tiles).FirstOrDefault()?.Id;
            RedrawBoard(at, _boardShown.Count > 0 ? _boardShown[0].Id : null, firstToAdd, ResetRowKey);
        }

        /// <summary>
        /// Done (Menu again, or B): a tile picked up is dropped where it is, the panel closes and the board is saved
        /// (FillMenuRows). The cursor stays on the board's tile it was on, else goes to the board's first.
        /// </summary>
        private void FinishBoardEdit()
        {
            if (!_model.Editing) return;
            string? at = CursorKey(_boardKeys);
            _model.StopEditing();
            RedrawBoard(at, _boardShown.Count > 0 ? _boardShown[0].Id : null);
        }

        /// <summary>Reset to default (the panel's last row), after the menu's question.</summary>
        private void AskResetBoard() =>
            AskInMenu(L10n.Get("CommandCenterResetQuestion"), L10n.Get("CommandCenterResetDescription"), L10n.Get("Reset"), () =>
            {
                if (_model.EditBoard(_ => CommandCenterBoard.Reset())) RedrawBoard(ResetRowKey);
            });

        /// <summary>
        /// A (or a tap) on a tile in the panel: it goes at the board's end, at the size it takes when added, and leaves the
        /// panel. The cursor goes to the panel's next tile (the one before it when it was the last), or with none left to
        /// the tile on the board.
        /// </summary>
        private void AddFromBoardPanel(string id)
        {
            var device = _menuTileDevice ?? MenuTileDevice(_menuState);
            string? next = CommandCenterBoard.NextInPanel(_model.BoardPanel(device, _model.Context), id);
            if (!_model.EditBoard(b => CommandCenterBoard.Add(b, id))) return;
            DebugLogger.Log($"[GameMenu] Command Center: {BoardTileName(id)} added");
            RedrawBoard(next, id);
            // Microphone works from the moment it is added: the state has it while the board is edited, unless a read
            // from before the edit landed since; then it is read again now rather than at the next second.
            if (id == GameMenuViewModel.MicrophoneTile && MenuMicMuted(_menuState) == null) RefreshMenuState();
        }

        /// <summary>A (or a tap) on a tile while editing: pick it up, or drop it if it is the one picked up.</summary>
        private void PickUpBoardTile(string id)
        {
            var before = _model.Carried;
            _model.Carry(before == id ? null : id);
            foreach (var (item, key) in _boardKeys)
                if (key == before || key == _model.Carried) item.Grabbed?.Invoke(key == _model.Carried);
            UpdateMenuFocus();
        }

        /// <summary>
        /// The buttons while the board is edited. With a tile picked up the D-pad moves it (Left / Right a place, Up / Down a
        /// row) and A drops it. Otherwise the D-pad moves the cursor within the board or within the panel beside it: Right
        /// off the board's right-hand column goes into the panel, Left off the panel's left-hand column back to the board.
        /// A picks up the board's tile under the cursor, or adds the panel's (or runs Reset to default). Y makes the board's
        /// tile Wide or Normal, X removes it; Menu or B drop what is held and are done.
        /// </summary>
        private void BoardEditInput(PadButton b)
        {
            if (_menuItems.Count == 0) return;
            var cur = _menuItems[Math.Clamp(_model.Cursor, 0, _menuItems.Count - 1)];
            string? key = _boardKeys.TryGetValue(cur, out var k) ? k : null;
            string? target = _model.Carried ?? (key != null && CommandCenterBoard.Find(key) != null ? key : null);
            switch (b)
            {
                case PadButton.A:
                    if (_model.Carried != null) PickUpBoardTile(_model.Carried);
                    else ActivateMenuItem(cur);
                    UiSound.Play(ElementSoundKind.Invoke);
                    return;
                case PadButton.B or PadButton.Menu:
                    FinishBoardEdit();
                    UiSound.Play(b == PadButton.B ? ElementSoundKind.GoBack : ElementSoundKind.Invoke);
                    return;
                case PadButton.Y when target is { } resized:
                    if (_model.EditBoard(x => CommandCenterBoard.ToggleSize(x, resized))) RedrawBoard(resized);
                    UiSound.Play(ElementSoundKind.Invoke);
                    return;
                case PadButton.X when target is { } removed:
                {
                    // The cursor goes to the tile after it on the board (before it, at the end); with none left there, to
                    // the tile itself, back in the panel under its heading.
                    int i = _boardShown.ToList().FindIndex(t => t.Id == removed);
                    string next = i >= 0 && i + 1 < _boardShown.Count ? _boardShown[i + 1].Id : i > 0 ? _boardShown[i - 1].Id : removed;
                    if (_model.EditBoard(x => CommandCenterBoard.Remove(x, removed))) RedrawBoard(next, removed);
                    UiSound.Play(ElementSoundKind.Hide);
                    return;
                }
                case PadButton.Left or PadButton.Right or PadButton.Up or PadButton.Down:
                {
                    int dx = b == PadButton.Left ? -1 : b == PadButton.Right ? 1 : 0, dy = b == PadButton.Up ? -1 : b == PadButton.Down ? 1 : 0;
                    if (_model.Carried is not { } carried)
                    {
                        // Up and Down stay on the side the cursor is on: the bottom of the board doesn't fall into the panel.
                        bool inPanel = _panelKeys.ContainsKey(cur);
                        Func<MenuItem, bool> board = _boardKeys.ContainsKey, panel = _panelKeys.ContainsKey;
                        if (MoveSpatial(dx, dy, inPanel ? panel : board)) return;
                        if (dx == (inPanel ? -1 : 1)) MoveSpatial(dx, 0, inPanel ? board : panel);
                        return;
                    }
                    var shown = _boardShown;
                    bool moved = _model.EditBoard(x => dx != 0 ? CommandCenterBoard.MoveBy(x, shown, carried, dx) : CommandCenterBoard.MoveByRow(x, shown, carried, dy));
                    if (moved)
                    {
                        RedrawBoard(carried);
                        UiSound.Play(ElementSoundKind.Focus);
                    }
                    else if (dx != 0) SliderMotion.Bump(cur.El, dx); // at an end of the board
                    return;
                }
            }
        }

        /// <summary>What the cursor is on, by its key in <paramref name="keys"/> (the board's or the edit panel's), or null.</summary>
        private string? CursorKey(Dictionary<MenuItem, string> keys) =>
            _model.Cursor >= 0 && _model.Cursor < _menuItems.Count && keys.TryGetValue(_menuItems[_model.Cursor], out var key) ? key : null;

        /// <summary>
        /// The tab built again after an edit (the model has the board and what is picked up), the cursor on the first of
        /// <paramref name="focus"/> that is on it (a tile's ID, on the board or in the panel, or the Reset to default row;
        /// nulls are passed over) and in view.
        /// </summary>
        private void RedrawBoard(params string?[] focus)
        {
            FillMenuRows();
            foreach (var want in focus)
            {
                if (want == null) continue;
                int index = _menuItems.FindIndex(i => (_boardKeys.TryGetValue(i, out var key) ? key : _panelKeys.TryGetValue(i, out key) ? key : null) == want);
                if (index < 0) continue;
                _model.Run(GameMenuViewModel.Select, index);
                UpdateMenuFocus();
                var el = _menuItems[index].El;
                void Show(object sender, RoutedEventArgs e)
                {
                    el.Loaded -= Show;
                    el.StartBringIntoView(new BringIntoViewOptions { VerticalAlignmentRatio = 0.5 });
                }
                el.Loaded += Show;
                return;
            }
        }

        // ── The edit panel ──────────────────────────────────────────────

        /// <summary>
        /// The panel beside the card while the board is edited: a second card of the same look, as wide and as tall, a
        /// card's margin to its right. Under its title, every tile not on the board that shows here
        /// (GameMenuViewModel.BoardPanel), grouped under its heading and drawn as it is on the board (its live value, at the
        /// size it takes when added), then Reset to default. Built again with the tab; it fades in only when the edit
        /// starts, and Quick access's window widens to hold it (QuickWindowWidth).
        /// </summary>
        private void ShowBoardPanel(GameMenuDevice device)
        {
            _panelKeys.Clear();
            if (_tourMenuShowing || _menuSidebar is not { } card || card.Parent is not Panel host) return;
            bool fresh = _boardPanel == null;
            if (_boardPanel == null || !ReferenceEquals(_boardPanel.Parent, host))
            {
                // The card is new (the menu built again in place): the panel goes beside the new one.
                if (_boardPanel?.Parent is Panel old) old.Children.Remove(_boardPanel);
                var panel = new Border
                {
                    HorizontalAlignment = HorizontalAlignment.Left, Background = card.Background, BorderBrush = card.BorderBrush,
                    BorderThickness = card.BorderThickness, CornerRadius = card.CornerRadius,
                };
                if (fresh)
                {
                    panel.Opacity = 0;
                    panel.OpacityTransition = new ScalarTransition { Duration = SidebarSlide };
                    panel.Loaded += (_, _) => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => panel.Opacity = 1);
                }
                _boardPanel = panel;
                host.Children.Add(panel);
            }
            _boardPanel.Child = BoardPanelContent(device);
            PlaceBoardPanel();
            if (fresh) FitQuickWindowToBoard();
        }

        /// <summary>The edit panel's content: its title, then the headings with their tiles (or a line saying all are on the board), then Reset to default.</summary>
        private Grid BoardPanelContent(GameMenuDevice device)
        {
            var layout = new Grid { Padding = new Thickness(SidebarInset, 22, SidebarInset, 18) };
            layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition());
            layout.Children.Add(new TextBlock
            {
                Text = L10n.Get("CommandCenterAddTile"), FontSize = TypeRamp.TitleSmall, FontWeight = TypeRamp.Bold,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1, Margin = new Thickness(Shape.RadiusSmall, 0, 0, 10),
            });
            var column = new StackPanel { Spacing = BoardCardGap, Width = MenuListWidth, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 24) };
            var groups = _model.BoardPanel(device, _model.Context);
            foreach (var group in groups)
            {
                var tiles = LayTiles(group.Tiles, (item, id) =>
                {
                    _panelKeys[item] = id;
                    MakeAddable(item, id);
                });
                column.Children.Add(new StackPanel { Spacing = QuickTileGap, Children = { QuickTabHeading(TileCategoryName(group.Category)), tiles } });
            }
            if (groups.Count == 0)
                column.Children.Add(new TextBlock
                {
                    Text = L10n.Get("CommandCenterAllTilesAdded"), FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextSecondary),
                    TextWrapping = TextWrapping.WrapWholeWords, Margin = new Thickness(Shape.RadiusSmall, 0, 0, 0),
                });
            column.Children.Add(BoardResetRow());
            _boardPanelList = column;
            var scroll = new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden };
            Grid.SetRow(scroll, 1);
            layout.Children.Add(scroll);
            return layout;
        }

        /// <summary>A heading's name in the edit panel.</summary>
        private static string TileCategoryName(TileCategory category) => L10n.Get(category switch
        {
            TileCategory.Performance => "Performance",
            TileCategory.Display => "Display",
            TileCategory.Graphics => "Graphics",
            TileCategory.Overlay => "Overlay",
            TileCategory.Connections => "Connections",
            TileCategory.Discord => "Discord",
            _ => "System",
        });

        /// <summary>
        /// A tile in the edit panel: A (or a tap) adds it to the board and does nothing else (it isn't held, stepped or
        /// run); its value stays live.
        /// </summary>
        private void MakeAddable(MenuItem item, string id)
        {
            item.Activate = () => AddFromBoardPanel(id);
            item.Adjust = null;
            item.Grab = false;
            item.Commit = null;
            DropWayControl(item);
        }

        /// <summary>
        /// While the board is edited X is Remove (BoardEditInput takes every press first): the Power tile's way change and
        /// its X hint go, so nothing can switch the way from the board or the panel, and the head keeps its label.
        /// </summary>
        private static void DropWayControl(MenuItem item)
        {
            item.X = null;
            if (item.Hint != null && item.Unlit != null)
            {
                item.Hint.Visibility = Visibility.Collapsed;
                item.Unlit.Visibility = Visibility.Visible;
                item.Hint = item.Unlit = null;
            }
        }

        /// <summary>The edit panel's last row: Reset to default, after the menu's question.</summary>
        private Border BoardResetRow()
        {
            var icon = new FontIcon { Glyph = "", FontSize = TypeRamp.Body, Foreground = Paint(Palette.TextSecondary), VerticalAlignment = VerticalAlignment.Center };
            var row = QuickActionRow(icon, L10n.Get("ResetToDefault"), out var name);
            var item = AddItem(row, 2, 0, AskResetBoard).Fit(name);
            item.Title = L10n.Get("ResetToDefault");
            _panelKeys[item] = ResetRowKey;
            return row;
        }

        /// <summary>The edit panel's place beside the card (and its list's width), following the card's width.</summary>
        private void PlaceBoardPanel()
        {
            if (_boardPanel == null) return;
            _boardPanel.Width = _menuSidebarWidth;
            _boardPanel.Margin = new Thickness(2 * QuickCardMargin + _menuSidebarWidth, QuickCardMargin, QuickCardMargin, QuickCardMargin);
            if (_boardPanelList != null) _boardPanelList.Width = MenuListWidth;
        }

        /// <summary>The edit panel gone (the edit is over, or another tab shows), and Quick access's window back to the card's width.</summary>
        private void CloseBoardPanel()
        {
            _panelKeys.Clear();
            _boardPanelList = null;
            if (_boardPanel == null) return;
            if (_boardPanel.Parent is Panel host) host.Children.Remove(_boardPanel);
            _boardPanel = null;
            FitQuickWindowToBoard();
        }

        /// <summary>Quick access's window as wide as what it holds now: the card, and the edit panel beside it while the board is edited.</summary>
        private void FitQuickWindowToBoard()
        {
            if (!QuickOpen || _quickWindow is not { } window) return;
            try
            {
                var bounds = window.ShowSidebar(_menuHwnd, QuickWindowWidth);
                OverlayService.SetSidebarInset(bounds.Width);
            }
            catch (Exception ex) { DebugLogger.Log($"[QuickMenu] could not fit its window to the edit panel: {ex.Message}"); }
        }

        // ── The foot's hints ────────────────────────────────────────────

        /// <summary>
        /// The card's foot: on Command Center Menu: Edit among the usual hints; while the board is edited the edit hints in
        /// their place (the panel's while the cursor is in it), and the clock out of their way.
        /// </summary>
        private void ShowCardHints()
        {
            bool board = CardTilesShown && !_tourMenuShowing, editing = board && _model.Editing, panel = editing && CursorKey(_panelKeys) != null;
            // The edit lines are made the first time the board is edited (SidebarHints leaves them out): most openings never show them.
            if (editing && _cardHintsEdit == null && _cardHintsHost != null)
            {
                _cardHintsEdit = CardHintsLine(BoardEditHints(), TapFinishBoardEdit);
                _cardHintsPanel = CardHintsLine(BoardPanelHints(), TapFinishBoardEdit);
                _cardHintsHost.Children.Add(_cardHintsEdit);
                _cardHintsHost.Children.Add(_cardHintsPanel);
            }
            static void Show(FrameworkElement? hints, bool on)
            {
                if (hints != null) hints.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
            }
            Show(_cardHintsNormal, !board);
            Show(_cardHintsBoard, board && !editing);
            Show(_cardHintsEdit, editing && !panel);
            Show(_cardHintsPanel, panel);
            if (_menuSidebar != null && _menuStatus != null) _menuStatus.Visibility = editing ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>A tap on the "≡ Edit" hint: what Menu does on Command Center (GameMenuInput), its sound too.</summary>
        private void TapStartBoardEdit()
        {
            if (!_menuOpen || !CardTilesShown || _model.Editing || _picker != null || _menuAsk != null) return;
            StartBoardEdit();
            UiSound.Play(ElementSoundKind.Invoke);
        }

        /// <summary>A tap on the "≡/B Done" hint while the board is edited: what Menu does then (BoardEditInput), its sound too.</summary>
        private void TapFinishBoardEdit()
        {
            if (!_menuOpen || !CardTilesShown || !_model.Editing || _picker != null || _menuAsk != null) return;
            FinishBoardEdit();
            UiSound.Play(ElementSoundKind.Invoke);
        }

        /// <summary>The foot's hints on Command Center: Menu edits the board (a tap on its hint too). A key "≡/B" is the two buttons side by side.</summary>
        private static (string Key, string Label)[] BoardHints() => new[]
        {
            ("A", L10n.Get("Select")), ("≡", L10n.Get("CommandCenterEdit")), ("B", L10n.Get("Close")),
        };

        /// <summary>The foot's hints while the board is edited, the cursor on it.</summary>
        private static (string Key, string Label)[] BoardEditHints() => new[]
        {
            ("A", L10n.Get("Move")), ("Y", L10n.Get("Size")), ("X", L10n.Get("Remove")), ("≡/B", L10n.Get("Done")),
        };

        /// <summary>The foot's hints while the board is edited, the cursor in the panel beside it.</summary>
        private static (string Key, string Label)[] BoardPanelHints() => new[]
        {
            ("A", L10n.Get("Add")), ("≡/B", L10n.Get("Done")),
        };

        // ── Commands the settings rows and the board's tiles share ──────

        /// <summary>
        /// Where <paramref name="watts"/> sit along this model's manual power limit range (PowerService.MinWatts to MaxWatts:
        /// the Manual power limit row, the Wide Power tile's slider), 0 to 1.
        /// </summary>
        private static double MenuManualShare(int watts)
        {
            int min = PowerService.MinWatts, max = PowerService.MaxWatts;
            return Math.Clamp((watts - min) / (double)Math.Max(1, max - min), 0, 1);
        }

        /// <summary>
        /// The power limit a watt up or down (from 15 W when Windows decides), in Manual: changing it switches the mode to
        /// Manual (MenuSetWatts with manual on), for the game when it has a profile, else the default. Not while another
        /// app controls performance.
        /// </summary>
        private void MenuStepManualWatts(int dir)
        {
            var st = _menuState; if (st == null) return;
            if (Bool(st, "scarlett") == false)
            {
                ShowToast(PowerService.Oem(L10n.Get("ArmouryCrateControlSwitchScarlettPerformance2")));
                return;
            }
            int w = MenuWatts(st);
            MenuSetWatts(Math.Clamp((w > 0 ? w : 15) + dir, PowerService.MinWatts, PowerService.MaxWatts), true);
        }

        /// <summary>The screen's resolution as the Screen card shows it ("1920 × 1080").</summary>
        private static string MenuResolutionLabel(JsonObject st) => Num(Obj(st, "disp"), "w") is double w ? $"{w:0} × {Num(Obj(st, "disp"), "h"):0}" : "—";

        /// <summary>The display's resolutions in a list over the menu (the Screen card's row, the Resolution tile).</summary>
        private void MenuPickResolution()
        {
            var st = _menuState; if (st == null) return;
            var modes = (Obj(st, "disp")?["modes"] as JsonArray)?.Select(x => x?.GetValue<string>() ?? "").Where(x => x.Length > 0).ToList() ?? new();
            string cur = $"{Num(Obj(st, "disp"), "w"):0}x{Num(Obj(st, "disp"), "h"):0}";
            OpenPicker(L10n.Get("Resolution"), modes.Select((m, i) => (m.Replace("x", " × ") + (i == 0 && !DeviceProfile.IsLivingRoom ? L10n.Get("NativeSuffix") : ""), m == cur, (Action)(() =>
            {
                var p = m.Split('x');
                ChangeMenuDisplay(int.Parse(p[0]), int.Parse(p[1]), (int)(Num(Obj(st, "disp"), "hz") ?? 0));
            }))).ToList());
        }

        /// <summary>RSR's sharpness along its range, 0 to 1, while RSR is on (null: off).</summary>
        private static double? MenuRsrSharpness()
        {
            var f = AmdGraphics.Shown().Rsr;
            return f.On && f.Max > f.Min ? (double)(f.Sharpness - f.Min) / (f.Max - f.Min) : null;
        }

        private static string MenuRsrSharpnessLabel() => MenuRsrSharpness() is double v ? $"{Math.Round(100 * v):0}%" : "—";

        /// <summary>RSR's sharpness a tenth of its range up or down, while RSR is on.</summary>
        private void MenuStepRsrSharpness(int dir)
        {
            var f = AmdGraphics.Read().Rsr;
            if (f.On) MenuGfxResult(AmdGraphics.SetRsr(null, Math.Clamp(f.Sharpness + dir * Math.Max(1, (f.Max - f.Min) / 10), f.Min, f.Max)), PresetPart.RsrSharpness);
        }

        /// <summary>CPU boost on or off (the Device card's switch, the CPU boost tile).</summary>
        private void MenuToggleCpuBoost()
        {
            if (Bool(Obj(_menuState, "sys"), "boost") is not bool b) return;
            var cmd = new JsonObject { ["t"] = "boost", ["on"] = !b };
            if (_menuHome) cmd["scope"] = "default"; // over Home a change is to the normal settings (GamePresets.Keep)
            if (CommandCenterBridge.Run(cmd) != null) ShowToast(L10n.Get("CpuBoostNotChanged"), NoticeKind.Error);
            else Local(s2 => Sub(s2, "sys")["boost"] = !b);
        }

        /// <summary>The fan mode (FanProfiles), shown at once and sent as the widget sends it.</summary>
        private void MenuSetFanMode(string id)
        {
            Local(s2 => Sub(s2, "sys")["fanMode"] = id);
            var cmd = new JsonObject { ["t"] = "fanMode", ["v"] = id };
            if (_menuHome) cmd["scope"] = "default"; // over Home a change is to the normal settings (GamePresets.Keep)
            CommandCenterBridge.Run(cmd);
        }

        /// <summary>The Fan mode tile: the next fan mode, round to the first after the last.</summary>
        private void MenuCycleFanMode()
        {
            if (Services.Devices.Handheld.Current.Thermal is not { } thermal) return;
            var fans = thermal.Choices;
            int i = Array.FindIndex(fans, x => x.Id == thermal.Normalize(Str(Obj(_menuState, "sys"), "fanMode")));
            MenuSetFanMode(fans[ScarlettMenu.NextInCycle(fans.Length, i)].Id);
        }

        private static string MenuChargeLimitLabel(JsonObject st) => $"{Num(Obj(st, "sys"), "charge") ?? 100:0}%";

        /// <summary>The battery's charge limit (the Battery card's choices, the Charge limit tile).</summary>
        private void MenuSetChargeLimit(int percent)
        {
            Local(s2 => Sub(s2, "sys")["charge"] = percent);
            CommandCenterBridge.Run(new JsonObject { ["t"] = "charge", ["v"] = percent });
        }

        /// <summary>The Charge limit tile: the next limit the device offers, round to the first after the last.</summary>
        private void MenuCycleChargeLimit()
        {
            var limits = Services.Devices.Handheld.Current.ChargeLimit?.Choices ?? Array.Empty<int>();
            if (limits.Length == 0) return;
            int i = Array.IndexOf(limits, (int)(Num(Obj(_menuState, "sys"), "charge") ?? 100));
            MenuSetChargeLimit(limits[ScarlettMenu.NextInCycle(limits.Length, i)]);
        }

        /// <summary>The performance overlay is showing (a style other than Off): its position and size apply.</summary>
        private static bool MenuOverlayShowing(JsonObject st) => (Str(Obj(st, "ov"), "style") ?? "") is not ("" or "off");

        private static string MenuOverlayPositionName(JsonObject st) =>
            L10n.Get(MenuOverlayPos.FirstOrDefault(x => x.Id == (Str(Obj(st, "ov"), "pos") ?? "")).Key ?? "TopRight");

        /// <summary>Where the performance overlay sits, in a list over the menu (the overlay card's Position row, the tile).</summary>
        private void MenuPickOverlayPosition()
        {
            var st = _menuState; if (st == null) return;
            string pos = Str(Obj(st, "ov"), "pos") ?? "";
            OpenPicker(L10n.Get("OverlayPosition"), MenuOverlayPos.Select(x => (L10n.Get(x.Key), pos == x.Id, (Action)(() => MenuSetOverlay("pos", x.Id)))).ToList());
        }
    }
}
