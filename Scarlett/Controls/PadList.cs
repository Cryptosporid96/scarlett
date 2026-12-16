using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// One row of a <see cref="PadList"/>. The basic shape (<see cref="Value"/>, <see cref="Invoke"/>, <see cref="Adjust"/>)
    /// works in every list. The settings metadata below (switch, picker, stepper, fact, dependencies, extra action) is
    /// optional and only changes how a settings list (<c>settingsRows: true</c>) draws and drives the row; a row without
    /// it behaves exactly as before.
    /// </summary>
    public sealed class PadRow
    {
        private readonly Func<string>? _value;
        private readonly Action<int>? _adjust;

        public string Label { get; init; } = "";
        public string? Detail { get; init; }
        public string? Glyph { get; init; }
        /// <summary>
        /// Plain lists: a small picture in place of the glyph (an achievement's icon), loaded from this address. The glyph
        /// shows under it until it loads, and stays if it can't.
        /// </summary>
        public string? ImageUrl { get; init; }
        /// <summary>
        /// The icon Windows shows for this file, shortcut or shell item ("shell:AppsFolder\…" for a Store app), in place
        /// of the glyph. The glyph shows until the icon is read, and stays if there is none.
        /// </summary>
        public string? IconOf { get; init; }
        public bool OpensPage { get; init; }
        /// <summary>
        /// The row's action changes nothing (it only shows something, as a theme's Preview does), so a theme preview lets
        /// it through in a settings list (<see cref="ThemePreview.RowChanges"/>).
        /// </summary>
        public bool ChangesNothing { get; init; }
        public string? PreviewDetail { get; init; }
        public Func<UIElement>? Preview { get; init; }
        /// <summary>Current value shown on the right (re-read on every refresh). Switches and pickers fill it themselves when not given.</summary>
        public Func<string>? Value { get => _value ?? DerivedValue(); init => _value = value; }
        /// <summary>A pressed.</summary>
        public Action? Invoke { get; init; }
        /// <summary>
        /// For a slider-like setting: where its value sits between its ends (0–1), drawn as a bar beside it. On a
        /// <see cref="Fact"/> it is a plain gauge (no knob), such as how full a drive is.
        /// </summary>
        public Func<double>? Fraction { get; init; }
        /// <summary>Left/right pressed (-1/+1), e.g. to cycle a setting. Pickers fill it themselves (stepping round) when not given.</summary>
        public Action<int>? Adjust { get => _adjust ?? DerivedAdjust(); init => _adjust = value; }
        /// <summary>A non-selectable section heading.</summary>
        public bool Header { get; init; }
        public bool Enabled { get; init; } = true;

        // ── Settings metadata ─────────────────────────────────────────

        /// <summary>A switch: whether it is on now. A (or a tap on the switch) flips it at once through <see cref="Adjust"/>.</summary>
        public Func<bool>? IsOn { get; init; }
        /// <summary>A picker: the option labels, in order. With <see cref="Selected"/> and <see cref="Choose"/>.</summary>
        public IReadOnlyList<string>? Options { get; init; }
        /// <summary>A picker: the index of the current option.</summary>
        public Func<int>? Selected { get; init; }
        /// <summary>A picker: apply the option at this index (only called when it differs from the current one, or <see cref="ChooseAgain"/> says so).</summary>
        public Action<int>? Choose { get; init; }
        /// <summary>A picker: the preview of one option, built without applying it (null: fall back to <see cref="Preview"/>).</summary>
        public Func<int, UIElement?>? PreviewOption { get; init; }
        /// <summary>
        /// A picker that is always a choice list: never the two-way segment, A (or a tap) opens its options page, and
        /// ←/→ never change it. For choices that are slow or costly to apply (each one an admin prompt), where stepping
        /// through the options would apply every one on the way. <see cref="Selected"/> may be outside the options
        /// (something not in the list is current): then none is ticked.
        /// </summary>
        public bool ChoiceList { get; init; }
        /// <summary>
        /// A picker: whether choosing the option that is already current still calls <see cref="Choose"/> (null: never).
        /// For a choice that can be applied again to finish what it means (hand the device to the app that has it, and
        /// so turn off the others running beside it).
        /// </summary>
        public Func<int, bool>? ChooseAgain { get; init; }
        /// <summary>A numeric range (<see cref="Value"/> + <see cref="Adjust"/>): drawn as ‹ value › with touch arrows; A edits it with ←/→.</summary>
        public bool Stepper { get; init; }
        /// <summary>Read-only information: never focused in a settings list, drawn as label and value without row chrome.</summary>
        public bool Fact { get; init; }
        /// <summary>Non-null when the row can't work now: drawn dimmed with this reason under its label, and not focusable.</summary>
        public Func<string?>? Blocked { get; init; }
        /// <summary>A quiet line under the label while non-null ("Used when Enhanced sleep is on"); the row stays changeable.</summary>
        public Func<string?>? Note { get; init; }
        /// <summary>Drawn indented under the row before it (a dependent of that row).</summary>
        public bool Indent { get; init; }
        /// <summary>
        /// Settings lists, a row with a plain value: a small spinner before the value while true (work running for this
        /// row, such as a driver installing). Read on every refresh.
        /// </summary>
        public Func<bool>? Busy { get; init; }
        /// <summary>The label of an extra action on Y (and a touch button under the preview); null = none right now.</summary>
        public Func<string?>? ExtraLabel { get; init; }
        /// <summary>The extra action itself (see <see cref="ExtraLabel"/>).</summary>
        public Action? ExtraAction { get; init; }
        /// <summary>
        /// Settings lists: the label of an action on X (in the hints, and a touch button under the preview); null = none
        /// right now. Other lists leave X to their panel.
        /// </summary>
        public Func<string?>? XLabel { get; init; }
        /// <summary>The action on X itself (see <see cref="XLabel"/>).</summary>
        public Action? XAction { get; init; }
        /// <summary>Drawn dimmed while true (something switched off, such as a hidden tab); the row stays usable. Settings and plain lists.</summary>
        public Func<bool>? Dimmed { get; init; }
        /// <summary>
        /// Small chips on the row's second line (the ways of a power limit: Manual · Dynamic · Battery life), the one
        /// <see cref="ChipLit"/> names drawn lit. Plain lists: in place of a description; settings lists: always shown,
        /// under the label.
        /// </summary>
        public IReadOnlyList<string>? Chips { get; init; }
        /// <summary>The index of the chip drawn lit (-1: none). Read on every refresh. Plain and settings lists.</summary>
        public Func<int>? ChipLit { get; init; }
        /// <summary>
        /// A small tag before the value while non-null ("Normal": the row follows another setting; "On" for a game preset),
        /// the value drawn dimmer beside it. Read on every refresh. Plain and settings lists.
        /// </summary>
        public Func<string?>? Tag { get; init; }
        /// <summary>The tag drawn in the accent while true (a game preset that is on); null or false: the quiet tag.</summary>
        public Func<bool>? TagLit { get; init; }
        /// <summary>
        /// Settings lists: a line under the label on every row, not only the focused one, read on every refresh (a game
        /// preset's summary). The description (<see cref="Detail"/>) still shows only on the focused row.
        /// </summary>
        public Func<string?>? Summary { get; init; }
        /// <summary>
        /// The row can be picked up and moved in a list that moves rows (<see cref="PadList.MoveRow"/>): A picks it up,
        /// and only such rows take its place.
        /// </summary>
        public bool Movable { get; init; }

        public bool IsSwitch => IsOn != null;
        public bool IsPicker => Options is { Count: > 0 } && Selected != null && Choose != null;
        /// <summary>The current option of a picker, kept inside the list (a <see cref="ChoiceList"/> may have none: -1).</summary>
        public int SelectedIndex
        {
            get
            {
                if (!IsPicker) return -1;
                int selected = Selected!();
                if (ChoiceList && (selected < 0 || selected >= Options!.Count)) return -1;
                return Math.Clamp(selected, 0, Options!.Count - 1);
            }
        }

        /// <summary>Whether focus can land on this row (settings lists also skip facts and blocked rows).</summary>
        internal bool Selectable(bool settingsList) =>
            !Header && Enabled && (!settingsList || (!Fact && Blocked?.Invoke() == null));

        private Func<string>? DerivedValue() =>
            IsOn is { } on ? () => L10n.Get(on() ? "On" : "Off")
            : IsPicker ? () => (SelectedIndex is var selected && selected >= 0 ? Options![selected] : "")
            : null;

        private Action<int>? DerivedAdjust() =>
            IsPicker && !ChoiceList ? dir => Choose!((SelectedIndex + (dir < 0 ? Options!.Count - 1 : 1)) % Options!.Count) : null;

        public static PadRow Section(string label) => new() { Label = label, Header = true };
    }

    /// <summary>
    /// A controller-driven vertical list: a highlight glides between rows, A invokes,
    /// left/right adjusts values. Used by every panel (options, system, settings, pickers).
    /// </summary>
    public sealed class PadList : Grid
    {
        private static double RowHeight => Metrics.List.RowHeight;
        private static double HeaderHeight => Metrics.List.HeaderHeight;
        private static double IndentWidth => Metrics.List.IndentWidth;
        private static double IconSize => Metrics.List.IconSize;
        private static Color AccentDark => ControllerMapPreview.AccentDark;

        private readonly ScrollViewer _scroll = new()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Disabled,
        };
        private readonly Grid _content = new();
        private readonly Border _highlight = new()
        {
            CornerRadius = Shape.CornerMedium,
            Background = new SolidColorBrush(Palette.FocusFill),
            BorderBrush = Palette.FocusRingBrush,
            BorderThickness = Shape.FocusRingThickness,
            VerticalAlignment = VerticalAlignment.Top,
            Height = RowHeight,
            IsHitTestVisible = false,
        };
        private readonly StackPanel _rows = new();
        private readonly bool _settingsRows;
        /// <summary>Counts the lists shown and the times the list closed, so an icon read for rows that are gone (or hidden) is dropped.</summary>
        private int _iconGeneration;
        /// <summary>The rows' icons (<see cref="PadRow.IconOf"/>): the item, the image it goes in and the glyph it replaces.</summary>
        private readonly List<(string Item, Image Image, FontIcon? Glyph)> _iconRows = new();
        /// <summary>The list closed while icons were still being read (<see cref="CancelIcons"/>): <see cref="ResumeIcons"/> asks again.</summary>
        private bool _iconsCut;
        /// <summary>Some row of this list has an icon (<see cref="PadRow.IconOf"/>): every row leads with a box of the icon's width, so the labels line up.</summary>
        private bool _iconColumn;
        private bool _editingValue;
        private bool _showFocusedDetail;
        private readonly List<PadRow> _items = new();
        private readonly List<TextBlock?> _values = new();
        private readonly List<SettingsParts?> _parts = new();
        private readonly Dictionary<int, (Border Fill, Border Knob)> _bars = new();
        private readonly List<FrameworkElement> _rowElements = new();
        /// <summary>Rows of a plain list that have a description line: the row (its height follows the line) and the line.</summary>
        private readonly List<(Grid Row, TextBlock Text)?> _plainDetails = new();
        /// <summary>Plain lists, each row: its label (a heading's text) and its glyph when it has one, set again in place by <see cref="TryReuseRows"/>.</summary>
        private readonly List<(TextBlock Label, FontIcon? Glyph)> _plainText = new();
        /// <summary>Plain lists: the chips of rows that have them (<see cref="PadRow.Chips"/>), by row.</summary>
        private readonly Dictionary<int, (Border Box, TextBlock Text)[]> _chips = new();
        /// <summary>Plain lists: the tag and value of rows that have a tag (<see cref="PadRow.Tag"/>), by row.</summary>
        private readonly Dictionary<int, (Border Box, TextBlock Text, TextBlock Value)> _tags = new();
        /// <summary>
        /// What each row's chips were last drawn as: the lit one and the brushes. <see cref="RefreshValues"/> runs on every
        /// press in the Game preset editor and Settings → Performance, and draws a row's chips again only when these change.
        /// </summary>
        private readonly Dictionary<int, (int Lit, ChipInk Ink)> _chipsDrawn = new();
        /// <summary>What each row's tag was last drawn as: its words, lit or not (null: no TagLit), and the brushes.</summary>
        private readonly Dictionary<int, (string? Said, bool? Lit, ChipInk Ink)> _tagsDrawn = new();
        private ChipInk? _chipInk;

        /// <summary>
        /// The brushes chips and tags are drawn with, made once for a set of colours and shared by every chip and tag of
        /// the list (a brush can paint many elements): a theme or accent change brings different colours, and new brushes.
        /// </summary>
        private sealed class ChipInk
        {
            public readonly Color LitColor, QuietColor, TagQuietColor, TextColor;
            public readonly SolidColorBrush LitBrush, QuietBrush, TagQuietBrush, TextBrush;

            public ChipInk(Color lit, Color quiet, Color tagQuiet, Color text)
            {
                LitColor = lit;
                QuietColor = quiet;
                TagQuietColor = tagQuiet;
                TextColor = text;
                LitBrush = new SolidColorBrush(lit);
                QuietBrush = new SolidColorBrush(quiet);
                TagQuietBrush = new SolidColorBrush(tagQuiet);
                TextBrush = new SolidColorBrush(text);
            }

            public bool Matches(Color lit, Color quiet, Color tagQuiet, Color text) =>
                LitColor.Equals(lit) && QuietColor.Equals(quiet) && TagQuietColor.Equals(tagQuiet) && TextColor.Equals(text);
        }

        /// <summary>The chips' and tags' brushes for the palette as it is now: the ones made before while its colours are the same.</summary>
        private ChipInk Ink()
        {
            Color lit = Palette.Alpha(Palette.Accent, Theming.Opacity.Strong), quiet = Palette.LightAt(Theming.Opacity.Subtle),
                tagQuiet = Palette.LightAt(Theming.Opacity.Strong), text = Palette.LightAt(Theming.Opacity.Text);
            if (_chipInk is { } ink && ink.Matches(lit, quiet, tagQuiet, text)) return ink;
            return _chipInk = new ChipInk(lit, quiet, tagQuiet, text);
        }
        /// <summary>Plain lists, each row: its title and description parts (null on a heading), told when the row has the cursor.</summary>
        private readonly List<(FitText? Label, FitText? Detail, FrameworkElement? Lead, Grid? Row)> _fits = new();

        /// <summary>The pieces of a settings row that change with its state.</summary>
        private sealed class SettingsParts
        {
            public required FrameworkElement Card;
            public TextBlock? Detail;
            /// <summary>The line under the label on every row (<see cref="PadRow.Summary"/>).</summary>
            public TextBlock? Summary;
            public FrameworkElement? NoteLine;
            public TextBlock? NoteText;
            public TextBlock? SwitchText;
            public Border? Track, Knob;
            public (Border Box, TextBlock Text)[]? Segments;
            public ProgressRing? Ring;
        }

        public int Index { get; private set; } = -1;
        public double ItemHeight { get; set; } = RowHeight;
        public int Count => _items.Count;
        public PadRow? Current => Index >= 0 && Index < _items.Count ? _items[Index] : null;
        public double ScrollOffset => _scroll.VerticalOffset;
        public event Action? Updated;
        public event Action? RowTapped;
        /// <summary>Settings lists: a picker with three or more options (or a choice list) was chosen (A or a tap); the host opens its choice list.</summary>
        public event Action<PadRow>? ChoicesRequested;
        /// <summary>A tap on a row acts at once instead of selecting it first (choice lists).</summary>
        public bool TapInvokes { get; set; }

        /// <summary>
        /// A list whose rows can be put in another order: A picks the focused <see cref="PadRow.Movable"/> row up (the
        /// highlight is drawn in the accent while it is held), Up / Down then move it one place at a time instead of the
        /// cursor, A puts it down where it is, and B (<see cref="PutBack"/>, which the list's host calls) puts it back where
        /// it was. Touch: a tap on the focused row picks it up; then a tap on it puts it down, and a tap on another movable
        /// row moves it there and puts it down. Called with where the row is and where it goes: the host moves its own
        /// item and returns the rows in their new order (drawn again, the cursor and highlight on the moved row), or null
        /// when it can't go there. Null: rows aren't moved.
        /// </summary>
        public Func<int, int, IReadOnlyList<PadRow>?>? MoveRow { get; set; }

        /// <summary>
        /// The row held was put down: true where it is now (A, or a tap), false back where it was (<see cref="PutBack"/>).
        /// The host saves the new order on true.
        /// </summary>
        public Action<bool>? Dropped { get; set; }

        /// <summary>A row is picked up (<see cref="MoveRow"/>): Up / Down move it.</summary>
        public bool RowHeld => _heldFrom >= 0;

        /// <summary>Where the row held was when it was picked up, or -1.</summary>
        private int _heldFrom = -1;
        /// <summary>How the highlight was last asked to look (<see cref="SetHighlight"/>), so holding a row can draw it again.</summary>
        private bool _lookFocused = true, _lookRail;
        /// <summary>The highlight's own fill, put back when a held row is put down.</summary>
        private Brush? _focusFill;

        /// <summary>
        /// Plain lists (the settings rail): a row's description line only shows on the focused row. Off: on every row,
        /// as before. Set before <see cref="SetRows"/>.
        /// </summary>
        public bool DetailOnlyWhenFocused { get; set; }
        /// <summary>Plain lists: the height of a row while its description line shows (null: <see cref="ItemHeight"/> + 18, as before).</summary>
        public double? DetailItemHeight { get; set; }

        /// <summary>Settings lists: the focused row shows its description under its label.</summary>
        public bool ShowFocusedDetail
        {
            get => _showFocusedDetail;
            set
            {
                if (_showFocusedDetail == value) return;
                _showFocusedDetail = value;
                for (int i = 0; i < _items.Count; i++) UpdateDetail(i);
            }
        }

        public PadList(bool settingsRows = false)
        {
            _settingsRows = settingsRows;
            _rows.Spacing = settingsRows ? 4 : 0;
            _highlight.TranslationTransition = new Vector3Transition { Duration = Motion.Fast };
            if (!settingsRows) _content.Children.Add(_highlight);
            _content.Children.Add(_rows);
            if (settingsRows) _content.Children.Add(_highlight);
            _scroll.Content = _content;
            Children.Add(_scroll);
            _rows.SizeChanged += (_, _) => PlaceHighlight(false);
        }

        public void SetHighlight(bool focused, bool rail = false)
        {
            bool was = _lookFocused;
            _lookFocused = focused;
            _lookRail = rail;
            if (was != focused) UpdateFocus(Index);
            _highlight.Opacity = focused || rail ? 1 : 0;
            _highlight.BorderThickness = focused || RowHeld ? Shape.FocusRingThickness : new Thickness(Shape.FocusRingWidth, 0, 0, 0);
            _highlight.BorderBrush = RowHeld ? Palette.AccentBrush : focused && !_editingValue ? Palette.FocusRingBrush : Palette.AccentMutedBrush;
            // A row held to be moved: the highlight is filled with the accent, as if the row were lifted off the list.
            _focusFill ??= _highlight.Background;
            _highlight.Background = RowHeld ? new SolidColorBrush(Palette.Alpha(Palette.Accent, 0x48)) : _focusFill;
        }

        internal void SetValueEditing(bool editing)
        {
            if (_editingValue == editing) return;
            _editingValue = editing;
            RefreshValues();
        }

        public void RestoreScroll(double offset)
        {
            UpdateLayout();
            _scroll.ChangeView(null, offset, null, true);
        }

        internal void Select(int index)
        {
            if (index >= 0 && index < _items.Count && Selectable(index))
                Move(index, animate: true);
        }

        public void SetRows(IEnumerable<PadRow> rows, int focus = 0)
        {
            _items.Clear();
            _values.Clear();
            _parts.Clear();
            _bars.Clear();
            _rowElements.Clear();
            _plainDetails.Clear();
            _plainText.Clear();
            _fits.Clear();
            _chips.Clear();
            _tags.Clear();
            _chipsDrawn.Clear();
            _tagsDrawn.Clear();
            _rows.Children.Clear();
            // No focus while the rows are built, so none of them draws as focused (description lines) before Move.
            Index = -1;
            var list = rows as IReadOnlyList<PadRow> ?? new List<PadRow>(rows);
            _iconGeneration++;
            ShellIcon.Cancel(this);
            _iconRows.Clear();
            _iconsCut = false;
            _iconColumn = false;
            foreach (var r in list) _iconColumn |= r.IconOf != null;
            foreach (var r in list) Add(r);
            int next = NextSelectable(Math.Max(0, focus) - 1, +1);
            if (next < 0) next = NextSelectable(-1, +1);
            if (!Move(next, animate: false))
            {
                _highlight.Visibility = Visibility.Collapsed;
                Updated?.Invoke();
            }
        }

        /// <summary>
        /// Plain lists: <paramref name="rows"/> in place of the rows shown, in the parts already built for them, when each
        /// would be built the same (the same kind of row, the same parts: a description line, a glyph or picture, a value,
        /// a bar) and the list is at its top. Their words, values and actions are the new rows'; the cursor is on the first
        /// row that takes it, as <see cref="SetRows"/> leaves it. A list being shown again (a panel opened again) is then
        /// as a new one would be without making its parts again. False, and nothing changed, otherwise (SetRows is due).
        /// For a list whose <see cref="ItemHeight"/> is what it was when its rows were built.
        /// </summary>
        public bool TryReuseRows(IReadOnlyList<PadRow> rows)
        {
            if (!SameParts(rows)) return false;
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var (label, glyph) = _plainText[i];
                if (label.Text != row.Label) label.Text = row.Label;
                if (glyph != null && row.Glyph != null && glyph.Glyph != row.Glyph) glyph.Glyph = row.Glyph;
                if (_plainDetails[i] is { } plain && row.Detail != null && plain.Text.Text != row.Detail) plain.Text.Text = row.Detail;
                _items[i] = row;
            }
            // As SetRows: no focus while the rows are filled in, then the first row that takes it. The highlight is put
            // there without gliding from where it was left.
            int was = Index;
            Index = -1;
            UpdateFocus(was);
            for (int i = 0; i < _items.Count; i++)
            {
                UpdateValue(i);
                UpdateDetail(i);
            }
            var glide = _highlight.TranslationTransition;
            _highlight.TranslationTransition = null;
            _highlight.Translation = Vector3.Zero;
            bool moved = Move(NextSelectable(-1, +1), animate: false);
            _highlight.TranslationTransition = glide;
            if (!moved)
            {
                _highlight.Visibility = Visibility.Collapsed;
                Updated?.Invoke();
            }
            PlaceHighlightOnceLaidOut();
            return true;
        }

        /// <summary>Whether <paramref name="rows"/> would be built in the same parts as the rows shown (<see cref="TryReuseRows"/>).</summary>
        private bool SameParts(IReadOnlyList<PadRow> rows)
        {
            if (_settingsRows || DetailOnlyWhenFocused || rows.Count != _items.Count || _plainText.Count != _items.Count
                || _plainDetails.Count != _items.Count || _scroll.VerticalOffset != 0) return false;
            for (int i = 0; i < rows.Count; i++)
            {
                PadRow was = _items[i], now = rows[i];
                if (was.Header != now.Header) return false;
                if (now.Header) continue;
                // Chips, tags and dimming are drawn by parts made for those rows alone.
                if (was.Chips != null || now.Chips != null || was.Tag != null || now.Tag != null || was.Dimmed != null || now.Dimmed != null) return false;
                if (was.Enabled != now.Enabled || (was.Detail == null) != (now.Detail == null) || was.ImageUrl != now.ImageUrl || was.IconOf != now.IconOf
                    || (now.ImageUrl != null ? was.Glyph != now.Glyph : (was.Glyph == null) != (now.Glyph == null))
                    || HasValue(was) != HasValue(now) || (was.Fraction == null) != (now.Fraction == null)) return false;
            }
            return true;
        }

        /// <summary>A plain row with a value on its right (Add gives it one).</summary>
        private static bool HasValue(PadRow r) => r.Value != null || r.Adjust != null || r.OpensPage;

        /// <summary>
        /// The highlight placed once the list is laid out in the window again: rows laid out before at the same size raise
        /// no SizeChanged, which places it for new rows. Put there at once, as on new rows.
        /// </summary>
        private void PlaceHighlightOnceLaidOut(bool glide = false)
        {
            EventHandler<object>? placed = null;
            placed = (_, _) =>
            {
                if (_rows.XamlRoot == null || _rows.ActualHeight <= 0) return; // not back in the window yet
                _rows.LayoutUpdated -= placed;
                if (glide)
                {
                    // Rows drawn again in a new order (a held row moved): the highlight glides to the row's new place.
                    PlaceHighlight(true);
                    return;
                }
                var transition = _highlight.TranslationTransition;
                _highlight.TranslationTransition = null;
                PlaceHighlight(false);
                _highlight.TranslationTransition = transition;
            };
            _rows.LayoutUpdated += placed;
        }

        private bool Selectable(int i) => _items[i].Selectable(_settingsRows);

        private void Add(PadRow r)
        {
            _items.Add(r);
            if (_settingsRows && !r.Header)
            {
                AddSettingsRow(r);
                return;
            }
            FrameworkElement el;
            TextBlock? value = null;
            if (r.Header)
            {
                var heading = new TextBlock
                {
                    Text = r.Label,
                    FontSize = TypeRamp.BodySmall,
                    FontWeight = TypeRamp.SemiBold,
                    Opacity = 0.6,
                    Height = _settingsRows ? 34 : HeaderHeight,
                    Padding = new Thickness(16, _settingsRows ? 12 : 18, 16, 0),
                };
                if (!_settingsRows) _plainText.Add((heading, null));
                el = heading;
            }
            else
            {
                bool showDetail = r.Detail != null;
                bool chipLine = r.Chips is { Count: > 0 };
                // The row: its glyph (or picture), then its words. The title and the value share the first line; the
                // description runs under both, the row's whole width. On the focused row a title that doesn't fit scrolls
                // and the description shows whole (FitText), and the row grows to hold it, unless the list sets its own row
                // heights (the Settings rail), where the description scrolls as well.
                var grid = new Grid
                {
                    ColumnSpacing = 14,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Opacity = r.Enabled ? 1 : 0.4,
                };
                SetRowHeight(grid, showDetail || chipLine ? DetailRowHeight : ItemHeight);
                // The glyph (or picture) is in the words' grid: across both lines while the row is one line high, level
                // with the title once the focused row has grown (AlignLead), so it doesn't float among the description's lines.
                var text = new Grid { VerticalAlignment = VerticalAlignment.Center, ColumnSpacing = 14, RowSpacing = 2 };
                text.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                text.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                text.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                text.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                FontIcon? glyph = null; // its own glyph (not the one under a picture)
                FrameworkElement? lead = null;
                if (r.ImageUrl != null && Uri.TryCreate(r.ImageUrl, UriKind.Absolute, out var picture))
                    text.Children.Add(lead = new Grid
                    {
                        Width = 36, Height = 36, VerticalAlignment = VerticalAlignment.Center,
                        Children =
                        {
                            new FontIcon { Glyph = r.Glyph ?? "", FontSize = TypeRamp.TitleSmall },
                            new Border
                            {
                                CornerRadius = Shape.CornerSmall,
                                Child = new Image { Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(picture) { DecodePixelWidth = 72 }, Stretch = Stretch.UniformToFill },
                            },
                        },
                    });
                else if (Lead(r) is { } leading)
                {
                    text.Children.Add(lead = leading.Element);
                    glyph = leading.Glyph;
                }
                if (lead != null && (showDetail || chipLine)) SetRowSpan(lead, 2);
                var label = new FitText { Overflow = TextOverflow.Scroll, VerticalAlignment = VerticalAlignment.Center };
                SetColumn(label, 1);
                label.Block.Text = r.Label;
                label.Block.FontSize = TypeRamp.Subtitle;
                label.Block.FontWeight = TypeRamp.SemiBold;
                text.Children.Add(label);
                _plainText.Add((label.Block, glyph));
                FitText? detail = null;
                if (showDetail)
                {
                    detail = new FitText { Overflow = FixedRowHeights ? TextOverflow.Scroll : TextOverflow.Wrap, Opacity = 0.65 };
                    detail.Block.Text = r.Detail!;
                    detail.Block.FontSize = TypeRamp.Label;
                    SetRow(detail, 1);
                    SetColumn(detail, 1);
                    SetColumnSpan(detail, 2);
                    text.Children.Add(detail);
                    _plainDetails.Add((grid, detail.Block));
                }
                else _plainDetails.Add(null);
                if (chipLine && !showDetail) text.Children.Add(ChipLine(r.Chips!, _items.Count - 1));
                _fits.Add((label, detail, lead, grid));
                grid.Children.Add(text);
                if (r.Value != null || r.Adjust != null || r.OpensPage)
                {
                    value = new TextBlock { FontSize = TypeRamp.BodyLarge, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                    var right = WithFraction(r, value);
                    if (r.Tag != null) right = WithTag(value, right);
                    SetColumn(right, 2);
                    text.Children.Add(right);
                }
                int index = _items.Count - 1;
                grid.Tapped += (_, _) => RowTap(index);
                el = grid;
            }
            if (r.Header)
            {
                _plainDetails.Add(null);
                _fits.Add((null, null, null, null));
            }
            _values.Add(value);
            _parts.Add(null);
            _rowElements.Add(el);
            _rows.Children.Add(el);
            UpdateValue(_items.Count - 1);
            UpdateDetail(_items.Count - 1);
        }

        /// <summary>A plain row's chips (<see cref="PadRow.Chips"/>), on its second line under the title.</summary>
        private FrameworkElement ChipLine(IReadOnlyList<string> chips, int index)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 2, 0, 0) };
            var parts = new (Border Box, TextBlock Text)[chips.Count];
            for (int c = 0; c < chips.Count; c++)
            {
                var text = new TextBlock { Text = chips[c], FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold, TextLineBounds = TextLineBounds.Tight };
                var box = new Border { CornerRadius = Shape.CornerSmall, Padding = new Thickness(8, 4, 8, 4), Child = text };
                line.Children.Add(box);
                parts[c] = (box, text);
            }
            _chips[index] = parts;
            _chipsDrawn.Remove(index);
            SetRow(line, 1);
            SetColumn(line, 1);
            SetColumnSpan(line, 2);
            return line;
        }

        /// <summary>A plain row's value with its tag before it (<see cref="PadRow.Tag"/>): hidden until the row has one.</summary>
        private FrameworkElement WithTag(TextBlock value, FrameworkElement right)
        {
            var text = new TextBlock { FontSize = TypeRamp.Caption, FontWeight = TypeRamp.SemiBold, TextLineBounds = TextLineBounds.Tight };
            var box = new Border
            {
                CornerRadius = Shape.CornerSmall,
                Padding = new Thickness(6, 3, 6, 3),
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Strong)),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = text,
            };
            _tags[_items.Count - 1] = (box, text, value);
            _tagsDrawn.Remove(_items.Count - 1);
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { box, right } };
        }

        /// <summary>
        /// The value, with the slider bar beside it when the row has a <see cref="PadRow.Fraction"/>; without the knob
        /// (<paramref name="knob"/> false) the bar is a gauge, for a value that can't be moved.
        /// </summary>
        private FrameworkElement WithFraction(PadRow r, TextBlock value, bool knob = true)
        {
            if (r.Fraction == null) return value;
            var bar = new Grid { Width = 140, Height = 14, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(new Border { Height = 4, CornerRadius = Shape.PillCorner(4), Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger)) });
            var fill = new Border { Height = 4, CornerRadius = Shape.PillCorner(4), Background = new SolidColorBrush(Palette.OverlayLight), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var thumb = new Border
            {
                Width = 14, Height = 14, CornerRadius = Shape.PillCorner(14), Background = new SolidColorBrush(Palette.OverlayLight), HorizontalAlignment = HorizontalAlignment.Left,
                Visibility = knob ? Visibility.Visible : Visibility.Collapsed,
            };
            bar.Children.Add(fill);
            bar.Children.Add(thumb);
            _bars[_items.Count - 1] = (fill, thumb);
            value.MinWidth = 110;
            value.TextAlignment = TextAlignment.Right;
            return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 14, VerticalAlignment = VerticalAlignment.Center, Children = { bar, value } };
        }

        /// <summary>
        /// What a row starts with: its glyph, or in a list with icons a box of the icon's size holding the glyph and,
        /// once it is read, the row's icon in its place. Null: nothing (a row without a glyph in a list without icons).
        /// </summary>
        private (FrameworkElement Element, FontIcon? Glyph)? Lead(PadRow r, double opacity = 1)
        {
            var glyph = r.Glyph == null ? null
                : new FontIcon { Glyph = r.Glyph, FontSize = TypeRamp.TitleSmall, VerticalAlignment = VerticalAlignment.Center, Opacity = opacity };
            if (!_iconColumn) return glyph == null ? null : (glyph, glyph);
            var box = new Grid { Width = IconSize, Height = IconSize, VerticalAlignment = VerticalAlignment.Center };
            if (glyph != null) box.Children.Add(glyph);
            if (r.IconOf != null)
            {
                var image = new Image { Stretch = Stretch.Uniform };
                box.Children.Add(image);
                _iconRows.Add((r.IconOf, image, glyph));
                if (RowIcons.TryKept(r.IconOf, out var kept)) ShowIcon(kept, image, glyph, r.IconOf);
                else LoadIcon(r.IconOf, image, glyph);
            }
            return (box, glyph);
        }

        /// <summary>
        /// The list has closed (its panel was taken off; <see cref="PadPanel.Hide"/>): the icon reads of its rows that haven't
        /// started are dropped, so the next list's go ahead at once.
        /// </summary>
        public void CancelIcons()
        {
            if (_iconRows.Count == 0) return;
            _iconGeneration++;
            ShellIcon.Cancel(this);
            _iconsCut = true;
        }

        /// <summary>The list is shown again after <see cref="CancelIcons"/>: the icons not read yet are asked for again.</summary>
        public void ResumeIcons()
        {
            if (!_iconsCut) return;
            _iconsCut = false;
            foreach (var (item, image, glyph) in _iconRows)
                if (image.Source == null) LoadIcon(item, image, glyph);
        }

        /// <summary>Read a row's icon in the background (<see cref="RowIcons.GetAsync"/>) and show it in place of the glyph.</summary>
        private async void LoadIcon(string item, Image image, FontIcon? glyph)
        {
            int generation = _iconGeneration;
            try
            {
                var icon = await RowIcons.GetAsync(item, this).ConfigureAwait(false);
                if (icon == null) return;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (generation == _iconGeneration) ShowIcon(icon, image, glyph, item);
                });
            }
            catch (Exception ex) { DebugLogger.Log($"[List] icon of {item} failed: {ex.Message}"); }
        }

        /// <summary>A row's icon in its image, the glyph under it hidden. Nothing for an item without an icon.</summary>
        private static void ShowIcon(RowIcons.Icon? icon, Image image, FontIcon? glyph, string item)
        {
            if (icon == null) return;
            try
            {
                var bitmap = new WriteableBitmap(icon.Width, icon.Height);
                using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(icon.Pixels, 0, icon.Pixels.Length);
                bitmap.Invalidate();
                image.Source = bitmap;
                if (glyph != null) glyph.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex) { DebugLogger.Log($"[List] icon of {item} not shown: {ex.Message}"); }
        }

        /// <summary>A row of a settings list: a card whose right side follows the row's kind (switch, segments, picker, stepper, fact or plain value).</summary>
        private void AddSettingsRow(PadRow r)
        {
            int index = _items.Count - 1;
            TextBlock? value = null;
            var grid = new Grid
            {
                MinHeight = ItemHeight,
                Padding = new Thickness(16, 6, 16, 6),
                ColumnSpacing = 14,
                Background = new SolidColorBrush(Colors.Transparent),
            };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (Lead(r, r.Fact ? 0.7 : 1) is { } lead)
                grid.Children.Add(lead.Element);

            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            text.Children.Add(new TextBlock
            {
                Text = r.Label, FontSize = TypeRamp.Subtitle, FontWeight = r.Fact ? TypeRamp.Regular : TypeRamp.SemiBold,
                TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 3, TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var parts = new SettingsParts { Card = grid };
            // The summary and the chips show on every row, under the label; the description below them only on the focused one.
            if (r.Summary != null)
            {
                parts.Summary = new TextBlock { FontSize = TypeRamp.Label, Opacity = 0.7, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis };
                text.Children.Add(parts.Summary);
            }
            if (r.Chips is { Count: > 0 } chips) text.Children.Add(ChipLine(chips, index));
            string? detail = r.Detail ?? r.PreviewDetail;
            if (detail != null && detail != r.Label)
            {
                parts.Detail = new TextBlock { Text = detail, FontSize = TypeRamp.Label, Opacity = 0.7, TextWrapping = TextWrapping.WrapWholeWords };
                text.Children.Add(parts.Detail);
            }
            if (r.Note != null || r.Blocked != null)
            {
                parts.NoteText = new TextBlock { FontSize = TypeRamp.Label, TextWrapping = TextWrapping.WrapWholeWords, VerticalAlignment = VerticalAlignment.Center };
                // A grid, not a horizontal stack: a stack gives the note all the width it asks for, so it never wrapped
                // and ran past the card's edge.
                var noteLine = new Grid { ColumnSpacing = 6, Opacity = 0.7 };
                noteLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                noteLine.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                noteLine.Children.Add(new FontIcon { Glyph = "", FontSize = TypeRamp.Caption, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) });
                SetColumn(parts.NoteText, 1);
                noteLine.Children.Add(parts.NoteText);
                parts.NoteLine = noteLine;
                text.Children.Add(parts.NoteLine);
            }
            SetColumn(text, 1);
            grid.Children.Add(text);

            FrameworkElement? right = null;
            if (r.Fact)
            {
                if (r.Value != null)
                {
                    value = new TextBlock
                    {
                        FontSize = TypeRamp.BodyLarge, Opacity = 0.8, MaxWidth = 300, TextAlignment = TextAlignment.Right,
                        TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
                    };
                    right = WithFraction(r, value, knob: false);
                }
            }
            else if (r.IsSwitch && r.Invoke == null)
            {
                parts.SwitchText = new TextBlock { FontSize = TypeRamp.Body, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                parts.Knob = new Border
                {
                    Width = 16, Height = 16, CornerRadius = Shape.PillCorner(16), Margin = new Thickness(3, 0, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
                    TranslationTransition = new Vector3Transition { Duration = Motion.Fast },
                };
                parts.Track = new Border { Width = 44, Height = 24, CornerRadius = Shape.PillCorner(24), BorderThickness = new Thickness(1.5), Child = parts.Knob };
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Children = { parts.SwitchText, parts.Track },
                };
                OnControlTap(right, index, () =>
                {
                    if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                    UiSound.Play(ElementSoundKind.Invoke);
                    r.Adjust?.Invoke(+1);
                    RefreshValues();
                });
            }
            else if (r.IsPicker && r.Invoke == null && r.Options!.Count == 2 && !r.ChoiceList)
            {
                var segments = new StackPanel { Orientation = Orientation.Horizontal };
                parts.Segments = new (Border, TextBlock)[2];
                for (int option = 0; option < 2; option++)
                {
                    int chosen = option;
                    var label = new TextBlock { Text = r.Options[option], FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center };
                    var box = new Border { CornerRadius = Shape.PillCorner(24), Padding = new Thickness(12, 3, 12, 4), Child = label, Background = new SolidColorBrush(Colors.Transparent) };
                    parts.Segments[option] = (box, label);
                    segments.Children.Add(box);
                    OnControlTap(box, index, () =>
                    {
                        if (chosen == r.SelectedIndex || ThemePreview.Holds(PreviewGate.SaveSetting)) return;
                        UiSound.Play(ElementSoundKind.Invoke);
                        r.Choose!(chosen);
                        RefreshValues();
                    });
                }
                right = new Border
                {
                    CornerRadius = Shape.PillCorner(28), Padding = new Thickness(2), BorderThickness = new Thickness(1),
                    BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
                    VerticalAlignment = VerticalAlignment.Center, Child = segments,
                };
            }
            else if (r.IsPicker && r.Invoke == null)
            {
                value = new TextBlock { FontSize = TypeRamp.BodyLarge, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Colors.Transparent),
                    Children = { value, new FontIcon { Glyph = "", FontSize = TypeRamp.Label, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center } },
                };
                OnControlTap(right, index, () => OpenChoices(r));
            }
            else if (r.Stepper && r.Adjust != null && r.Invoke == null)
            {
                value = new TextBlock { FontSize = TypeRamp.BodyLarge, Opacity = 0.85, VerticalAlignment = VerticalAlignment.Center, TextAlignment = TextAlignment.Center, MinWidth = 44 };
                var down = StepArrow("");
                var up = StepArrow("");
                OnControlTap(down, index, () => Step(-1));
                OnControlTap(up, index, () => Step(+1));
                right = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
                    Children = { down, WithFraction(r, value), up },
                };
            }
            else if (r.Value != null || r.Adjust != null || r.OpensPage)
            {
                value = new TextBlock { FontSize = TypeRamp.BodyLarge, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                right = WithFraction(r, value);
                if (r.Busy != null)
                {
                    parts.Ring = new ProgressRing
                    {
                        Width = 18, Height = 18, IsActive = false, Visibility = Visibility.Collapsed,
                        Foreground = Palette.AccentBrush, VerticalAlignment = VerticalAlignment.Center,
                    };
                    right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { parts.Ring, right } };
                }
            }
            // A tag before whatever is at the right (a row with nothing there gets an empty value beside it).
            if (r.Tag != null && !r.Fact)
            {
                if (value == null)
                {
                    value = new TextBlock { FontSize = TypeRamp.BodyLarge, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
                    right ??= value;
                }
                right = WithTag(value, right ?? value);
            }
            if (right != null)
            {
                SetColumn(right, 2);
                grid.Children.Add(right);
            }
            grid.Tapped += (_, _) => RowTap(index);

            var card = new Border
            {
                Background = r.Fact ? null : new SolidColorBrush(Palette.Surface),
                CornerRadius = Shape.CornerMedium,
                Child = grid,
            };
            parts.Card = card;
            FrameworkElement el = card;
            if (r.Indent)
            {
                card.Margin = new Thickness(IndentWidth, 0, 0, 0);
                var wrap = new Grid();
                // A short elbow from the row above into this one.
                wrap.Children.Add(new Border
                {
                    Width = 12, Height = 30, Margin = new Thickness(14, -4, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                    BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Stronger)),
                    BorderThickness = new Thickness(1.5, 0, 0, 1.5), CornerRadius = new CornerRadius(0, 0, 0, Shape.RadiusSmall),
                });
                wrap.Children.Add(card);
                el = wrap;
            }
            _values.Add(value);
            _parts.Add(parts);
            _plainDetails.Add(null);
            _fits.Add((null, null, null, null));
            _rowElements.Add(card);
            _rows.Children.Add(el);
            UpdateValue(index);
        }

        private static Border StepArrow(string glyph) => new()
        {
            Width = 30, Height = 30, CornerRadius = Shape.PillCorner(30),
            BorderThickness = new Thickness(1.2),
            BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
            Background = new SolidColorBrush(Colors.Transparent),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new FontIcon { Glyph = glyph, FontSize = TypeRamp.Caption },
        };

        /// <summary>A tap on a row's own control (switch, segment, arrow, picker) selects the row and acts at once.</summary>
        private void OnControlTap(UIElement control, int index, Action act) => control.Tapped += (_, e) =>
        {
            e.Handled = true;
            if (index >= _items.Count || !Selectable(index)) return;
            Move(index, true);
            RowTapped?.Invoke();
            act();
        };

        private void RowTap(int index)
        {
            if (index >= _items.Count || !Selectable(index)) return;
            if (RowHeld)
            {
                // The held row goes where the tap was, and is put down there.
                RowTapped?.Invoke();
                if (index != Index && _items[index].Movable) MoveHeld(index, index < Index ? -1 : +1);
                PutDown(kept: true);
                return;
            }
            bool alreadySelected = Index == index;
            Move(index, true);
            RowTapped?.Invoke();
            if (!alreadySelected && !TapInvokes) return;
            // A tap on the focused row of a list that moves rows picks it up, as A does.
            if (MoveRow != null && _items[index].Movable) PickUp();
            else InvokeCurrent();
        }

        private void OpenChoices(PadRow r)
        {
            UiSound.Play(ElementSoundKind.Invoke);
            if (ChoicesRequested != null) ChoicesRequested(r);
            else if (!ThemePreview.Holds(PreviewGate.SaveSetting)) { r.Adjust?.Invoke(+1); RefreshValues(); }
        }

        public void RefreshValues()
        {
            for (int i = 0; i < _items.Count; i++) UpdateValue(i);
            // A row that just became blocked can't keep the focus.
            if (_settingsRows && Index >= 0 && !Selectable(Index))
            {
                int next = NextSelectable(Index, +1);
                if (next < 0) next = NextSelectable(Index, -1);
                if (next >= 0) Move(next, false);
                else { Index = -1; _highlight.Visibility = Visibility.Collapsed; }
            }
            Updated?.Invoke();
        }

        private void UpdateValue(int i)
        {
            var row = _items[i];
            if (_bars.TryGetValue(i, out var b) && row.Fraction is { } f)
                SliderMotion.To(b.Fill, 140 * Math.Clamp(f(), 0, 1), w =>
                {
                    b.Fill.Width = w;
                    b.Knob.Margin = new Thickness(Math.Clamp(w - 7, 0, 126), 0, 0, 0);
                });
            if (_values[i] is TextBlock tb)
            {
                var v = row.Value?.Invoke() ?? "";
                if (_parts[i] != null && (row.Fact || row.Stepper || row.IsPicker)) tb.Text = v;
                else
                {
                    bool showArrows = row.Adjust != null && (!_settingsRows || (_editingValue && i == Index));
                    tb.Text = showArrows ? "‹  " + v + "  ›"
                        : row.OpensPage ? (string.IsNullOrEmpty(v) ? "›" : v + "  ›") : v;
                }
            }
            if (_parts[i] is not { } parts)
            {
                UpdatePlainExtras(i, row);
                return;
            }

            string? blocked = row.Blocked?.Invoke();
            parts.Card.Opacity = !row.Enabled || blocked != null || row.Dimmed?.Invoke() == true ? 0.45 : 1;
            if (parts.Summary != null)
            {
                string? summary = row.Summary?.Invoke();
                parts.Summary.Text = summary ?? "";
                parts.Summary.Visibility = string.IsNullOrEmpty(summary) ? Visibility.Collapsed : Visibility.Visible;
            }
            UpdateChipsAndTag(i, row);
            if (parts.NoteLine != null)
            {
                string? note = blocked ?? row.Note?.Invoke();
                parts.NoteText!.Text = note ?? "";
                parts.NoteLine.Visibility = note == null ? Visibility.Collapsed : Visibility.Visible;
            }
            UpdateDetail(i);
            if (parts.Ring != null)
            {
                bool busy = row.Busy?.Invoke() == true;
                if (parts.Ring.IsActive != busy)
                {
                    parts.Ring.IsActive = busy;
                    parts.Ring.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            if (parts.Track != null)
            {
                bool on = row.IsOn!();
                parts.SwitchText!.Text = L10n.Get(on ? "On" : "Off");
                parts.Track.Background = on ? Palette.AccentBrush : new SolidColorBrush(Colors.Transparent);
                parts.Track.BorderBrush = on ? Palette.AccentBrush : new SolidColorBrush(Palette.LightAt(Theming.Opacity.Half));
                parts.Knob!.Background = new SolidColorBrush(on ? AccentDark : Palette.OverlayLight);
                parts.Knob.Translation = new Vector3(on ? 20 : 0, 0, 0);
            }
            if (parts.Segments != null)
            {
                int selected = row.SelectedIndex;
                for (int s = 0; s < parts.Segments.Length; s++)
                {
                    var (box, label) = parts.Segments[s];
                    box.Background = s == selected ? Palette.AccentBrush : new SolidColorBrush(Colors.Transparent);
                    label.Foreground = new SolidColorBrush(s == selected ? AccentDark : Palette.LightAt(Theming.Opacity.Text));
                }
            }
        }

        /// <summary>Plain lists: a row's chips lit, its tag shown and its dimming, as they are now.</summary>
        private void UpdatePlainExtras(int i, PadRow row)
        {
            if (row.Header) return;
            UpdateChipsAndTag(i, row);
            if (row.Dimmed != null && i < _rowElements.Count)
                _rowElements[i].Opacity = !row.Enabled ? 0.4 : row.Dimmed() ? 0.5 : 1;
        }

        /// <summary>
        /// A row's chips lit and its tag shown (and lit), as they are now. Plain and settings lists. Written only when the
        /// lit chip, the tag or the colours changed since the row was last drawn, with brushes shared by the list (Ink).
        /// </summary>
        private void UpdateChipsAndTag(int i, PadRow row)
        {
            if (_chips.TryGetValue(i, out var chips))
            {
                int lit = row.ChipLit?.Invoke() ?? -1;
                var ink = Ink();
                if (!_chipsDrawn.TryGetValue(i, out var drawn) || drawn.Lit != lit || drawn.Ink != ink)
                {
                    _chipsDrawn[i] = (lit, ink);
                    for (int c = 0; c < chips.Length; c++)
                    {
                        var (box, text) = chips[c];
                        box.Background = c == lit ? ink.LitBrush : ink.QuietBrush;
                        text.Foreground = c == lit ? Palette.AccentBrush : ink.TextBrush;
                    }
                }
            }
            if (_tags.TryGetValue(i, out var tag))
            {
                string? said = row.Tag?.Invoke();
                bool? lit = row.TagLit?.Invoke();
                var ink = Ink();
                if (_tagsDrawn.TryGetValue(i, out var drawn) && drawn.Said == said && drawn.Lit == lit && drawn.Ink == ink) return;
                _tagsDrawn[i] = (said, lit, ink);
                tag.Text.Text = said ?? "";
                tag.Box.Visibility = said == null ? Visibility.Collapsed : Visibility.Visible;
                tag.Value.Opacity = said == null ? 0.8 : 0.5;
                if (lit is bool on)
                {
                    tag.Box.Background = on ? ink.LitBrush : ink.TagQuietBrush;
                    tag.Text.Foreground = on ? Palette.AccentBrush : ink.TextBrush;
                }
            }
        }

        /// <summary>Plain lists: change a row's description line (only rows built with a <see cref="PadRow.Detail"/> have one).</summary>
        internal void SetDetail(int i, string? text)
        {
            if (i < 0 || i >= _plainDetails.Count || _plainDetails[i] is not { } plain || plain.Text.Text == (text ?? "")) return;
            plain.Text.Text = text ?? "";
            UpdateDetail(i);
        }

        /// <summary>A plain row's height while its description line shows.</summary>
        private double DetailRowHeight => DetailItemHeight ?? ItemHeight + 18;

        /// <summary>The list sets its rows' heights itself (the Settings rail fits every category on screen): rows can't grow.</summary>
        private bool FixedRowHeights => DetailItemHeight != null;

        /// <summary>A plain row is this high: exactly, where the list sets its rows' heights, otherwise at least (it grows with its focused words).</summary>
        private void SetRowHeight(Grid row, double height)
        {
            if (FixedRowHeights)
            {
                // As before: no room above and below the words in a row of a set height (the rail's can be 36 high).
                row.Padding = new Thickness(16, 0, 16, 0);
                row.MinHeight = 0;
                row.Height = height;
            }
            else
            {
                row.Padding = new Thickness(16, 8, 16, 8);
                row.Height = double.NaN;
                row.MinHeight = height;
            }
        }

        /// <summary>Plain lists: tells row <paramref name="i"/>'s words whether it has the cursor (shown whole) or not (one line).</summary>
        private void UpdateFocus(int i)
        {
            if (i < 0 || i >= _fits.Count) return;
            bool focused = i == Index && _lookFocused;
            var (label, detail, _, _) = _fits[i];
            if (label != null) label.Focused = focused;
            if (detail != null)
            {
                detail.Overflow = FixedRowHeights ? TextOverflow.Scroll : TextOverflow.Wrap;
                detail.Focused = focused;
            }
        }

        /// <summary>
        /// Plain lists: row <paramref name="i"/>'s glyph across its two lines, or level with its title once the row has
        /// grown past its height (its description shown whole on more lines). True when that changed.
        /// </summary>
        private bool AlignLead(int i)
        {
            if (i < 0 || i >= _fits.Count || _fits[i] is not { Lead: { } lead, Detail: not null, Row: { } row }) return false;
            bool grown = i == Index && !FixedRowHeights && row.ActualHeight > row.MinHeight + 0.5;
            int span = grown ? 1 : 2;
            if (GetRowSpan(lead) == span) return false;
            SetRowSpan(lead, span);
            return true;
        }

        /// <summary>A settings row's description: always on facts and disabled rows, otherwise only on the focused row.</summary>
        private void UpdateDetail(int i)
        {
            if (i >= 0 && i < _plainDetails.Count && _plainDetails[i] is { } plain)
            {
                // An empty line is dropped only where the list sets its own row heights (the rail); elsewhere as before.
                bool shown = (plain.Text.Text.Length > 0 || DetailItemHeight == null) && (!DetailOnlyWhenFocused || i == Index);
                plain.Text.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
                SetRowHeight(plain.Row, shown ? DetailRowHeight : ItemHeight);
                return;
            }
            if (i < 0 || i >= _parts.Count || _parts[i]?.Detail is not { } detail) return;
            var row = _items[i];
            bool show = row.Fact || !row.Enabled || (_showFocusedDetail && i == Index);
            detail.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>Handle a controller press. Returns false if the list didn't use it.</summary>
        public bool Handle(PadButton b)
        {
            if (RowHeld)
            {
                switch (b)
                {
                    case PadButton.Up: MoveHeld(NextSelectable(Index, -1), -1); return true;
                    case PadButton.Down: MoveHeld(NextSelectable(Index, +1), +1); return true;
                    case PadButton.A: PutDown(kept: true); return true;
                    case PadButton.B: return PutBack();
                    // Nothing else acts on the list while a row is held.
                    default: return true;
                }
            }
            if (b == PadButton.A && MoveRow != null && Current is { Movable: true } && Selectable(Index))
            {
                PickUp();
                return true;
            }
            switch (b)
            {
                case PadButton.Up: return Move(NextSelectable(Index, -1), true);
                case PadButton.Down: return Move(NextSelectable(Index, +1), true);
                case PadButton.Left when Current?.Adjust != null: return Step(-1);
                case PadButton.Right when Current?.Adjust != null: return Step(+1);
                case PadButton.A: InvokeCurrent(); return true;
            }
            return false;
        }

        /// <summary>Left / right on an adjustable row; at either end the value knocks against it instead.</summary>
        private bool Step(int dir)
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return true;
            var row = Current!;
            string? before = row.Value?.Invoke();
            double? fBefore = row.Fraction?.Invoke();
            row.Adjust!(dir);
            RefreshValues();
            bool stuck = row.Fraction != null
                ? row.Fraction() is var fa && Math.Abs(fa - fBefore!.Value) < 0.0001 && (dir < 0 ? fa <= 0.001 : fa >= 0.999)
                : row.Value != null && before == row.Value();
            if (stuck)
            {
                var target = _bars.TryGetValue(Index, out var b) ? (UIElement)b.Fill.Parent : _values[Index];
                if (target != null) SliderMotion.Bump(target, dir);
            }
            else UiSound.Play(ElementSoundKind.Focus);
            return true;
        }

        /// <summary>The focused row picked up (<see cref="MoveRow"/>): the highlight is drawn held until it is put down.</summary>
        private void PickUp()
        {
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            _heldFrom = Index;
            UiSound.Play(ElementSoundKind.Invoke);
            SetHighlight(_lookFocused, _lookRail);
            Updated?.Invoke();
        }

        /// <summary>
        /// The row held moved to <paramref name="to"/> (another movable row's place): the host moves it and the rows are
        /// drawn again in their new order, the highlight gliding after it. At the ends, or where it can't go, it knocks
        /// (<paramref name="dir"/>: the way it was pushed).
        /// </summary>
        private void MoveHeld(int to, int dir)
        {
            int from = Index;
            var rows = to >= 0 && to < _items.Count && _items[to].Movable ? MoveRow?.Invoke(from, to) : null;
            if (rows == null)
            {
                if (from >= 0 && from < _rowElements.Count) SliderMotion.Bump(_rowElements[from], dir);
                return;
            }
            SetRows(rows, to);
            PlaceHighlightOnceLaidOut(glide: true);
            UiSound.Play(ElementSoundKind.Focus);
        }

        /// <summary>The row held is put down where it is (<paramref name="kept"/>), or has been put back where it was.</summary>
        private void PutDown(bool kept)
        {
            if (!RowHeld) return;
            _heldFrom = -1;
            UiSound.Play(kept ? ElementSoundKind.Invoke : ElementSoundKind.Hide);
            SetHighlight(_lookFocused, _lookRail);
            Dropped?.Invoke(kept);
            RefreshValues();
        }

        /// <summary>
        /// B while a row is held: it goes back where it was picked up from, and is put down there. False when no row is
        /// held (B does what it always does).
        /// </summary>
        public bool PutBack()
        {
            if (!RowHeld) return false;
            int from = _heldFrom;
            if (Index != from && MoveRow?.Invoke(Index, from) is { } rows)
            {
                SetRows(rows, from);
                PlaceHighlightOnceLaidOut(glide: true);
            }
            PutDown(kept: false);
            return true;
        }

        private void InvokeCurrent()
        {
            var r = Current;
            if (r == null || !Selectable(Index)) return;
            if (_settingsRows && r.Invoke == null)
            {
                // Steppers change with ←/→ (or their arrows), and a long picker (or a choice list) opens its choice list.
                if (r.Stepper) return;
                if (r.IsPicker && (r.Options!.Count > 2 || r.ChoiceList)) { OpenChoices(r); return; }
            }
            // A theme preview holds back every change a list makes (docs/theme-packages.md, section 4).
            bool changes = ThemePreview.RowChanges(r.Invoke != null, r.Adjust != null, _settingsRows, r.OpensPage, r.ChangesNothing);
            if (changes && ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            UiSound.Play(ElementSoundKind.Invoke);
            if (r.Invoke != null) r.Invoke();
            else r.Adjust?.Invoke(+1);
            RefreshValues();
        }

        private int NextSelectable(int from, int dir)
        {
            for (int i = from + dir; i >= 0 && i < _items.Count; i += dir)
                if (Selectable(i)) return i;
            return -1;
        }

        private bool Move(int i, bool animate)
        {
            if (i < 0 || i == Index) return false;
            int before = Index;
            Index = i;
            _highlight.Visibility = Visibility.Visible;
            if (animate) UiSound.Play(ElementSoundKind.Focus);
            UpdateFocus(before);
            UpdateFocus(i);
            if (_showFocusedDetail || DetailOnlyWhenFocused)
            {
                UpdateDetail(before);
                UpdateDetail(i);
            }
            // The focused row's words (its description, shown whole) change its height: lay out first, then place the highlight.
            if (_showFocusedDetail || DetailOnlyWhenFocused || (!FixedRowHeights && _fits.Exists(f => f.Label != null)))
            {
                _rows.UpdateLayout();
                // The glyph goes level with the title of a row that grew, back across both lines of one that shrank.
                bool aligned = AlignLead(before);
                if (AlignLead(i) || aligned) _rows.UpdateLayout();
            }
            PlaceHighlight(animate);
            Updated?.Invoke();
            return true;
        }

        private void PlaceHighlight(bool animate)
        {
            if (Index < 0 || Index >= _rowElements.Count) return;
            var el = _rowElements[Index];
            if (el.ActualHeight <= 0) return; // re-placed from SizeChanged once laid out
            Point at;
            try { at = el.TransformToVisual(_rows).TransformPoint(new Point(0, 0)); }
            catch { return; } // not in the visual tree yet
            _highlight.Height = el.ActualHeight;
            _highlight.Margin = new Thickness(at.X, 0, 0, 0);
            _highlight.Translation = new Vector3(0, (float)at.Y, 0);
            el.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = animate, VerticalAlignmentRatio = 0.5 });
        }
    }
}
