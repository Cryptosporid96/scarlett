using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;

namespace Scarlett.Controls
{
    /// <summary>
    /// The menu of a group label (A B X Y, the D-pad): one row per button with two cells, Primary function and
    /// Secondary function, then a note and action rows (set a paddle to Secondary function, reset). ↑↓ move between
    /// rows, ←→ between the two cells, A opens the focused cell (or runs the action). Greyed cells can't be focused.
    /// </summary>
    internal sealed class ControllerSlotTable : Grid
    {
        /// <summary>One button: its name and both cells (text, whether it is changed, and why it can't be edited now).</summary>
        internal sealed record SlotRow(GamepadInputId Id, string Name, string Primary, bool PrimaryChanged, string? PrimaryBlocked,
            string Secondary, bool SecondaryChanged, string? SecondaryBlocked);

        /// <summary>A row under the buttons that does something when pressed.</summary>
        internal sealed record ActionRow(string Label, string Glyph, Action Invoke);

        private static SolidColorBrush CardBrush => Palette.SharedPaint(Palette.Surface);
        private static SolidColorBrush FocusedBrush => Palette.SharedPaint(Palette.SurfaceFocused);
        private static readonly SolidColorBrush Transparent = new(Colors.Transparent);
        private static SolidColorBrush White => Palette.FocusRingBrush;

        private readonly Grid _grid = new() { ColumnSpacing = 8, RowSpacing = 6 };
        private readonly ScrollViewer _scroll;
        private IReadOnlyList<SlotRow> _slots = Array.Empty<SlotRow>();
        private IReadOnlyList<ActionRow> _actions = Array.Empty<ActionRow>();
        private bool _showSecondary;
        /// <summary>The focusable boxes: per button its two cells (null where there is none), then one per action.</summary>
        private readonly List<Border?[]> _boxes = new();
        private int _line, _col;

        /// <summary>A pressed (or a tap) on a cell: open the assign page for that button and slot.</summary>
        public event Action<GamepadInputId, MapSlot>? CellInvoked;
        /// <summary>The focus moved (the page redraws its picture and hints).</summary>
        public event Action? FocusMoved;
        /// <summary>The table was touched: the host should give it the controller focus first.</summary>
        public Action? Touched { get; set; }

        /// <summary>The button of the focused cell (null on an action row).</summary>
        public GamepadInputId? FocusedButton => _line < _slots.Count ? _slots[_line].Id : null;

        public ControllerSlotTable()
        {
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 96 });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _scroll = new ScrollViewer
            {
                Content = _grid, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollMode = ScrollMode.Disabled,
            };
            Children.Add(_scroll);
        }

        /// <summary>Lay the table out again (after any change), keeping the focus where it was when it still can be.</summary>
        public void SetContent(IReadOnlyList<SlotRow> slots, IReadOnlyList<ActionRow> actions, string? note, bool showSecondary)
        {
            _slots = slots;
            _actions = actions;
            _showSecondary = showSecondary;
            _grid.Children.Clear();
            _grid.RowDefinitions.Clear();
            _boxes.Clear();
            _grid.ColumnDefinitions[2].Width = showSecondary ? new GridLength(1, GridUnitType.Star) : new GridLength(0);

            int row = 0;
            AddRow();
            Add(Heading(L10n.Get("PrimaryFunction")), row, 1);
            if (showSecondary) Add(Heading(L10n.Get("SecondaryFunction")), row, 2);
            for (int i = 0; i < slots.Count; i++)
            {
                var slot = slots[i];
                row = AddRow();
                Add(new TextBlock
                {
                    Text = slot.Name, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(4, 0, 4, 0),
                }, row, 0);
                var cells = new Border?[2];
                cells[0] = Cell(slot.Primary, slot.PrimaryChanged, slot.PrimaryBlocked, i, 0);
                Add(cells[0]!, row, 1);
                if (showSecondary)
                {
                    cells[1] = Cell(slot.Secondary, slot.SecondaryChanged, slot.SecondaryBlocked, i, 1);
                    Add(cells[1]!, row, 2);
                }
                _boxes.Add(cells);
            }
            if (!string.IsNullOrEmpty(note))
            {
                row = AddRow();
                var line = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6, Opacity = 0.7, Margin = new Thickness(4, 4, 0, 4),
                    Children =
                    {
                        new FontIcon { Glyph = "", FontSize = TypeRamp.Label, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 0, 0) },
                        new TextBlock { Text = note, FontSize = TypeRamp.Label, TextWrapping = TextWrapping.WrapWholeWords, MaxWidth = 640 },
                    },
                };
                Add(line, row, 0, span: 3);
            }
            for (int i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                row = AddRow();
                int line = slots.Count + i;
                var box = Box(new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 12,
                    Children =
                    {
                        new FontIcon { Glyph = action.Glyph, FontSize = TypeRamp.Subtitle, VerticalAlignment = VerticalAlignment.Center },
                        new TextBlock { Text = action.Label, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    },
                }, line, 0);
                Add(box, row, 0, span: 3);
                _boxes.Add(new Border?[] { box, null });
            }

            // Keep the focus on the same row and cell if it can still be focused, else the nearest one that can.
            _line = Math.Clamp(_line, 0, Math.Max(0, _boxes.Count - 1));
            if (!Selectable(_line, _col)) _col = Selectable(_line, 0) ? 0 : 1;
            if (!Selectable(_line, _col)) FocusNearest();
            Paint();
        }

        public bool Handle(PadButton button)
        {
            switch (button)
            {
                case PadButton.Up: Step(-1); return true;
                case PadButton.Down: Step(+1); return true;
                case PadButton.Left:
                    if (_line >= _slots.Count || _col == 0 || !Selectable(_line, 0)) return false;
                    _col = 0;
                    Moved();
                    return true;
                case PadButton.Right:
                    if (_line < _slots.Count && _col == 0 && Selectable(_line, 1)) { _col = 1; Moved(); }
                    return true;
                case PadButton.A:
                    Invoke();
                    return true;
            }
            return false;
        }

        private void Step(int dir)
        {
            for (int line = _line + dir; line >= 0 && line < _boxes.Count; line += dir)
            {
                if (Selectable(line, _col)) { _line = line; Moved(); return; }
                int other = 1 - _col;
                if (line < _slots.Count && Selectable(line, other)) { _line = line; _col = other; Moved(); return; }
                if (line >= _slots.Count) { _line = line; _col = 0; Moved(); return; }
            }
        }

        private void FocusNearest()
        {
            for (int line = 0; line < _boxes.Count; line++)
                for (int col = 0; col < 2; col++)
                    if (Selectable(line, col)) { _line = line; _col = col; return; }
        }

        private bool Selectable(int line, int col)
        {
            if (line < 0 || line >= _boxes.Count) return false;
            if (line >= _slots.Count) return col == 0;
            var slot = _slots[line];
            return col == 0 ? slot.PrimaryBlocked == null : _showSecondary && slot.SecondaryBlocked == null;
        }

        private void Invoke()
        {
            if (!Selectable(_line, _col)) return;
            UiSound.Play(ElementSoundKind.Invoke);
            if (_line < _slots.Count) CellInvoked?.Invoke(_slots[_line].Id, _col == 0 ? MapSlot.Primary : MapSlot.Secondary);
            else _actions[_line - _slots.Count].Invoke();
        }

        private void Moved()
        {
            UiSound.Play(ElementSoundKind.Focus);
            Paint();
            FocusMoved?.Invoke();
        }

        private void Paint()
        {
            for (int line = 0; line < _boxes.Count; line++)
                for (int col = 0; col < 2; col++)
                {
                    if (_boxes[line][col] is not { } box) continue;
                    bool focused = line == _line && col == _col;
                    box.Background = focused ? FocusedBrush : CardBrush;
                    box.BorderBrush = focused ? White : Transparent;
                    if (focused) box.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0.5 });
                }
        }

        private Border Cell(string text, bool changed, string? blocked, int line, int col)
        {
            var content = new StackPanel { Spacing = 2 };
            content.Children.Add(new TextBlock
            {
                Text = text, FontSize = TypeRamp.BodyLarge, MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
                FontWeight = changed ? TypeRamp.SemiBold : TypeRamp.Regular, Opacity = changed ? 1 : 0.55,
            });
            var box = Box(content, line, col);
            if (blocked != null) box.Opacity = 0.45;
            return box;
        }

        private Border Box(UIElement content, int line, int col)
        {
            var box = new Border
            {
                Background = CardBrush, CornerRadius = Shape.CornerMedium, BorderThickness = new Thickness(2), BorderBrush = Transparent,
                Padding = new Thickness(12, 8, 12, 8), MinHeight = 42, Child = content,
            };
            box.Tapped += (_, e) =>
            {
                e.Handled = true;
                if (!Selectable(line, col)) return;
                Touched?.Invoke();
                _line = line;
                _col = col;
                Paint();
                FocusMoved?.Invoke();
                Invoke();
            };
            return box;
        }

        private static TextBlock Heading(string text) => new()
        {
            Text = text, FontSize = TypeRamp.BodySmall, FontWeight = TypeRamp.SemiBold, Opacity = 0.6, Margin = new Thickness(4, 0, 0, 0),
        };

        private int AddRow()
        {
            _grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            return _grid.RowDefinitions.Count - 1;
        }

        private void Add(FrameworkElement element, int row, int column, int span = 1)
        {
            SetRow(element, row);
            SetColumn(element, column);
            if (span > 1) SetColumnSpan(element, span);
            _grid.Children.Add(element);
        }
    }
}
