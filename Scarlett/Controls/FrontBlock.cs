using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using FontWeight = Windows.UI.Text.FontWeight;
using TextDecorations = Windows.UI.Text.TextDecorations;

namespace Scarlett.Controls
{
    internal sealed record FrontChip(string Label, string Price, string? Regular = null, bool Lowest = false, bool Included = false);

    internal sealed record FrontCard(StoreItem Item, string? Label = null, string? Detail = null, string? Regular = null,
        string? Accent = null, DateOnly? Date = null, bool Dot = false, IReadOnlyList<FrontChip>? Chips = null);

    internal sealed record FrontPanel(string Title, StoreItem ViewAll, IReadOnlyList<FrontCard> Rows);

    internal sealed record FrontModel(FrontCard? Feature, FrontCard? TopSpot = null, FrontCard? BottomSpot = null,
        FrontPanel? Middle = null, FrontPanel? Right = null);

    internal sealed class FrontBlock(string? artworkPrefix = null) : Grid
    {
        private static SolidColorBrush White => Palette.SharedPaint(Palette.Text);
        private static readonly SolidColorBrush Transparent = new(Colors.Transparent);
        private static SolidColorBrush Muted => Palette.SharedPaint(Palette.TextSecondary);
        private static SolidColorBrush RingBrush => Palette.FocusRingBrush;
        private static SolidColorBrush Accent => Palette.AccentBrush;
        private static SolidColorBrush Ink => Palette.SharedPaint(Palette.Background);
        private static SolidColorBrush Light => Palette.SharedPaint(Palette.ButtonPrimary);
        private static SolidColorBrush LabelBrush => Palette.SharedPaint(Palette.TextStrong);
        private static SolidColorBrush PanelFill => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Subtle));
        private static SolidColorBrush DateFill => Palette.SharedPaint(Palette.LightAt(Theming.Opacity.Hairline));
        private static SolidColorBrush Placeholder => Palette.SharedPaint(Palette.ArtPlaceholder);
        private static SolidColorBrush ChipFill => Palette.SharedPaint(Palette.ShadeAt(Theming.Opacity.Scrim));

        private sealed class Target(Border ring, FrontCard card, Action<FrontCard> bind, bool viewAll = false, CardArtwork? artwork = null,
            CardGlow? glow = null)
        {
            internal Border Ring { get; } = ring;
            internal bool ViewAll { get; } = viewAll;
            internal CardArtwork? Artwork { get; } = artwork;
            internal CardGlow? Glow { get; } = glow;
            internal FrontCard Card { get; private set; } = card;

            internal void Update(FrontCard next)
            {
                if (Card.Date == null && next.Date != null) Artwork?.Hide();
                // A card bound once already and showing the same words is left alone: the Store fills the block in again
                // on every visit and every price batch, and Game Pass when what's installed changes, and each bind reads
                // and writes a dozen elements' text and visibility. The card itself is still the new one (its item is
                // what A opens).
                bool same = _bound && SameWords(Card, next);
                Card = next;
                if (same) return;
                bind(next);
                _bound = true;
            }

            private bool _bound;

            /// <summary>Whether two cards show the same: everything a bind reads from them.</summary>
            internal static bool SameWords(FrontCard a, FrontCard b) =>
                a.Item.Title == b.Item.Title && a.Label == b.Label && a.Detail == b.Detail && a.Regular == b.Regular
                && a.Accent == b.Accent && a.Date == b.Date && a.Dot == b.Dot
                && (a.Chips ?? Array.Empty<FrontChip>()).SequenceEqual(b.Chips ?? Array.Empty<FrontChip>());
        }

        private sealed record Column(FrontColumnKind Kind, IReadOnlyList<FrontCard> Cards, string? Title = null);

        private sealed record ChipView(Border Box, TextBlock Label, TextBlock Price, TextBlock Regular)
        {
            internal void Update(FrontChip? chip)
            {
                Show(Box, chip != null);
                if (chip == null) return;
                Box.Background = chip.Lowest ? Light : ChipFill;
                Label.Text = chip.Label;
                Price.Text = chip.Price;
                Label.Foreground = chip.Lowest ? Ink : White;
                Price.Foreground = chip.Included ? Accent : Label.Foreground;
                UpdateText(Regular, chip.Regular);
            }
        }

        private readonly List<List<Target>> _targets = new();
        private readonly List<TextBlock?> _titles = new();
        private (FrontColumnKind Kind, int Count)[] _layout = Array.Empty<(FrontColumnKind, int)>();
        private FrontPosition _position;
        private Target? _ringed, _artTarget;
        private string? _artPath;
        private bool _visibleRing, _active;

        internal bool HasTargets => _targets.Count > 0;
        private Target Selected => _targets[_position.Column][_position.Index];
        internal StoreItem? Current => HasTargets && !Selected.ViewAll ? Selected.Card.Item : null;
        /// <summary>Art file of the selected card; null on "View all", a date row, or while the lookup runs.</summary>
        internal string? CurrentArtPath => HasTargets && !Selected.ViewAll && Selected.Card.Date == null ? Selected.Artwork?.Path : null;
        internal event Action<StoreItem>? Activated;
        internal event Action? SelectedWithPointer;
        /// <summary>The selection moved, or the selected card's art just resolved.</summary>
        internal event Action? CurrentArtChanged;

        internal void Update(FrontModel model)
        {
            var columns = new List<Column>();
            if (model.Feature is FrontCard feature) columns.Add(new(FrontColumnKind.Feature, new[] { feature }));
            var spots = new[] { model.TopSpot, model.BottomSpot }.OfType<FrontCard>().ToArray();
            if (spots.Length > 0) columns.Add(new(FrontColumnKind.Spots, spots));
            AddPanel(model.Middle);
            AddPanel(model.Right);

            void AddPanel(FrontPanel? panel)
            {
                if (panel is { Rows.Count: > 0 })
                    columns.Add(new(FrontColumnKind.Panel, panel.Rows.Prepend(new FrontCard(panel.ViewAll)).ToArray(), panel.Title));
            }

            // Enrichment and download events only touch the text and chips on cards already in these slots.
            if (columns.Count != _targets.Count || columns.Where((c, i) =>
                    c.Kind != _layout[i].Kind || !c.Cards.Select(card => card.Item.Id)
                        .SequenceEqual(_targets[i].Select(target => target.Card.Item.Id))).Any())
                Build(columns);

            for (int c = 0; c < columns.Count; c++)
            {
                if (_titles[c] is TextBlock title) title.Text = columns[c].Title ?? "";
                for (int i = 0; i < columns[c].Cards.Count; i++)
                    _targets[c][i].Update(columns[c].Cards[i]);
            }
            if (_active) SetActive(true);
            NotifyArt();
        }

        private void Build(List<Column> columns)
        {
            var selectedId = HasTargets ? Selected.Card.Item.Id : null;
            HideArtwork();
            Children.Clear();
            ColumnDefinitions.Clear();
            _targets.Clear();
            _titles.Clear();
            _ringed = null;
            _position = default;
            var glows = new List<FrameworkElement>();
            _layout = columns.Select(c => (c.Kind, c.Cards.Count)).ToArray();
            Height = FrontNavigation.Height;
            ColumnSpacing = FrontNavigation.Gap;

            foreach (var column in columns)
            {
                int c = _targets.Count;
                ColumnDefinitions.Add(new ColumnDefinition
                {
                    Width = column.Kind == FrontColumnKind.Feature ? new GridLength(1, GridUnitType.Star) : new GridLength(276),
                });
                var targets = new List<Target>();
                TextBlock? title = null;
                FrameworkElement view;
                switch (column.Kind)
                {
                    case FrontColumnKind.Feature:
                        targets.Add(MakePictureCard(column.Cards[0], feature: true));
                        view = targets[0].Ring;
                        // The visible card sits inside the ring's 3 border and 3 padding.
                        glows.Add(PlaceGlow(targets[0].Glow!.Element, c, VerticalAlignment.Stretch, double.NaN));
                        break;
                    case FrontColumnKind.Spots:
                        var spots = new StackPanel { Spacing = FrontNavigation.Gap };
                        foreach (var card in column.Cards)
                        {
                            var target = MakePictureCard(card, feature: false);
                            double height = column.Cards.Count == 1 ? FrontNavigation.Height : FrontNavigation.SpotHeight;
                            target.Ring.Height = height;
                            spots.Children.Add(target.Ring);
                            glows.Add(PlaceGlow(target.Glow!.Element, c, targets.Count == 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom, height - 12));
                            targets.Add(target);
                        }
                        view = spots;
                        break;
                    default:
                        view = MakePanel(column, targets, out title);
                        break;
                }
                SetColumn(view, c);
                Children.Add(view);
                _targets.Add(targets);
                _titles.Add(title);
                for (int i = 0; i < targets.Count; i++)
                {
                    var position = new FrontPosition(c, i);
                    if (targets[i].Card.Item.Id == selectedId) _position = position;
                    targets[i].Ring.Tapped += (_, e) => { e.Handled = true; Tap(position); };
                }
            }
            // Glows go first so every glow sits behind every card; otherwise a neighbour's glow would tint a card's art.
            for (int i = 0; i < glows.Count; i++) Children.Insert(i, glows[i]);
            SetRingVisible(_visibleRing);
        }

        private static FrameworkElement PlaceGlow(FrameworkElement glow, int column, VerticalAlignment alignment, double height)
        {
            glow.Margin = new Thickness(6);
            glow.VerticalAlignment = alignment;
            glow.Height = height;
            SetColumn(glow, column);
            return glow;
        }

        private void Tap(FrontPosition position)
        {
            if (_ringed != null && position == _position) { Activated?.Invoke(Selected.Card.Item); return; }
            _position = position;
            SelectedWithPointer?.Invoke();
            SetRingVisible(_visibleRing);
        }

        /// <summary>The centre of the selected card across <paramref name="relativeTo"/>, for lining the shelves up with it.</summary>
        internal double? SelectedCenterX(UIElement relativeTo) =>
            HasTargets && Span(Selected.Ring, relativeTo) is (double left, double right) ? (left + right) / 2 : null;

        /// <summary>Coming up from the shelves: select the bottom card of the column above <paramref name="x"/>.</summary>
        internal void EnterFromBelow(double x, UIElement relativeTo)
        {
            int column = -1;
            double nearest = double.MaxValue;
            for (int c = 0; c < _targets.Count; c++)
            {
                if (Span(_targets[c][^1].Ring, relativeTo) is not (double left, double right)) continue;
                double distance = x < left ? left - x : x > right ? x - right : 0;
                if (distance >= nearest) continue;
                nearest = distance;
                column = c;
            }
            if (column < 0) return;
            _position = new(column, _targets[column].Count - 1);
            SetRingVisible(_visibleRing);
        }

        private static (double Left, double Right)? Span(FrameworkElement element, UIElement relativeTo)
        {
            if (element.ActualWidth <= 0) return null;
            try
            {
                double left = element.TransformToVisual(relativeTo).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
                return (left, left + element.ActualWidth);
            }
            catch { return null; }
        }

        internal FrontExit Handle(PadButton button)
        {
            if (button == PadButton.A) Activated?.Invoke(Selected.Card.Item);
            FrontDirection? direction = button switch
            {
                PadButton.Left => FrontDirection.Left, PadButton.Right => FrontDirection.Right,
                PadButton.Up => FrontDirection.Up, PadButton.Down => FrontDirection.Down, _ => null,
            };
            if (direction == null) return FrontExit.None;
            var (position, exit) = FrontNavigation.Move(_layout, _position, direction.Value);
            if (position != _position)
            {
                _position = position;
                SetRingVisible(_visibleRing);
                UiSound.Play(ElementSoundKind.Focus);
            }
            return exit;
        }

        internal void SetRingVisible(bool visible)
        {
            _visibleRing = visible;
            NotifyArt();
            var next = visible && HasTargets ? Selected : null;
            if (next == _ringed) return;
            if (_ringed != null)
            {
                _ringed.Ring.BorderBrush = Transparent;
                _ringed.Glow?.SetFocused(false);
            }
            if (next != null)
            {
                next.Ring.BorderBrush = RingBrush;
                next.Glow?.SetFocused(true);
            }
            _ringed = next;
        }

        /// <summary>Raises CurrentArtChanged when the selected card or its art file differs from last time.</summary>
        private void NotifyArt()
        {
            var target = HasTargets ? Selected : null;
            var path = CurrentArtPath;
            if (target == _artTarget && path == _artPath) return;
            _artTarget = target;
            _artPath = path;
            CurrentArtChanged?.Invoke();
        }

        internal void SetActive(bool active, bool keepArtwork = false)
        {
            _active = active;
            if (active)
                foreach (var column in _targets)
                    foreach (var target in column)
                        if (target.Card.Date == null && target.Artwork != null)
                        {
                            target.Artwork.Show();
                            target.Glow?.SetArt(target.Artwork.Path);
                        }
            if (!active && !keepArtwork) HideArtwork();
        }

        private void HideArtwork()
        {
            foreach (var column in _targets)
                foreach (var target in column) target.Artwork?.Hide();
        }

        private Target MakePictureCard(FrontCard card, bool feature)
        {
            var (art, artwork) = MakeArt(card.Item, feature, feature ? 1280 : 552, feature ? "hero" : "wide");
            var glow = new CardGlow();
            Target? self = null;
            artwork.Resolved += () =>
            {
                glow.SetArt(artwork.Path);
                if (self != null && HasTargets && Selected == self) NotifyArt();
            };
            var shade = new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new(0, 1), EndPoint = new(0, 0),
                    GradientStops =
                    {
                        new GradientStop { Color = Palette.Alpha(Palette.Background, feature ? 0xF5 : 0xEB), Offset = 0 },
                        new GradientStop { Color = Colors.Transparent, Offset = 1 },
                    },
                },
            };
            // The feature's label and title stay white on any art, so its scrim reaches higher and stays dark longer.
            if (feature)
                ((LinearGradientBrush)shade.Background).GradientStops.Insert(1, new GradientStop { Color = Palette.Alpha(Palette.Background, 0xB8), Offset = 0.55 });
            var scrim = new Grid();
            scrim.RowDefinitions.Add(new RowDefinition { Height = new GridLength(feature ? 25 : 38, GridUnitType.Star) });
            scrim.RowDefinitions.Add(new RowDefinition { Height = new GridLength(feature ? 75 : 62, GridUnitType.Star) });
            SetRow(shade, 1);
            scrim.Children.Add(shade);

            var label = Text(TypeRamp.Label, TypeRamp.SemiBold, feature ? LabelBrush : Muted);
            var labelLine = new Grid { ColumnSpacing = 6 };
            labelLine.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            labelLine.ColumnDefinitions.Add(new ColumnDefinition());
            var dot = new Ellipse { Width = 7, Height = 7, Fill = Accent, VerticalAlignment = VerticalAlignment.Center };
            labelLine.Children.Add(dot);
            At(labelLine, label, 1);
            var title = Text(feature ? TypeRamp.Display : TypeRamp.TitleSmall, TypeRamp.DisplayWeight);
            if (feature)
            {
                title.LineHeight = 38;
                title.LineStackingStrategy = LineStackingStrategy.BlockLineHeight;
            }

            var detail = Text(TypeRamp.BodySmall, feature ? TypeRamp.Regular : TypeRamp.Bold);
            var regular = Struck(feature ? TypeRamp.Label : TypeRamp.BodySmall, Muted);
            var price = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (!feature)
            {
                price.Children.Add(detail);
                price.Children.Add(regular);
            }
            var chips = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var chipViews = feature ? Enumerable.Range(0, 4).Select(_ => MakeChip()).ToArray() : Array.Empty<ChipView>();
            foreach (var chip in chipViews) chips.Children.Add(chip.Box);

            var body = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Bottom, Spacing = feature ? 8 : 3,
                Margin = feature ? new Thickness(22, 0, 22, 20) : new Thickness(16, 0, 16, 14),
                Children = { labelLine, title },
            };
            body.Children.Add(feature ? detail : price);
            if (feature) body.Children.Add(chips);
            var inner = new Grid { CornerRadius = Theming.Shape.CornerLarge, Background = Placeholder, Children = { art, scrim, body } };
            var border = Ring(inner, Theming.Shape.RingAround(feature ? Theming.Shape.RadiusXL : Theming.Shape.RadiusLarge));
            border.Padding = new Thickness(3);
            return self = new Target(border, card, next =>
            {
                title.Text = next.Item.Title;
                UpdateText(label, next.Label);
                Show(dot, next.Dot);
                labelLine.ColumnSpacing = next.Dot ? 6 : 0;
                Show(labelLine, next.Dot || !string.IsNullOrEmpty(next.Label));
                UpdateText(detail, next.Detail);
                UpdateText(regular, next.Regular);
                Show(price, !string.IsNullOrEmpty(next.Detail));
                Show(chips, next.Chips is { Count: > 0 });
                for (int i = 0; i < chipViews.Length; i++)
                    chipViews[i].Update(next.Chips != null && i < next.Chips.Count ? next.Chips[i] : null);
            }, artwork: artwork, glow: glow);
        }

        private FrameworkElement MakePanel(Column column, List<Target> targets, out TextBlock title)
        {
            title = Text(TypeRamp.Body, TypeRamp.Bold);
            var all = Text(TypeRamp.Label, TypeRamp.Regular, Muted);
            var allRing = Ring(all, Theming.Shape.RadiusMedium);
            allRing.Padding = new Thickness(3, 0, 3, 0);
            targets.Add(new Target(allRing, column.Cards[0], next => all.Text = next.Item.Title, viewAll: true));

            var header = new Grid { Height = FrontNavigation.PanelHeaderHeight, ColumnSpacing = 4, Children = { title } };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            At(header, allRing, 1);
            var content = new StackPanel { Spacing = FrontNavigation.RowGap, Children = { header } };
            foreach (var card in column.Cards.Skip(1))
            {
                var target = MakeRow(card);
                targets.Add(target);
                content.Children.Add(target.Ring);
            }
            return new Border
            {
                Child = content, CornerRadius = Theming.Shape.CornerXL, Background = PanelFill,
                Padding = new Thickness(FrontNavigation.PanelPadding),
            };
        }

        private Target MakeRow(FrontCard card)
        {
            var (art, artwork) = MakeArt(card.Item, false, 176, "wide");
            Target? self = null;
            artwork.Resolved += () => { if (self != null && HasTargets && Selected == self) NotifyArt(); };
            var wide = new Border
            {
                Width = 88, Height = 50, CornerRadius = Theming.Shape.CornerSmall, Background = Placeholder,
                VerticalAlignment = VerticalAlignment.Center, Child = art,
            };
            var month = Text(TypeRamp.Caption, TypeRamp.Bold, Muted);
            var day = Text(TypeRamp.TitleSmall, TypeRamp.DisplayWeight);
            month.TextAlignment = day.TextAlignment = TextAlignment.Center;
            var date = new Border
            {
                Width = 50, Height = 50, CornerRadius = Theming.Shape.CornerMedium, Background = DateFill,
                VerticalAlignment = VerticalAlignment.Center,
                Child = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { month, day } },
            };
            var leading = new Grid { Children = { wide, date } };
            var title = Text(TypeRamp.BodySmall, TypeRamp.SemiBold);
            var detail = Text(TypeRamp.Label, TypeRamp.Regular, Muted);
            var accent = Text(TypeRamp.BodySmall, TypeRamp.Bold, Accent);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, detail } };
            const double gap = 8;
            var row = new Grid { ColumnSpacing = gap, Children = { leading } };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            At(row, text, 1);
            At(row, accent, 2);
            var border = Ring(row, Theming.Shape.RadiusMedium);
            border.Height = FrontNavigation.RowHeight;
            return self = new Target(border, card, next =>
            {
                title.Text = next.Item.Title;
                UpdateText(detail, next.Detail);
                UpdateText(accent, next.Accent);
                Show(wide, next.Date == null);
                Show(date, next.Date != null);
                bool hasAccent = !string.IsNullOrEmpty(next.Accent);
                row.ColumnSpacing = hasAccent ? gap : 0;
                text.Margin = hasAccent ? new Thickness(0) : new Thickness(gap, 0, 0, 0);
                if (next.Date is DateOnly release)
                {
                    var culture = CultureInfo.CurrentUICulture;
                    month.Text = release.ToString("MMM", culture).ToUpper(culture);
                    day.Text = release.Day.ToString(culture);
                }
            }, artwork: artwork);
        }

        private (Image, CardArtwork) MakeArt(StoreItem item, bool hero, int decode, string suffix)
        {
            var image = new Image { Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var url = hero ? item.HeroUrl ?? item.WideUrl ?? item.CoverUrl : item.WideUrl ?? item.HeroUrl ?? item.CoverUrl;
            string key = $"{artworkPrefix ?? $"store_{item.Source}"}_{item.Id}_{suffix}";
            bool fallback = false;
            async System.Threading.Tasks.Task<string?> Lookup()
            {
                if (item.OpensList) return null; // "View all" has no art, and its words aren't a game's name to search for
                var path = await ArtworkService.StoreArtAsync(url, item.Title, hero ? ArtKind.Hero : ArtKind.Landscape, key, fallback);
                // Steam's legacy hero path 404s for newer games and SteamGridDB can come back empty: wide art beats a blank tile.
                if (path == null && hero && item.WideUrl is string wide && wide != url)
                    path = await ArtworkService.GetUrlAsync(wide, key + "_wide");
                return path;
            }
            var artwork = new CardArtwork(Lookup, decode, source => image.Source = source);
            image.ImageFailed += (_, _) =>
            {
                if (fallback || image.Source == null) return;
                fallback = true;
                artwork.Reload();
            };
            return (image, artwork);
        }

        private static ChipView MakeChip()
        {
            var label = Text(TypeRamp.Label, TypeRamp.SemiBold);
            var price = Text(TypeRamp.BodyLarge, TypeRamp.Bold);
            var regular = Struck(TypeRamp.Label, Ink);
            var box = new Border
            {
                CornerRadius = Theming.Shape.CornerMedium, Padding = new Thickness(9, 7, 9, 7), MaxWidth = 140,
                Child = new StackPanel
                {
                    Children = { label, new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Children = { price, regular } } },
                },
            };
            return new(box, label, price, regular);
        }

        private static Border Ring(UIElement child, double radius) => new()
        {
            Child = child, CornerRadius = new CornerRadius(radius), BorderThickness = Theming.Shape.FocusRingThicknessLarge,
            BorderBrush = Transparent, Background = Transparent,
        };

        private static TextBlock Text(double size, FontWeight weight, Brush? foreground = null) => new()
        {
            FontSize = size, FontWeight = weight, Foreground = foreground ?? White, VerticalAlignment = VerticalAlignment.Center,
            MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
        };

        private static TextBlock Struck(double size, Brush foreground)
        {
            var text = Text(size, TypeRamp.Regular, foreground);
            text.TextDecorations = TextDecorations.Strikethrough;
            return text;
        }

        private static void At(Grid grid, FrameworkElement child, int column)
        {
            SetColumn(child, column);
            grid.Children.Add(child);
        }

        private static void UpdateText(TextBlock text, string? value)
        {
            if (text.Text != (value ?? "")) text.Text = value ?? "";
            Show(text, !string.IsNullOrEmpty(value));
        }

        private static void Show(UIElement element, bool visible)
        {
            var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (element.Visibility != visibility) element.Visibility = visibility;
        }
    }
}
