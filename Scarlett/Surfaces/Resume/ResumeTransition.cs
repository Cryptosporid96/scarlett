using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Surfaces.Themes;
using Scarlett.Theming;
using System;
using System.Threading.Tasks;

namespace Scarlett.Surfaces
{
    /// <summary>
    /// The Quick Resume screen: full screen while a suspended game wakes up behind it, from Home, the game page or the game
    /// menu. It's a picture over everything, with no input of its own: it isn't on the surface stack, so presses go where
    /// they went before it came up (the stack and the shell), while its background takes the taps on what it covers.
    /// It shows one game and nothing to pick, so it has no model.
    /// </summary>
    internal sealed class ResumeTransition
    {
        /// <summary>How long the Quick Resume screen shows before the game comes to the front.</summary>
        public static readonly TimeSpan Time = Motion.Scaled(1100);

        private readonly IShellHost _host;
        private readonly GamePageSurface _gamePage;
        private readonly HomeFeed _homeFeed;
        private readonly Grid _root;
        private Grid? _resumeTransition;

        /// <param name="homeFeed">Suspends the game running behind Scarlett before another wakes (Suspend when switching games).</param>
        /// <param name="root">ShellPage's root: the screen goes on top of everything in it.</param>
        public ResumeTransition(IShellHost host, GamePageSurface gamePage, HomeFeed homeFeed, Grid root)
        {
            _host = host;
            _gamePage = gamePage;
            _homeFeed = homeFeed;
            _root = root;
        }

        private Grid Root => _root;

        /// <summary>
        /// Full-screen Quick Resume screen while a suspended game wakes up: the game's art, its logo where Home
        /// shows it, and "Quick Resume" in the corner. Removed once the game is in front.
        /// </summary>
        public void Show(Game g)
        {
            Hide();
            var grid = new Grid { Background = new SolidColorBrush(Palette.Background), Opacity = 0,
                OpacityTransition = new ScalarTransition { Duration = Motion.Normal } };

            // The art: the frame the game was left at if we have it, else its hero art.
            var entry = Services.QuickResume.Games is { } list ? System.Linq.Enumerable.FirstOrDefault(list, x => x.Key == g.Key) : null;
            string? art = g.LocalHero ?? entry?.Thumb;
            if (art != null)
            {
                try
                {
                    var image = new Image { Source = new BitmapImage(new Uri(art)), Stretch = Stretch.UniformToFill };
                    if (art == g.LocalHero) grid.Children.Add(Banner(image, grid));
                    else grid.Children.Add(image); // a frame of the game has the screen's own shape: it fills it
                }
                catch { }
            }
            grid.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, 0),
                    GradientStops = { new GradientStop { Color = Palette.Alpha(Palette.Background, 0xD0), Offset = 0 }, new GradientStop { Color = Palette.Alpha(Palette.Background, 0x40), Offset = 0.6 } },
                },
            });
            grid.Children.Add(new Border
            {
                Background = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 1), EndPoint = new Windows.Foundation.Point(0, 0),
                    GradientStops = { new GradientStop { Color = Palette.Alpha(Palette.Background, 0xC0), Offset = 0 }, new GradientStop { Color = Palette.Alpha(Palette.Background, 0), Offset = 0.45 } },
                },
            });

            // Logo where Home's hero puts it (or the name in Home's title style).
            var hero = new StackPanel { Margin = new Thickness(64, 124, 0, 0), Width = 700, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            if (g.LocalLogo != null)
            {
                try { hero.Children.Add(new Image { Source = new BitmapImage(new Uri(g.LocalLogo)), MaxWidth = 420, MaxHeight = 120, Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left }); }
                catch { }
            }
            if (hero.Children.Count == 0)
                hero.Children.Add(new TextBlock { Text = g.Name, FontSize = TypeRamp.Hero, FontWeight = TypeRamp.DisplayWeight, TextWrapping = TextWrapping.WrapWholeWords });
            grid.Children.Add(hero);

            // "Quick Resume" in the corner.
            grid.Children.Add(new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 12, Margin = new Thickness(0, 0, 40, 32),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom,
                Children =
                {
                    new StackPanel
                    {
                        Spacing = 1,
                        Children =
                        {
                            new TextBlock { Text = L10n.Get("QuickResumeHeading"), FontSize = TypeRamp.Body, FontWeight = TypeRamp.Bold, CharacterSpacing = TypeRamp.OverlineSpacing },
                            new TextBlock { Text = L10n.Get("PickingUpWhereYouLeftOff"), FontSize = TypeRamp.Label, Foreground = new SolidColorBrush(Palette.TextSecondary) },
                        },
                    },
                },
            });

            Root.Children.Add(grid);
            _resumeTransition = grid;
            grid.Opacity = 1;
        }

        /// <summary>
        /// The game's banner across the top of the screen as Home shows it, at the same size and with the same fade
        /// below, instead of stretched over the whole screen (which showed only its middle, zoomed in).
        /// </summary>
        private Grid Banner(Image image, Grid screen)
        {
            image.VerticalAlignment = VerticalAlignment.Top;
            var band = new Grid { VerticalAlignment = VerticalAlignment.Top, Children = { image } };
            band.Children.Add(new Border { Background = BannerFit.Fade() });
            void Fit(double width, double height) { if (width > 0 && height > 0) band.Height = BannerFit.Height(width, height); }
            Fit(Root.ActualWidth, Root.ActualHeight); // the screen has no size of its own until it is laid out
            screen.SizeChanged += (_, e) => Fit(e.NewSize.Width, e.NewSize.Height);
            return band;
        }

        /// <summary>The screen fades, after <paramref name="delayMs"/>, and goes.</summary>
        public async void Hide(int delayMs = 0)
        {
            var grid = _resumeTransition;
            if (grid == null) return;
            _resumeTransition = null;
            if (delayMs > 0) await Task.Delay(delayMs);
            grid.Opacity = 0;
            await Task.Delay(250);
            Root.Children.Remove(grid);
        }

        /// <summary>
        /// A game in Quick Resume, woken behind the resume screen (from Home, its page or Library). A game running behind
        /// Scarlett is suspended first when Settings say so (Suspend when switching games): every caller gets that here,
        /// so none can wake a second game beside a running one.
        /// </summary>
        public async Task ResumeSuspendedAsync(Game g)
        {
            // A theme preview wakes nothing: the frozen game stays exactly as it is (docs/theme-packages.md, section 4).
            if (ThemePreview.Holds(PreviewGate.Resume)) return;
            // Ended while suspended (not by Scarlett), and not dropped yet: it starts as usual instead of waking nothing.
            HomeFeed.ConfirmOpen();
            if (!QuickResume.IsSuspended(g.Key))
            {
                DebugLogger.Log($"[QuickResume] {g.Name} is no longer suspended: starting it");
                _host.StartGame(g);
                return;
            }
            _homeFeed.SuspendRunningOtherThan(g);
            _gamePage.Close();
            Show(g);
            var ms = await QuickResume.ResumeAsync(g.Key, Time);
            Hide(delayMs: ms == null ? 0 : 600);
            if (ms == null) _host.ShowToast(L10n.Format("CouldntBring0Back", g.Name), NoticeKind.Error);
        }
    }
}
