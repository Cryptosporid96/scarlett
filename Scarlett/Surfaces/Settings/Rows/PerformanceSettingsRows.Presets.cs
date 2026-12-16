using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Controls;
using Scarlett.HostApi;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Power;
using Scarlett.Theming;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Surfaces
{
    // Settings → Performance's Game presets (performance.presets): every game with a saved preset, on or off, with its
    // summary, and a line that makes one for another game. A opens the game's preset editor (≡ Options' own), X turns the
    // preset on or off (off keeps it), Y copies it to another game. The side pane shows the preset's values. Which lines
    // there are is PerformanceSettingsPlan's; the rows follow presets changed while Settings is open.
    internal sealed partial class PerformanceSettingsRows
    {
        /// <summary>What the last build's Game presets rows were built for (PerformanceSettingsPlan.Shape): a change builds Settings again.</summary>
        private string? _presetsShown;

        /// <summary>
        /// The side pane's editor model per game (by key), made the first time its row is focused in a build of Settings.
        /// Made from what was last read, never reading the device (readAgain: false): the pane is built on every move of
        /// the cursor, and a read of the display modes and the graphics driver there cost frames at a low power limit.
        /// </summary>
        private readonly Dictionary<string, GamePresetEditor> _paneEditors = new();

        private DispatcherQueue? _ui;
        /// <summary>A follow of changed presets is waiting on the UI thread: further changes meanwhile join it.</summary>
        private bool _followQueued;

        /// <summary>While Settings is open: presets changed (anywhere), or a preset's editor was changed or closed.</summary>
        private void WatchPresets(bool on)
        {
            GamePresets.Changed -= OnPresetsChanged;
            _gameOptions.GamePresetEdited -= OnPresetEdited;
            if (!on) return;
            _ui ??= DispatcherQueue.GetForCurrentThread();
            GamePresets.Changed += OnPresetsChanged;
            _gameOptions.GamePresetEdited += OnPresetEdited;
        }

        private void OnPresetEdited(Game _) => OnPresetsChanged();

        /// <summary>
        /// Followed once the press (or the panel closing) that changed it is done: by then a panel that was over Settings
        /// (the editor, a picker) has gone.
        /// </summary>
        private void OnPresetsChanged()
        {
            if (_followQueued || _ui == null) return;
            _followQueued = true;
            if (!_ui.TryEnqueue(FollowPresets)) _followQueued = false;
        }

        /// <summary>
        /// The Game presets rows follow without moving the focus: built again when a game gained or lost its preset (or
        /// presets came in or out of force), otherwise read again (on or off, summaries, the side pane). Nothing while a
        /// panel is over Settings: the editor raises GamePresetEdited as it closes.
        /// </summary>
        private void FollowPresets()
        {
            _followQueued = false;
            if (Settings.Active is not { } settings) return;
            if (_presetsShown != null && _presetsShown != PresetsShape()) settings.Rebuild();
            else settings.Refresh();
        }

        private static string PresetsShape() =>
            PerformanceSettingsPlan.Shape(GamePresets.InForceHere, GamePresets.GamesWithPresets().Select(g => g.Key));

        /// <summary>The Game presets section (performance.presets), as PerformanceSettingsPlan lays it out.</summary>
        private IReadOnlyList<PadRow> GamePresetRows()
        {
            _paneEditors.Clear();
            var games = GamePresets.GamesWithPresets();
            bool inForce = GamePresets.InForceHere;
            _presetsShown = PerformanceSettingsPlan.Shape(inForce, games.Select(g => g.Key));
            var byKey = games.ToDictionary(g => g.Key);
            var rows = new List<PadRow>();
            foreach (var line in PerformanceSettingsPlan.PresetLines(inForce, games.Select(g => (g.Key, GamePresets.IsOn(g))).ToList()))
            {
                switch (line.Kind)
                {
                    case PresetListLine.Heading:
                        rows.Add(PadRow.Section(line.Count > 0 ? L10n.Format("GamePresetsSection0", line.Count) : L10n.Get("GamePresetsSection")));
                        break;
                    case PresetListLine.Game:
                        rows.Add(PresetGameRow(byKey[line.Key!]));
                        break;
                    case PresetListLine.NotInForce:
                        rows.Add(new PadRow { Label = PowerService.Oem(L10n.Get("GamePresetsNotInForce")), Glyph = "", Fact = true });
                        break;
                    case PresetListLine.Empty:
                        rows.Add(new PadRow { Label = L10n.Get("GamePresetsNone"), Glyph = "", Fact = true });
                        break;
                    case PresetListLine.Make:
                        rows.Add(new PadRow
                        {
                            Label = L10n.Get("GamePresetMakeFor"), Glyph = "", OpensPage = true,
                            Summary = () => L10n.Get("GamePresetPickFromLibrary"),
                            Invoke = _gameOptions.PickGameForPreset,
                        });
                        break;
                }
            }
            return rows;
        }

        /// <summary>A game with a preset: its summary, ON or OFF (kept); A edits, X turns it on or off, Y copies it to another game.</summary>
        private PadRow PresetGameRow(Game g) => new()
        {
            Label = g.Name, Glyph = "",
            Summary = () => GamePresetText.Summary(g),
            Tag = () => L10n.Get(PerformanceSettingsPlan.TagKey(GamePresets.IsOn(g))),
            TagLit = () => GamePresets.IsOn(g),
            Invoke = () => _gameOptions.OpenGamePreset(g),
            XLabel = () => L10n.Get("GamePresetTurnOnOff"),
            XAction = () => TogglePreset(g),
            ExtraLabel = () => L10n.Get("GamePresetCopyToHint"),
            ExtraAction = () => _gameOptions.PickGameToCopyTo(g),
            Preview = () => PresetPane(g),
        };

        /// <summary>X: the game's preset on (the one kept) or off (kept), put in force or taken out at once when its game runs.</summary>
        private void TogglePreset(Game g)
        {
            var change = GamePresets.SetOnFromHome(g, !GamePresets.IsOn(g));
            if (Report(change.Error)) return;
            HostEvents.SettingChanged(nameof(ScarlettSettingsData.GamePresets));
            _gameOptions.Edited(g);
        }

        /// <summary>
        /// The side pane of a game's row: whether its preset is in force, the values it holds as the editor shows them
        /// (only what this device has), each one following the normal setting marked so, and what A and X do.
        /// </summary>
        private UIElement PresetPane(Game g)
        {
            if (!_paneEditors.TryGetValue(g.Key, out var editor)) _paneEditors[g.Key] = editor = new GamePresetEditor(g, readAgain: false);
            // A newer read since (the summaries read again every 10 s while they are drawn; the first read, which draws
            // Settings again, fills in a pane made before it): its values, read by someone else.
            else editor.FollowSeen();
            var has = editor.Rows().Where(x => x.Row != null).Select(x => x.Row!.Value).ToHashSet();
            string Marked(PresetRow row, string value) => editor.Follows(row) ? L10n.Format("GamePresetNormalValue0", value) : value;
            string Power(PresetRow row) => Marked(row, GamePresetText.WayName(editor.Way(row)) + " · " + editor.Value(row));

            var lines = new List<(string Label, string Value)>();
            if (has.Contains(PresetRow.Battery)) lines.Add((L10n.Get("OnBattery"), Power(PresetRow.Battery)));
            if (has.Contains(PresetRow.Plugged)) lines.Add((L10n.Get("PluggedIn"), Power(PresetRow.Plugged)));
            foreach (var (row, key) in new[] { (PresetRow.FrameLimit, "FrameRateLimit"), (PresetRow.Resolution, "Resolution"), (PresetRow.RefreshRate, "RefreshRate") })
                if (has.Contains(row)) lines.Add((L10n.Get(key), Marked(row, editor.Value(row))));
            // Switches side by side, as the summary words them: "RSR · FSR 4 · AFMF", "Off · On · Off".
            void Joined((PresetRow Row, string Name)[] parts)
            {
                var shown = parts.Where(p => has.Contains(p.Row)).ToList();
                if (shown.Count > 0) lines.Add((string.Join(" · ", shown.Select(p => p.Name)), string.Join(" · ", shown.Select(p => editor.Value(p.Row)))));
            }
            Joined(new[] { (PresetRow.Rsr, "RSR"), (PresetRow.Fsr4, "FSR 4"), (PresetRow.FrameGen, "AFMF") });
            Joined(new[] { (PresetRow.CpuBoost, L10n.Get("CpuBoost")), (PresetRow.FanMode, L10n.Get("FanMode")) });

            var pane = new StackPanel { Spacing = 14 };
            pane.Children.Add(new TextBlock
            {
                Text = editor.On ? L10n.Format("GamePresetInForceWhile0", g.Name) : L10n.Format("GamePresetKeptDetail0", g.Name),
                FontSize = TypeRamp.Body, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords,
            });
            var table = new StackPanel();
            foreach (var (label, value) in lines)
            {
                var line = new Grid
                {
                    ColumnSpacing = 16, Padding = new Thickness(0, 8, 0, 8),
                    BorderBrush = new SolidColorBrush(Palette.Divider), BorderThickness = new Thickness(0, 0, 0, 1),
                };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                line.Children.Add(new TextBlock { Text = label, FontSize = TypeRamp.Body, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center });
                var shown = new TextBlock { Text = value, FontSize = TypeRamp.Body, TextAlignment = TextAlignment.Right, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(shown, 1);
                line.Children.Add(shown);
                table.Children.Add(line);
            }
            if (lines.Count > 0) pane.Children.Add(table);
            pane.Children.Add(new TextBlock { Text = L10n.Get("GamePresetsPaneHint"), FontSize = TypeRamp.Body, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords });
            return pane;
        }
    }
}
