using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Controls;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The card's Achievements tab (Quick access, beside a library game): the game in front's achievements as its launcher
    /// has them, for where no pop-up can show them (in Xbox mode Scarlett isn't in front when one is unlocked). A summary
    /// first, then what is unlocked (newest first) and what is locked, each with its icon where the store gives one and
    /// the store's progress on a locked one that has it. A hidden one that is still locked shows neither its name nor its
    /// picture. Read from PlayStats, which already holds them (Steam's files, Epic's and Xbox's lists), so the tab asks no
    /// store itself; when Epic's or Xbox's list is still on its way the tab says so and fills in when PlayStats reports it.
    /// </summary>
    internal sealed partial class GameMenuSurface
    {
        private const double AchievementIconSize = 44;
        private bool _achievementsWaiting;

        private void BuildQuickAchievementsTab()
        {
            var column = new StackPanel
            {
                Spacing = BoardCardGap, Width = MenuListWidth, HorizontalAlignment = HorizontalAlignment.Left,
                Padding = new Thickness(0, SettingsTopPad, 0, SidebarInset),
            };
            _menuList = column; // follows the sidebar's width (FitMenuList)
            _menuCloseHintLabel = null;
            foreach (var part in QuickAchievementParts(_menuGame)) column.Children.Add(part);
            _menuBody!.Children.Add(new ScrollViewer { Content = column, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden });
        }

        /// <summary>
        /// The same tab in the full menu (Menu no jogo): the page fills the screen, the summary across the top and the
        /// achievements in as many columns as the width allows, bigger icons and text. Cursor moves spatially.
        /// </summary>
        private void BuildFullAchievementsTab()
        {
            double width = Root.ActualWidth;
            int columns = width >= 1700 ? 3 : width >= 1000 ? 2 : 1;
            var page = new StackPanel
            {
                Spacing = 18, HorizontalAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(MenuPad + 16, 12, MenuPad, 24),
            };
            _menuCloseHintLabel = null;
            foreach (var part in QuickAchievementParts(_menuGame, columns, large: true)) page.Children.Add(part);
            _menuBody!.Children.Add(new ScrollViewer
            {
                Content = page, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            });
        }

        private IEnumerable<FrameworkElement> QuickAchievementParts(Game? game, int columns = 1, bool large = false)
        {
            if (game == null) { yield return AchievementNote(L10n.Get("NoAchievementsForThisGame")); yield break; }
            var all = PlayStats.Achievements(game);
            if (all is not { Count: > 0 })
            {
                // Epic's and Xbox's lists come on their own a moment after they are first asked for.
                bool coming = game.Source is GameSource.Epic or GameSource.Xbox && all == null;
                if (coming) WaitForAchievements();
                yield return AchievementNote(L10n.Get(coming ? "AchievementsNotReady" : "NoAchievementsForThisGame"));
                yield break;
            }

            var unlocked = all.Where(a => a.Unlocked).OrderByDescending(a => a.UnlockedAt ?? DateTimeOffset.MinValue).ToList();
            var locked = all.Where(a => !a.Unlocked).ToList();
            yield return AchievementSummary(game, unlocked.Count, all.Count);
            if (unlocked.Count > 0)
            {
                yield return AchievementSection(L10n.Format("Unlocked0", unlocked.Count), unlocked, isUnlocked: true, columns, large);
            }
            if (locked.Count > 0)
                yield return AchievementSection(L10n.Format("Locked0", locked.Count), locked, isUnlocked: false, columns, large);
        }

        /// <summary>A line of muted text for a tab with no list to show.</summary>
        private static FrameworkElement AchievementNote(string text) => new TextBlock
        {
            Text = text, FontSize = TypeRamp.Body, Foreground = Paint(MenuMuted), TextWrapping = TextWrapping.WrapWholeWords,
            Margin = new Thickness(Shape.RadiusSmall, 0, Shape.RadiusSmall, 0),
        };

        /// <summary>The game's name, how many of its achievements are unlocked, and a bar for how far along it is. No cursor.</summary>
        private FrameworkElement AchievementSummary(Game game, int unlocked, int total)
        {
            var bar = new Grid { Height = 6, CornerRadius = Shape.CornerSmall, Background = Paint(Palette.LightAt(Theming.Opacity.Subtle)) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(unlocked, 0), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(total - unlocked, 0), GridUnitType.Star) });
            bar.Children.Add(new Microsoft.UI.Xaml.Controls.Border { CornerRadius = Shape.CornerSmall, Background = Palette.AccentBrush });
            return new Border
            {
                CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusMedium), Background = TileFill,
                Child = new StackPanel
                {
                    Spacing = Shape.RingGap,
                    Children =
                    {
                        new TextBlock { Text = game.Name, FontSize = TypeRamp.BodyLarge, FontWeight = TypeRamp.Bold, TextTrimming = TextTrimming.CharacterEllipsis },
                        new TextBlock { Text = L10n.Format("AchievementsSummary", unlocked, total), FontSize = TypeRamp.Label, Foreground = Paint(MenuMuted) },
                        bar,
                    },
                },
            };
        }

        /// <summary>A heading and a row for each achievement; each row takes the cursor, so the list scrolls with it.</summary>
        private FrameworkElement AchievementSection(string title, List<Achievement> items, bool isUnlocked, int columns = 1, bool large = false)
        {
            var heading = QuickListHeading(title, closeHint: false);
            if (columns <= 1)
            {
                var list = new StackPanel { Spacing = QuickTileGap, Children = { heading } };
                foreach (var a in items)
                {
                    var el = AchievementRow(a, isUnlocked, large, out var rowName);
                    list.Children.Add(el);
                    AddItem(el, _menuItems.Count, 0).Fit(rowName).Idle = Paint(MenuTileEdge);
                }
                return list;
            }
            // Several columns, filled row by row: each takes an equal share of the width.
            var grid = new Grid { ColumnSpacing = QuickTileGap, RowSpacing = QuickTileGap };
            for (int c = 0; c < columns; c++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < items.Count; i++)
            {
                if (i % columns == 0) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var el = AchievementRow(items[i], isUnlocked, large, out var rowName);
                Grid.SetRow(el, i / columns);
                Grid.SetColumn(el, i % columns);
                grid.Children.Add(el);
                AddItem(el, i / columns, i % columns).Fit(rowName).Idle = Paint(MenuTileEdge);
            }
            return new StackPanel { Spacing = QuickTileGap, Children = { heading, grid } };
        }

        /// <summary>An achievement's row: its icon, name, description and date or progress. <paramref name="title"/>: the name,
        /// one line with "…", scrolling on the lit row (for its item's Fit).</summary>
        private static Border AchievementRow(Achievement a, bool isUnlocked, bool large, out FitText title)
        {
            bool secret = !isUnlocked && a.Hidden;
            string name = secret ? L10n.Get("HiddenAchievement") : a.Name;
            string? detail = secret ? L10n.Get("RevealedWhenYouUnlockIt") : a.Description.Length > 0 ? a.Description : null;
            string? url = isUnlocked ? a.IconUrl : secret ? null : a.LockedIconUrl;
            string value = isUnlocked
                ? a.UnlockedAt is DateTimeOffset at ? at.LocalDateTime.ToString("d MMM yyyy", CultureInfo.CurrentCulture) : ""
                : a.ShowsProgress && !secret ? AchievementProgressText(a) : "";

            double iconSize = large ? AchievementIconSize * 1.4 : AchievementIconSize;
            var icon = new Grid { Width = iconSize, Height = iconSize, VerticalAlignment = VerticalAlignment.Center };
            icon.Children.Add(new FontIcon { Glyph = isUnlocked ? "" : "", FontSize = TypeRamp.Title, Foreground = Paint(MenuMuted) });
            if (url != null && Uri.TryCreate(url, UriKind.Absolute, out var picture))
                icon.Children.Add(new Border
                {
                    CornerRadius = Shape.CornerMedium,
                    Child = new Image { Source = new BitmapImage(picture) { DecodePixelWidth = (int)(iconSize * 2) }, Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill },
                });

            var words = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            title = new FitText
            {
                Overflow = TextOverflow.Scroll,
                Block = { Text = name, FontSize = large ? TypeRamp.BodyLarge : TypeRamp.Body, FontWeight = TypeRamp.Bold },
            };
            words.Children.Add(title);
            if (detail != null)
                words.Children.Add(new TextBlock
                {
                    Text = detail, FontSize = large ? TypeRamp.Body : TypeRamp.Label, Foreground = Paint(MenuMuted), TextWrapping = TextWrapping.WrapWholeWords, MaxLines = 3,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            if (value.Length > 0)
                words.Children.Add(new TextBlock { Text = value, FontSize = large ? TypeRamp.Body : TypeRamp.Label, Foreground = isUnlocked ? Palette.AccentBrush : Paint(MenuMuted) });

            var g = new Grid { ColumnSpacing = QuickTileGap, Opacity = isUnlocked ? 1 : 0.8 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(icon);
            Grid.SetColumn(words, 1);
            g.Children.Add(words);
            return new Border { CornerRadius = Shape.CornerXL, Padding = new Thickness(Shape.RadiusMedium), Background = TileFill, Child = g };
        }

        /// <summary>"12 / 50", with whole numbers as whole numbers.</summary>
        private static string AchievementProgressText(Achievement a)
        {
            static string Number(double d) => d.ToString(Math.Abs(d - Math.Round(d)) < 0.005 ? "N0" : "N1", CultureInfo.CurrentCulture);
            return L10n.Format("AchievementProgress", Number(a.Current ?? 0), Number(a.Target ?? 0));
        }

        /// <summary>Draws the tab again when PlayStats reports a list that was still loading, if the tab is still the one showing.</summary>
        private void WaitForAchievements()
        {
            if (_achievementsWaiting) return;
            _achievementsWaiting = true;
            Action? once = null;
            once = () =>
            {
                PlayStats.Changed -= once;
                DispatcherQueue.TryEnqueue(() =>
                {
                    _achievementsWaiting = false;
                    if (_menuOpen && _model.Tab == MenuTab.Achievements) FillMenuBody();
                });
            };
            PlayStats.Changed += once;
        }
    }
}
