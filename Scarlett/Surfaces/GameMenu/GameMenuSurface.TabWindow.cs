using System;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Theming;

namespace Scarlett.Surfaces
{
    internal sealed partial class GameMenuSurface
    {
        /// <summary>
        /// Quick access's tab strip when there are more tabs than <see cref="Shown"/>: the icons (with the dot under them)
        /// move behind a window that shows that many at a time, and follow the current tab as LB and RB move past an edge.
        /// A chevron in the dimmed accent on each side says more tabs are that way; a tap on it moves one tab that way.
        /// Kept as the icon row's Tag, so a card kept for the next opening (HomeCard) brings its window with it.
        /// </summary>
        private sealed class TabWindow
        {
            /// <summary>How many tabs show at once.</summary>
            public const int Shown = 4;

            private const double ChevronSize = 12, ChevronGap = 6;
            private const double ChevronAlpha = 0.75;

            private readonly StackPanel _row;
            private readonly FrameworkElement _content;
            private readonly Canvas _view = new();
            private readonly RectangleGeometry _clip = new();
            private readonly FontIcon _before, _after;
            private int _first = -1;

            private TabWindow(StackPanel row, FrameworkElement content, FontIcon before, FontIcon after)
            {
                _row = row;
                _content = content;
                _before = before;
                _after = after;
                _view.Clip = _clip;
                _view.Children.Add(content);
                // The content is laid out at its full width (a Canvas doesn't squeeze it); the window takes its height.
                content.SizeChanged += (_, e) =>
                {
                    _view.Height = e.NewSize.Height;
                    _clip.Rect = new Windows.Foundation.Rect(0, 0, _view.Width is double w && !double.IsNaN(w) ? w : 0, e.NewSize.Height);
                };
            }

            /// <summary>The window, with its chevrons either side, around <paramref name="content"/> (the icons and the dot).</summary>
            public static FrameworkElement Build(StackPanel row, FrameworkElement content, Action previous, Action next)
            {
                content.HorizontalAlignment = HorizontalAlignment.Left;
                content.VerticalAlignment = VerticalAlignment.Top;
                var window = new TabWindow(row, content, Chevron("\uE76B", previous), Chevron("\uE76C", next));
                row.Tag = window;
                var host = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                host.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                host.Children.Add(window._before);
                Grid.SetColumn(window._view, 1);
                host.Children.Add(window._view);
                Grid.SetColumn(window._after, 2);
                host.Children.Add(window._after);
                return host;
            }

            /// <summary>A chevron: level with the icons (the dot's row under them is left out), hidden until there are tabs that way.</summary>
            private static FontIcon Chevron(string glyph, Action move)
            {
                var chevron = new FontIcon
                {
                    Glyph = glyph, FontSize = ChevronSize, Foreground = Palette.AccentBrush, Opacity = 0,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(ChevronGap, 0, ChevronGap, TabDotSize + 4),
                    OpacityTransition = new ScalarTransition { Duration = TabFade },
                };
                chevron.Tapped += (_, e) => { e.Handled = true; move(); };
                return chevron;
            }

            /// <summary>
            /// Moves the window, if it must, so the tab at <paramref name="index"/> shows: by the least that does it, slid
            /// with the dot (<paramref name="animate"/>) or straight there.
            /// </summary>
            public void Show(int index, bool animate)
            {
                int count = _row.Children.Count;
                if (count <= Shown || index < 0 || index >= count) return;
                int first = ScarlettMenu.WindowStart(_first, index, count, Shown);
                if (_row.Children[first] is not FrameworkElement start || _row.Children[first + Shown - 1] is not FrameworkElement end || end.ActualWidth <= 0) return;
                double left, right;
                try
                {
                    left = start.TransformToVisual(_row).TransformPoint(default).X;
                    right = end.TransformToVisual(_row).TransformPoint(default).X + end.ActualWidth;
                }
                catch (ArgumentException) { return; } // not in the tree yet
                bool moved = first != _first;
                _first = first;
                double width = right - left;
                if (_view.Width != width)
                {
                    _view.Width = width;
                    _clip.Rect = new Windows.Foundation.Rect(0, 0, width, _content.ActualHeight);
                }
                if (moved || _content.Translation.X != -(float)left)
                {
                    _content.TranslationTransition = animate && moved ? new Vector3Transition { Duration = TabDotLead } : null;
                    _content.Translation = new System.Numerics.Vector3(-(float)left, 0, 0);
                }
                _before.Opacity = first > 0 ? ChevronAlpha : 0;
                _after.Opacity = first + Shown < count ? ChevronAlpha : 0;
                _before.IsHitTestVisible = first > 0;
                _after.IsHitTestVisible = first + Shown < count;
            }
        }
    }
}
