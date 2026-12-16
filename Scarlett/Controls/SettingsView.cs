using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Scarlett.Layout;
using Scarlett.Layout.Rendering;
using Scarlett.Services;
using Scarlett.Surfaces;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;

namespace Scarlett.Controls
{
    /// <summary>
    /// The Settings screen, in one of two layouts. The sidebar ("rail"): the categories in a column on the left, the
    /// focused category's rows in the middle, the preview on the right. The hub: a grid of category tiles
    /// (<see cref="SettingsHub"/>); a tile opens a full-width page of that category's rows and the same preview, with a
    /// Back chip, the breadcrumb and an LB / RB switcher in the head. Both share the pages, rows, choice lists, extra
    /// actions, sub-pages and <see cref="Rebuild"/>; only the way to the categories differs. Which category is open, and
    /// where a rebuild, a layout switch or LB / RB take it, is the model's (<see cref="SettingsViewModel"/>). Below the
    /// head, the rail, the page (the rows and the preview) and the hub's tiles are arranged from Settings' layout
    /// (Themes/scarlett.default/layouts/settings.json, <see cref="SettingsLayout"/>), and the cursor moves between them as
    /// its regions' named moves say.
    /// </summary>
    internal sealed class SettingsView : Grid
    {
        /// <summary>
        /// A category of settings. <paramref name="Id"/> is stable (not localized): rebuilds find the current category by it.
        /// <paramref name="Summary"/>: a short line about its current state (under the rail entry; the hub's tile text).
        /// <paramref name="CustomPage"/>: instead of rows, a page with a body and input of its own (the Controller picture),
        /// shown wide (no preview column). Its <see cref="PadPanel.ExtraInput"/> gets every button but LB / RB first; what it
        /// leaves (B, ← at its left edge) works as on any category page. Built again on every rebuild.
        /// <paramref name="Opened"/>: called whenever the category's page is shown (again after a rebuild), for work only
        /// worth doing once someone looks at it (Storage measures game folders then). Must be cheap to call again.
        /// </summary>
        internal sealed record Category(string Id, string Name, string Glyph, IReadOnlyList<PadRow> Rows, Func<string>? Summary = null,
            Func<PadPanel>? CustomPage = null, Action? Opened = null)
        {
            /// <summary>Has something to show: rows, or a page of its own.</summary>
            public bool HasContent => Rows.Count != 0 || CustomPage != null;
        }

        /// <summary>
        /// Where a Settings screen is, to open the other layout at the same place: the category (<paramref name="Id"/>; on
        /// the hub, the focused tile's), the focused row's label when inside a category, and every category's focused row.
        /// </summary>
        internal sealed record Position(string? Id, string? Row, bool InCategory, IReadOnlyDictionary<string, string> Rows);

        /// <summary>
        /// A page in the middle column. <paramref name="Choices"/>: the picker row whose choice list this page is.
        /// <paramref name="Id"/>: the category's id, for a category page.
        /// </summary>
        private sealed record Page(string Name, PadPanel Panel, string? Detail, bool Wide, PadRow? Choices = null, string? Id = null)
        {
            public double ScrollOffset { get; set; }
        }

        private static SolidColorBrush Surface => Palette.SharedPaint(Palette.Surface);
        private static SolidColorBrush Divider => Palette.SharedPaint(Palette.Divider);
        private static SolidColorBrush Dim => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Half));
        private readonly PadList _rail = new() { DetailOnlyWhenFocused = true };
        /// <summary>The rail entries' (or tiles') summary lines, by category index (null: the category has none).</summary>
        private Func<string>?[] _summaries = Array.Empty<Func<string>?>();
        /// <summary>How the rail is laid out now (see <see cref="FitRail"/>): every summary, or only the selected one's.</summary>
        private (bool All, double Plain, double WithSummary) _railFit = (false, RailPlainRow, RailPlainRow);
        // Rail rows: a label alone is RailPlainRow high, a label with its summary at least RailSummaryRow.
        private static double RailPlainRow => Metrics.Settings.RailPlainRow;
        private static double RailSummaryRow => Metrics.Settings.RailSummaryRow;
        private static double RailMinRow => Metrics.Settings.RailMinRow;
        private static double RailMaxRow => Metrics.Settings.RailMaxRow;
        private readonly Grid _pages = new();
        private readonly TextBlock _breadcrumb = new()
        {
            FontSize = TypeRamp.Title,
            FontWeight = TypeRamp.SemiBold,
            MaxLines = 2,
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(12, 0, 0, 12),
        };
        /// <summary>The preview pane's text and picture; not hit-testable, like before.</summary>
        private readonly StackPanel _preview = new() { Spacing = 12, IsHitTestVisible = false };
        /// <summary>The focused row's extra action (Y) as a touch button, under the preview.</summary>
        private readonly Border _extraButton;
        private readonly TextBlock _extraLabel = new() { FontSize = TypeRamp.BodySmall, VerticalAlignment = VerticalAlignment.Center };
        /// <summary>The focused row's action on X (<see cref="PadRow.XAction"/>) as a touch button, under the preview.</summary>
        private readonly Border _xButton;
        private readonly TextBlock _xLabel = new() { FontSize = TypeRamp.BodySmall, VerticalAlignment = VerticalAlignment.Center };
        private readonly Border _previewPane;
        private readonly ColumnDefinition _previewColumn = new() { Width = new GridLength(0.9, GridUnitType.Star) };
        /// <summary>The page: the rows and the preview beside them (in the hub layout, shown while a category is open).</summary>
        private readonly Grid _body = new() { ColumnSpacing = 18 };
        /// <summary>Where Settings' layout arranges the rail, the page and the hub's tiles, below the head.</summary>
        private readonly Grid _frame = new();
        /// <summary>The rail, the page and the hub's tiles as regions, with the moves between them, from Settings' layout.</summary>
        private readonly FocusGraph _focus;
        private readonly PadPanel _host;
        private readonly Func<IReadOnlyList<Category>> _build;
        private readonly SettingsViewModel _model;
        private Page[] _categories;
        /// <summary>The categories as last built, for laying the rail out again without building them.</summary>
        private Category[] _lastBuilt = Array.Empty<Category>();
        private readonly List<Page> _history = new();
        private bool _onRail = true;
        private bool _editingValue;
        private bool _rebuilding;
        /// <summary>Replaced by a view of the other layout: leaves the shared hints alone.</summary>
        private bool _detached;

        // ── Head ──
        /// <summary>"Settings", with the device at the right on the hub.</summary>
        private readonly Grid _topHead = new();
        private readonly Border _deviceChip;
        private readonly FontIcon _deviceGlyph = new() { FontSize = TypeRamp.Body, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _deviceName = new() { FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _deviceProfile = new() { FontSize = TypeRamp.BodySmall, Opacity = 0.65, VerticalAlignment = VerticalAlignment.Center };
        private Func<(string Glyph, string Name, string? Profile)>? _device;

        // ── Hub only ──
        private readonly SettingsHub? _tiles;
        /// <summary>The hub's page head: Back chip, breadcrumb, LB / RB switcher.</summary>
        private readonly Grid _pageHead = new() { ColumnSpacing = 18 };
        private readonly FontIcon _headGlyph = new() { FontSize = TypeRamp.Title, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _headCrumb = new()
        {
            FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold, MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
        };
        private readonly TextBlock _prevName = new() { FontSize = TypeRamp.Body, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _nextName = new() { FontSize = TypeRamp.Body, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _position = new() { FontSize = TypeRamp.Body, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
        /// <summary>The hub's grid of tiles is showing (no category open).</summary>
        private bool _hubShown;

        public PadPanel ActivePage => _history[^1].Panel;
        /// <summary>This view presents the hub layout (tiles, then full-width pages); otherwise the rail.</summary>
        public bool IsHub => _tiles != null;
        /// <summary>The device shown in the hub's header: a glyph, the detected hardware, and the chosen profile when it differs.</summary>
        public Func<(string Glyph, string Name, string? Profile)>? Device
        {
            get => _device;
            set { _device = value; RefreshDevice(); }
        }

        private int CurrentIndex => Math.Max(0, Array.IndexOf(_categories, _history[0]));
        /// <summary>A stepper, or an older row with only <see cref="PadRow.Adjust"/>: A enters value editing (←/→ change it).</summary>
        private bool CanEditValue => ActivePage.List.Current is { Adjust: not null, Invoke: null, IsSwitch: false, IsPicker: false };
        /// <summary>The row whose extra action Y runs: on a choice list, the picker it belongs to.</summary>
        private PadRow? ExtraRow => _onRail || _hubShown ? null : _history[^1].Choices ?? ActivePage.List.Current;
        private string? ExtraLabel => ExtraRow?.ExtraAction != null ? ExtraRow.ExtraLabel?.Invoke() : null;
        /// <summary>The row whose action X runs: the focused row of a category's page or a page inside it, not a choice list.</summary>
        private PadRow? XRow => _onRail || _hubShown || _history[^1].Choices != null ? null : ActivePage.List.Current;
        private string? XLabel => XRow?.XAction != null ? XRow.XLabel?.Invoke() : null;

        /// <param name="build">Builds every category with its rows; called again by <see cref="Rebuild"/>. Empty categories are left out.</param>
        /// <param name="hub">Present the hub layout (tiles, then full-width pages) instead of the rail.</param>
        /// <param name="layout">Settings' layout, resolved once (<see cref="SettingsArrangement.Resolve"/>), which this view is drawn from.</param>
        /// <param name="start">Open at this place (from the other layout's <see cref="Where"/>); null: the first category, on the rail / the hub.</param>
        public SettingsView(PadPanel host, Func<IReadOnlyList<Category>> build, SettingsViewModel model, LayoutPlan layout, bool hub = false, Position? start = null)
        {
            _host = host;
            _build = build;
            _model = model;
            var categories = Adopt(_build());
            int first = _model.Open(hub, Ids(categories), start?.Id, start?.Row, (i, row) => Holds(categories[i], row));
            _model.Moved = MoveTo;
            var rows = new Dictionary<string, string>(start?.Rows ?? new Dictionary<string, string>());
            if (start?.Row is { } startRow && first < categories.Length) rows[categories[first].Id] = startRow;
            _categories = categories.Select(category => NewPage(category, rows)).ToArray();
            if (hub) _tiles = new SettingsHub();

            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ── Head ──
            var head = new Grid { Margin = new Thickness(0, 0, 0, hub ? 16 : 20) };
            _deviceChip = BuildTopHead();
            head.Children.Add(_topHead);
            if (hub)
            {
                BuildPageHead();
                head.Children.Add(_pageHead);
            }
            Children.Add(head);

            // ── Body: the rail or the hub's tiles, and the page, where the layout puts them ──
            SetRow(_frame, 1);
            Children.Add(_frame);
            // The page: the rows, and the preview beside them (no preview for a wide page).
            _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            _body.ColumnDefinitions.Add(_previewColumn);

            var menu = new Grid();
            menu.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            menu.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            // On the hub the breadcrumb is in the page head.
            if (!hub) menu.Children.Add(_breadcrumb);
            SetRow(_pages, 1);
            menu.Children.Add(_pages);
            _body.Children.Add(menu);

            var extraContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { PadPanel.Glyph("Y"), _extraLabel } };
            _extraButton = Chip(extraContent);
            _extraButton.HorizontalAlignment = HorizontalAlignment.Left;
            _extraButton.Visibility = Visibility.Collapsed;
            _extraButton.Tapped += (_, e) =>
            {
                e.Handled = true;
                RunExtra();
            };
            var xContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { PadPanel.Glyph("X"), _xLabel } };
            _xButton = Chip(xContent);
            _xButton.HorizontalAlignment = HorizontalAlignment.Left;
            _xButton.Visibility = Visibility.Collapsed;
            _xButton.Tapped += (_, e) =>
            {
                e.Handled = true;
                RunX();
            };
            _previewPane = new Border
            {
                Background = Surface,
                Padding = new Thickness(20),
                CornerRadius = Shape.CornerLarge,
                Child = new ScrollViewer
                {
                    Content = new StackPanel { Spacing = 12, Children = { _preview, _xButton, _extraButton } },
                    VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                    HorizontalScrollMode = ScrollMode.Disabled,
                },
            };
            SetColumn(_previewPane, 1);
            _body.Children.Add(_previewPane);

            // The rail shows only in the rail layout and the tiles only in the hub layout: the other one's place holds an
            // empty element, which shows nothing.
            FrameworkElement rail = hub ? new Border { Visibility = Visibility.Collapsed } : new Border
            {
                BorderBrush = Divider,
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(0, 0, 12, 0),
                Child = _rail,
            };
            var drawn = SettingsArrangement.Draw(layout, _frame, new SurfaceBinding
            {
                Parts = new Dictionary<string, FrameworkElement>
                {
                    [SettingsLayout.Rail] = rail, [SettingsLayout.Page] = _body,
                    [SettingsLayout.Hub] = _tiles != null ? _tiles : new Border { Visibility = Visibility.Collapsed },
                },
                Dispatcher = DispatcherQueue,
            });
            _focus = SettingsLayout.Focus(drawn, hub, () => Enterable(ActivePage));

            if (_tiles != null)
            {
                SetTiles(first);
                _tiles.TileInvoked += OpenTile;
                _onRail = false;
            }
            else
            {
                ApplyRailFit(RailRows(categories), first);
                _rail.SizeChanged += (_, _) => FitRail();
                _rail.Updated += () => SelectCategory(_rail.Index);
                _rail.RowTapped += () =>
                {
                    if (_history.Count == 1) SetRailFocus(true);
                };
            }
            ShowPage(_categories[first]);

            bool inCategory = start?.InCategory == true && Enterable(ActivePage);
            if (_tiles != null) ShowHub(!inCategory, sound: false);
            else if (inCategory) SetRailFocus(false);
        }

        /// <summary>Where this screen is, for opening the other layout at the same place (see <see cref="Position"/>).</summary>
        internal Position Where()
        {
            var rows = new Dictionary<string, string>();
            foreach (var page in _categories)
                if (page.Id != null && page.Panel.List.Current is { } row) rows[page.Id] = row.Label;
            bool inCategory = IsHub ? !_hubShown : !_onRail;
            var category = IsHub && _hubShown && _tiles!.Index >= 0 && _tiles.Index < _categories.Length ? _categories[_tiles.Index] : _history[0];
            return new Position(category.Id, inCategory ? _history[0].Panel.List.Current?.Label : null, inCategory, rows);
        }

        /// <summary>This view was replaced (by the other layout): it no longer touches the shared panel.</summary>
        internal void Detach()
        {
            _detached = true;
            SetValueEditing(false);
            HidePage(_history[^1]);
        }

        /// <summary>The category has a row of this label (not a section header): the place another layout's row is in.</summary>
        private static bool Holds(Category category, string row) => category.Rows.Any(r => r.Label == row && !r.Header);

        private static string[] Ids(Category[] categories) => categories.Select(category => category.Id).ToArray();

        private Category[] Adopt(IReadOnlyList<Category> built)
        {
            var categories = built.Where(category => category.HasContent).ToArray();
            _lastBuilt = categories;
            _summaries = categories.Select(category => category.Summary).ToArray();
            return categories;
        }

        /// <summary>A category's page, focused on the row it last had (by label) when there is one.</summary>
        private static Page NewPage(Category category, IReadOnlyDictionary<string, string> rows, int fallback = 0)
        {
            if (category.CustomPage != null)
            {
                var custom = category.CustomPage();
                custom.Embed();
                return new Page(category.Name, custom, null, true, Id: category.Id);
            }
            int focus = rows.TryGetValue(category.Id, out var label) ? RowIndex(category, label) : -1;
            if (focus < 0) focus = fallback;
            return new Page(category.Name, CategoryPanel(category.Rows, Math.Max(0, focus)), null, false, Id: category.Id);
        }

        /// <summary>The focus can go into this category page: it has a row to focus, or a body of its own.</summary>
        private static bool Enterable(PadPanel page) => page.List.Index >= 0 || page.Body != null;

        private static int RowIndex(Category category, string label) =>
            category.Rows.ToList().FindIndex(row => row.Label == label && !row.Header);

        private PadRow[] RailRows(Category[] categories) =>
            // A category with a summary gets a description line (possibly empty for now), filled in by RefreshSummary.
            categories.Select(category => new PadRow
            {
                Label = category.Name, Glyph = category.Glyph,
                Detail = category.Summary == null ? null : Summary(category.Summary),
            }).ToArray();

        private void SetTiles(int focus) =>
            _tiles?.SetTiles(_lastBuilt.Select(category => (category.Name, category.Glyph,
                category.Summary == null ? "" : Summary(category.Summary))).ToList(), focus);

        private static string Summary(Func<string> summary)
        {
            try { return summary() ?? ""; }
            catch (Exception ex) { DebugLogger.Log($"[Settings] summary failed: {ex.Message}"); return ""; }
        }

        /// <summary>Re-read the summary line of one rail entry or tile (-1: all of them).</summary>
        private void RefreshSummary(int index = -1)
        {
            for (int i = 0; i < _summaries.Length; i++)
            {
                if ((index >= 0 && i != index) || _summaries[i] is not { } summary) continue;
                if (_tiles != null) _tiles.SetSummary(i, Summary(summary));
                else _rail.SetDetail(i, Summary(summary));
            }
        }

        private void RefreshDevice()
        {
            if (_tiles == null || _device == null)
            {
                _deviceChip.Visibility = Visibility.Collapsed;
                return;
            }
            try
            {
                var (glyph, name, profile) = _device();
                _deviceGlyph.Glyph = glyph;
                _deviceName.Text = name;
                _deviceProfile.Text = profile == null ? "" : "·  " + profile;
                _deviceProfile.Visibility = profile == null ? Visibility.Collapsed : Visibility.Visible;
                _deviceChip.Visibility = Visibility.Visible;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Settings] device name failed: {ex.Message}");
                _deviceChip.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// Lay the rail out for the height it has: a summary under every entry when they all fit, otherwise only under the
        /// selected one, with the plain rows shortened (down to <see cref="RailMinRow"/>) so the rail doesn't scroll.
        /// </summary>
        private void FitRail()
        {
            var fit = RailFit(_rail.ActualHeight, _categories.Length);
            if (fit == _railFit || _rail.ActualHeight <= 0) return;
            _railFit = fit;
            _rebuilding = true;
            ApplyRailFit(RailRows(_lastBuilt), Math.Max(0, _rail.Index));
            _rebuilding = false;
        }

        private static (bool All, double Plain, double WithSummary) RailFit(double height, int count)
        {
            if (height <= 0 || count == 0) return (false, RailPlainRow, RailPlainRow);
            if (count * RailSummaryRow <= height)
            {
                double row = Math.Min(RailMaxRow, Math.Floor(height / count));
                return (true, row, row);
            }
            double plain = Math.Clamp(Math.Floor((height - RailSummaryRow) / Math.Max(1, count - 1)), RailMinRow, RailPlainRow);
            return (false, plain, Math.Max(plain, RailSummaryRow));
        }

        private void ApplyRailFit(PadRow[] rows, int index)
        {
            _rail.DetailOnlyWhenFocused = !_railFit.All;
            _rail.ItemHeight = _railFit.Plain;
            _rail.DetailItemHeight = _railFit.WithSummary;
            _rail.SetRows(rows, index);
        }

        private static PadPanel CategoryPanel(IReadOnlyList<PadRow> rows, int focus = 0)
        {
            var panel = new PadPanel(PanelSide.Full, "", "", settingsRows: true);
            panel.List.ShowFocusedDetail = true;
            panel.List.SetRows(rows, focus);
            panel.Embed();
            return panel;
        }

        public bool Handle(PadButton button)
        {
            if (_detached) return false;
            if (_tiles != null && _hubShown) return HandleHub(_tiles, button);

            // A row picked up to be moved (PadList.MoveRow) has every press until it is put down: Up / Down move it, A puts
            // it down, B puts it back. Nothing else (another category, the row's other actions) acts meanwhile.
            if (!_onRail && ActivePage.List.RowHeld)
            {
                ActivePage.List.Handle(button);
                return true;
            }

            if (button is PadButton.LB or PadButton.RB)
            {
                _model.Run(button == PadButton.LB ? SettingsViewModel.PreviousCategory : SettingsViewModel.NextCategory);
                return true;
            }

            // pages with their own controls (like the key picker, or a category page with a body of its own) get the D-pad first
            if (!_onRail && !_editingValue && (_history.Count > 1 || ActivePage.Body != null) && ActivePage.ExtraInput?.Invoke(button) == true) return true;

            if (_editingValue)
            {
                if (button is PadButton.A or PadButton.B) SetValueEditing(false);
                else if (button is PadButton.Left or PadButton.Right) ActivePage.Handle(button);
                return true;
            }

            // Y is the focused row's own extra action. The layout is changed only with its row (Appearance → Settings layout).
            if (button == PadButton.Y && ExtraLabel != null)
            {
                RunExtra();
                return true;
            }
            // X is the focused row's own action on X, where it has one (a game preset on or off, a power limit's way).
            if (button == PadButton.X && XLabel != null)
            {
                RunX();
                return true;
            }

            if (button == PadButton.B || (button == PadButton.Left && !_onRail))
            {
                if (_history.Count > 1) ActivePage.Back?.Invoke();
                // A category's page: B and ← go where the layout says (the rail; on the hub, B to the tiles and ← nowhere).
                // B on the rail is left to the panels, which close Settings.
                else if (!MoveCursor(button == PadButton.B ? FocusManager.Back : FocusManager.Left) && _onRail) return false;
                return true;
            }

            if (!_onRail)
            {
                if (button == PadButton.A && CanEditValue)
                {
                    SetValueEditing(true);
                    return true;
                }
                if (button == PadButton.Right) return true;
                return ActivePage.Handle(button);
            }
            if (button is PadButton.A or PadButton.Right)
            {
                // A goes into the category as → does. One whose rows can't be used now (all blocked or facts) keeps the
                // focus on the rail: its page doesn't take the cursor (SettingsLayout.Focus).
                MoveCursor(FocusManager.Right);
                return true;
            }
            return _rail.Handle(button);
        }

        /// <summary>The region the cursor is on: the hub's tiles, the rail or the page.</summary>
        private string CursorRegion => _hubShown ? SettingsLayout.HubId : _onRail ? SettingsLayout.RailId : SettingsLayout.PageId;

        /// <summary>
        /// Moves the cursor to where the layout's named <paramref name="move"/> goes from the region it is on: onto the
        /// rail, into the page, or back to the hub's tiles. False when the move names nowhere that can take it now.
        /// </summary>
        private bool MoveCursor(string move)
        {
            switch (SettingsLayout.Move(_focus, CursorRegion, move))
            {
                case SettingsLayout.RailId: SetRailFocus(true); return true;
                case SettingsLayout.PageId: SetRailFocus(false); return true;
                case SettingsLayout.HubId: ShowHub(true); return true;
                default: return false;
            }
        }

        /// <summary>The hub's tiles: D-pad moves, A opens, B closes Settings (not handled here).</summary>
        private bool HandleHub(SettingsHub tiles, PadButton button)
        {
            switch (button)
            {
                case PadButton.A:
                    OpenTile(tiles.Index);
                    return true;
                case PadButton.Y:
                case PadButton.LB:
                case PadButton.RB:
                    return true;
                case PadButton.B:
                    return false;
                default:
                    return tiles.Handle(button);
            }
        }

        /// <summary>The hub: open a tile's page.</summary>
        private void OpenTile(int index)
        {
            if (_detached || _tiles == null || index < 0 || index >= _categories.Length) return;
            if (_history[0] != _categories[index]) SelectCategory(index);
            ShowHub(false);
            UiSound.Play(ElementSoundKind.Show);
        }

        /// <summary>The hub: show the tiles (focus on the open category's tile, summaries re-read) or the open category's page.</summary>
        private void ShowHub(bool show, bool sound = true)
        {
            if (_tiles == null) return;
            if (show)
            {
                SetValueEditing(false);
                // Sub-pages are dropped on the way back (B only gets here from the first level, a rebuild may come from deeper).
                if (_history.Count > 1)
                {
                    foreach (var closed in _history.Skip(1)) { HidePage(closed); closed.Panel.Hide(); }
                    _history.RemoveRange(1, _history.Count - 1);
                    DisplayPage(_history[0]);
                }
                _tiles.Focus(CurrentIndex, sound: false);
                RefreshSummary();
                RefreshDevice();
                if (sound && !_hubShown) UiSound.Play(ElementSoundKind.Hide);
            }
            _hubShown = show;
            _tiles.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            // Hidden tiles keep nothing moving (a focused name that scrolls).
            _tiles.Shown = show;
            _body.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            _topHead.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            _pageHead.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (!show)
            {
                SetRailFocus(false);
                UpdatePreview();
            }
            UpdateHead();
            UpdateHints();
        }

        public void Push(PadPanel panel, string name, string? detail = null, bool wide = false) =>
            Push(new Page(name, panel, detail, wide));

        private void Push(Page page)
        {
            RememberPage();
            page.Panel.List.ShowFocusedDetail = true;
            page.Panel.Embed();
            ShowPage(page);
            UiSound.Play(ElementSoundKind.Show);
        }

        public void Back()
        {
            if (_history.Count <= 1) return;
            var closed = _history[^1];
            HidePage(closed);
            _history.RemoveAt(_history.Count - 1);
            closed.Panel.Hide();
            DisplayPage(_history[^1]);
            UiSound.Play(ElementSoundKind.Hide);
        }

        public void Refresh()
        {
            ActivePage.List.RefreshValues();
            RefreshSummary();
        }

        /// <summary>
        /// Build every category again from the builder given at construction (rows that appear or vanish with the device
        /// profile or power control, categories that become empty or not). The current category and every category's
        /// focused row stay (matched by id and label), and so do any pages open on top of it; if the category is gone, the
        /// nearest one shows (the hub goes back to its tiles).
        /// </summary>
        internal void Rebuild()
        {
            if (_detached) return;
            var categories = _build().Where(category => category.HasContent).ToArray();
            if (categories.Length == 0) return;
            Adopt(categories);
            SetValueEditing(false);
            var old = _history[0];
            int oldFocus = old.Panel.List.Index;
            var rows = new Dictionary<string, string>();
            foreach (var page in _categories)
                if (page.Id != null && page.Panel.List.Current is { } row) rows[page.Id] = row.Label;
            bool showing = _history.Count == 1;
            if (showing) RememberPage();

            var (index, kept) = _model.Rebuilt(Ids(categories));
            _categories = categories.Select((category, i) =>
            {
                if (i != index || !kept) return NewPage(category, rows);
                // The open category keeps its row by label, else (its label changed) by position, and its scroll.
                return NewPage(category, rows, oldFocus) with { ScrollOffset = old.ScrollOffset };
            }).ToArray();

            if (!kept)
            {
                // The open pages belonged to a category that no longer exists.
                foreach (var page in _history.Skip(1)) { HidePage(page); page.Panel.Hide(); }
                _history.Clear();
                _history.Add(_categories[index]);
                showing = true;
            }
            else _history[0] = _categories[index];

            _rebuilding = true;
            if (_tiles != null) SetTiles(index);
            else
            {
                _railFit = RailFit(_rail.ActualHeight, categories.Length);
                ApplyRailFit(RailRows(categories), index);
            }
            _rebuilding = false;
            if (showing) DisplayPage(_history[^1]);
            else UpdatePreview();
            // On the hub: back to the tiles when the open page's category is gone; the tiles show the new set either way.
            if (_tiles != null && (_hubShown || !kept)) ShowHub(true, sound: false);
            else UpdateHead();
        }

        /// <summary>The model moved the selection: the hub opens that category, the rail moves onto it (which selects it).</summary>
        private void MoveTo(int index)
        {
            if (_tiles != null) SelectCategory(index);
            else _rail.Select(index);
        }

        private void SelectCategory(int index)
        {
            if (_rebuilding || index < 0 || index >= _categories.Length || _history[0] == _categories[index]) return;
            _model.Show(index);
            SetValueEditing(false);
            RememberPage();
            foreach (var page in _history.Skip(1)) page.Panel.Hide();
            _history.Clear();
            ShowPage(_categories[index]);
        }

        /// <summary>
        /// A picker's options as a page of their own: the current one ticked and focused, the preview following the focus
        /// (nothing is applied while browsing); A or a tap picks, applies and goes back, B or ← goes back unchanged.
        /// </summary>
        private void OpenChoices(PadRow row)
        {
            if (!row.IsPicker) return;
            SetValueEditing(false);
            var options = row.Options!;
            int current = row.SelectedIndex;
            var panel = new PadPanel(PanelSide.Full, "", row.Label, settingsRows: true);
            panel.List.TapInvokes = true;
            panel.List.SetRows(options.Select((label, i) => new PadRow
            {
                Label = label,
                Value = () => i == current ? "✓" : "",
                Preview = row.PreviewOption == null && row.Preview == null ? null
                    : () => row.PreviewOption?.Invoke(i) ?? row.Preview?.Invoke() ?? Text(label, TypeRamp.Subtitle),
                Invoke = () =>
                {
                    Back();
                    if (i != row.SelectedIndex || row.ChooseAgain?.Invoke(i) == true) row.Choose!(i);
                    Refresh();
                },
            }), current);
            panel.Back = Back;
            Push(new Page(row.Label, panel, row.PreviewDetail ?? row.Detail, false, row));
        }

        private void RunExtra()
        {
            if (ExtraRow is not { ExtraAction: { } action } || ExtraLabel == null) return;
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            UiSound.Play(ElementSoundKind.Invoke);
            action();
            ActivePage.List.RefreshValues(); // redraws the preview and the hints
        }

        private void RunX()
        {
            if (XRow is not { XAction: { } action } || XLabel == null) return;
            if (ThemePreview.Holds(PreviewGate.SaveSetting)) return;
            UiSound.Play(ElementSoundKind.Invoke);
            action();
            ActivePage.List.RefreshValues(); // redraws the preview and the hints
        }

        private void RememberPage()
        {
            var page = _history[^1];
            page.ScrollOffset = page.Panel.List.ScrollOffset;
            HidePage(page);
        }

        private void HidePage(Page page)
        {
            HidePageEvents(page);
            page.Panel.Visibility = Visibility.Collapsed;
            _pages.Children.Remove(page.Panel);
        }

        private void ShowPage(Page page)
        {
            _history.Add(page);
            DisplayPage(page);
        }

        private void DisplayPage(Page page)
        {
            page.Panel.Visibility = Visibility.Visible;
            if (!_pages.Children.Contains(page.Panel)) _pages.Children.Add(page.Panel);
            // Subscribed once: a page displayed again (hub rebuild) must not get its handlers twice.
            HidePageEvents(page);
            page.Panel.List.Updated += UpdatePreview;
            page.Panel.List.RowTapped += FocusMenu;
            page.Panel.List.ChoicesRequested += OpenChoices;
            page.Panel.FocusRequested += FocusMenu;
            UpdateHead();
            _previewColumn.Width = page.Wide ? new GridLength(0) : new GridLength(0.9, GridUnitType.Star);
            _previewPane.Visibility = page.Wide ? Visibility.Collapsed : Visibility.Visible;
            SetRailFocus(_onRail);
            page.Panel.List.RefreshValues();
            page.Panel.List.RestoreScroll(page.ScrollOffset);
            if (page.Id != null) NotifyOpened(page.Id);
        }

        /// <summary>Tell a category its page is showing (<see cref="Category.Opened"/>).</summary>
        private void NotifyOpened(string id)
        {
            try { Array.Find(_lastBuilt, category => category.Id == id)?.Opened?.Invoke(); }
            catch (Exception ex) { DebugLogger.Log($"[Settings] {id} opened: {ex.Message}"); }
        }

        private void HidePageEvents(Page page)
        {
            page.Panel.List.Updated -= UpdatePreview;
            page.Panel.List.RowTapped -= FocusMenu;
            page.Panel.List.ChoicesRequested -= OpenChoices;
            page.Panel.FocusRequested -= FocusMenu;
        }

        private void FocusMenu()
        {
            SetValueEditing(false);
            SetRailFocus(false);
        }

        private void SetValueEditing(bool editing)
        {
            if (_editingValue == editing) return;
            _editingValue = editing;
            ActivePage.List.SetValueEditing(editing);
            ActivePage.List.SetHighlight(true);
            UpdateHints();
        }

        private void SetRailFocus(bool value)
        {
            _onRail = value && _tiles == null;
            _rail.SetHighlight(_onRail, rail: true);
            ActivePage.List.SetHighlight(!_onRail);
            ActivePage.FocusChanged?.Invoke(!_onRail);
            UpdateHints();
        }

        /// <summary>What A does on the focused row, for the hints.</summary>
        private string ActionHint()
        {
            var row = ActivePage.List.Current;
            if (row == null || _history[^1].Choices != null) return L10n.Get("Select");
            if (row.Invoke == null && row.IsSwitch) return L10n.Get(row.IsOn!() ? "TurnOff" : "TurnOn");
            if (row.Invoke == null && row.IsPicker) return L10n.Get(row.Options!.Count == 2 && !row.ChoiceList ? "Change" : "Choose");
            return CanEditValue ? L10n.Get("EditValue") : L10n.Get("Select");
        }

        private void UpdateHints()
        {
            if (_detached) return;
            UpdateTouchActions();
            if (_tiles != null && _hubShown)
            {
                _host.SetHints(("↑↓←→", L10n.Get("Move")), ("A", L10n.Get("Select")), ("B", L10n.Get("CloseSettings")));
            }
            else if (_editingValue) _host.SetHints(("←→", L10n.Get("ChangeValue")), ("A / B", L10n.Get("Done")));
            else if (!_onRail && ActivePage.SettingsHints is { } hints) _host.SetHints(hints);
            else if (_onRail)
            {
                _host.SetHints(("↑↓", L10n.Get("Move")), ("LB / RB", L10n.Get("SwitchCategory")), ("A", L10n.Get("OpenCategory")), ("B", L10n.Get("CloseSettings")));
            }
            else if (ActivePage.List.Visibility == Visibility.Collapsed)
                _host.SetHints(("LB / RB", L10n.Get("SwitchCategory")), ("B", L10n.Get("Back")));
            else
            {
                var list = new List<(string, string)> { ("LB / RB", L10n.Get("SwitchCategory")), ("A", ActionHint()) };
                if (XLabel is { } x) list.Add(("X", x));
                if (ExtraLabel is { } extra) list.Add(("Y", extra));
                if (_history.Count > 1) list.Add(("← / B", L10n.Get("Back")));
                else if (_tiles != null) list.Add(("B", L10n.Get("AllSettings")));
                else list.Add(("← / B", L10n.Get("BackToCategories")));
                _host.SetHints(list.ToArray());
            }
        }

        private void UpdatePreview()
        {
            UpdateHints();
            // A change on this category's pages can change its summary.
            RefreshSummary(Array.IndexOf(_categories, _history[0]));
            var page = _history[^1];
            if (page.Wide) return;
            var row = page.Panel.List.Current;
            _preview.Children.Clear();
            _preview.Children.Add(Text(page.Name, TypeRamp.Body, dim: true));
            if (row != null) _preview.Children.Add(Text(row.Label, TypeRamp.Title));

            var detail = row?.PreviewDetail ?? row?.Detail ?? page.Detail;
            if (!string.IsNullOrWhiteSpace(detail)) _preview.Children.Add(Text(detail, TypeRamp.Subtitle, dim: true));
            if (row?.Note?.Invoke() is { } note) _preview.Children.Add(Text(note, TypeRamp.Body, dim: true));

            if (row?.Preview != null) _preview.Children.Add(row.Preview());
            else if (page.Panel.Preview != null) _preview.Children.Add(page.Panel.Preview());
            else if (page.Choices == null && row?.Value?.Invoke() is { Length: > 0 } value) _preview.Children.Add(Text(value, TypeRamp.Subtitle));
        }

        /// <summary>
        /// The X and Y touch buttons under the preview, with the hints: they follow the focus leaving or reaching the rail
        /// too (a tap on a row from the rail rebuilt the preview while the rail still had the focus, so they stayed hidden).
        /// </summary>
        private void UpdateTouchActions()
        {
            string? extraLabel = ExtraLabel;
            _extraLabel.Text = extraLabel ?? "";
            _extraButton.Visibility = extraLabel == null ? Visibility.Collapsed : Visibility.Visible;
            string? xLabel = XLabel;
            _xLabel.Text = xLabel ?? "";
            _xButton.Visibility = xLabel == null ? Visibility.Collapsed : Visibility.Visible;
        }

        // ── Head ────────────────────────────────────────────────────────

        /// <summary>"Settings" on the left; on the right, on the hub, the device.</summary>
        private Border BuildTopHead()
        {
            _topHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _topHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _topHead.Children.Add(new TextBlock
            {
                Text = L10n.Get("Settings"), FontSize = TypeRamp.TitleLarge, FontWeight = TypeRamp.Bold,
                Margin = new Thickness(16, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            });

            var deviceChip = new Border
            {
                CornerRadius = Shape.CornerXXL,
                Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Subtle)),
                Padding = new Thickness(12, 6, 16, 6),
                VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed,
                Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { _deviceGlyph, _deviceName, _deviceProfile } },
            };
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center, Children = { deviceChip } };
            SetColumn(chips, 1);
            _topHead.Children.Add(chips);
            return deviceChip;
        }

        /// <summary>The hub's page head: a Back chip, "Settings" over the category glyph and breadcrumb, the LB / RB switcher.</summary>
        private void BuildPageHead()
        {
            _pageHead.Visibility = Visibility.Collapsed;
            _pageHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            _pageHead.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _pageHead.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var back = Chip(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8,
                Children =
                {
                    new FontIcon { Glyph = "", FontSize = TypeRamp.Label, VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = L10n.Get("Back"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.SemiBold, VerticalAlignment = VerticalAlignment.Center },
                    PadPanel.Glyph("B"),
                },
            });
            back.Padding = new Thickness(14, 6, 8, 6);
            back.Tapped += (_, e) =>
            {
                e.Handled = true;
                Handle(PadButton.B);
            };
            _pageHead.Children.Add(back);

            var title = new StackPanel { Spacing = 0, VerticalAlignment = VerticalAlignment.Center };
            title.Children.Add(new TextBlock { Text = L10n.Get("Settings"), FontSize = TypeRamp.BodySmall, Opacity = 0.65 });
            title.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, Children = { _headGlyph, _headCrumb } });
            SetColumn(title, 1);
            _pageHead.Children.Add(title);

            var previous = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Background = new SolidColorBrush(Colors.Transparent),
                Children = { PadPanel.Glyph("LB"), new TextBlock { Text = "‹", FontSize = TypeRamp.Body, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center }, _prevName },
            };
            previous.Tapped += (_, e) =>
            {
                e.Handled = true;
                Handle(PadButton.LB);
            };
            var next = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 8, Background = new SolidColorBrush(Colors.Transparent),
                Children = { _nextName, new TextBlock { Text = "›", FontSize = TypeRamp.Body, Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center }, PadPanel.Glyph("RB") },
            };
            next.Tapped += (_, e) =>
            {
                e.Handled = true;
                Handle(PadButton.RB);
            };
            var switcher = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
                Children = { previous, Dot(), _position, Dot(), next },
            };
            SetColumn(switcher, 2);
            _pageHead.Children.Add(switcher);
        }

        private static TextBlock Dot() => new() { Text = "·", FontSize = TypeRamp.Body, Opacity = 0.5, VerticalAlignment = VerticalAlignment.Center };

        /// <summary>The breadcrumb (rail: above the rows; hub: in the page head, with the category's glyph and its neighbours).</summary>
        private void UpdateHead()
        {
            _breadcrumb.Text = string.Join("  ›  ", _history.Select(p => p.Name));
            if (_tiles == null || _categories.Length == 0) return;
            int index = CurrentIndex;
            _headGlyph.Glyph = index < _lastBuilt.Length ? _lastBuilt[index].Glyph : "";
            _headCrumb.Inlines.Clear();
            for (int i = 0; i < _history.Count; i++)
            {
                if (i > 0) _headCrumb.Inlines.Add(new Run { Text = "  ›  ", Foreground = Dim });
                var run = new Run { Text = _history[i].Name };
                if (i < _history.Count - 1) run.Foreground = Dim;
                _headCrumb.Inlines.Add(run);
            }
            int count = _categories.Length;
            _prevName.Text = _categories[(index - 1 + count) % count].Name;
            _nextName.Text = _categories[(index + 1) % count].Name;
            _position.Text = L10n.Format("CategoryNOfM", index + 1, count);
        }

        private static Border Chip(UIElement content) => new()
        {
            CornerRadius = Shape.CornerXXL,
            BorderThickness = new Thickness(1),
            BorderBrush = new SolidColorBrush(Palette.LightAt(Theming.Opacity.FocusDim)),
            Background = new SolidColorBrush(Palette.LightAt(Theming.Opacity.Subtle)),
            Padding = new Thickness(8, 5, 14, 5),
            VerticalAlignment = VerticalAlignment.Center,
            Child = content,
        };

        private static TextBlock Text(string text, double size, bool dim = false, bool dark = false) => new()
        {
            Text = text,
            FontSize = size,
            FontWeight = dim ? TypeRamp.Regular : TypeRamp.SemiBold,
            Opacity = dim ? 0.75 : 1,
            Foreground = new SolidColorBrush(dark ? Palette.Black : Palette.Text),
            TextWrapping = TextWrapping.Wrap,
        };
    }
}
