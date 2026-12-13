using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Scarlett.Services;
using Scarlett.Services.Library;
using Scarlett.Theming;
using System;
using System.Numerics;
using System.Threading.Tasks;

namespace Scarlett.Controls
{
    /// <summary>
    /// Scarlett's notifications ("Added Hades to Games", "Couldn't connect …"): a <see cref="NoticeCard"/> at the top
    /// centre of the screen, over a game or Scarlett itself, in a non-activating, click-through
    /// <see cref="GameSurfaceWindow"/> as Sleep when idle's countdown uses: it never takes focus or input. One at a time,
    /// the newest replacing the last. How long one stays is <see cref="NoticeRules"/>'; work in progress stays until its
    /// caller shows the result or hides it. While the idle countdown holds the same spot, a notification waits hidden and
    /// comes back if it still has time left. UI thread only.
    /// </summary>
    internal sealed class ShellNotice
    {
        // Design units: the window is the widest card and three lines tall, and the card sits at its top centre on a
        // transparent ground, so the window never needs fitting to the text.
        private const double WindowWidth = NoticeCard.MaxWidth, WindowHeight = 124;
        private const float Rise = 14;
        private static double Edge => Metrics.AchievementPopup.Edge;
        private static double Side => Metrics.AchievementPopup.Side;

        private readonly DispatcherQueueTimer _timer;
        private GameSurfaceWindow? _window;
        private Border? _card;
        private string? _text;
        private NoticeKind _kind;
        private DateTime _until;
        private bool _covered;
        private int _generation;

        public ShellNotice(DispatcherQueue dispatcher)
        {
            _timer = dispatcher.CreateTimer();
            _timer.IsRepeating = false;
            _timer.Tick += (_, _) => Hide();
        }

        /// <summary>On screen (or fading out).</summary>
        public bool Showing { get; private set; }

        /// <summary>Show <paramref name="text"/> as a notification of <paramref name="kind"/>, replacing the one showing.</summary>
        public void Show(string text, NoticeKind kind = NoticeKind.Info)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            var stay = NoticeRules.Duration(kind, text);
            if (kind == NoticeKind.Error) DebugLogger.Log($"[Notice] error: {text}");
            _text = text;
            _kind = kind;
            _until = DateTime.UtcNow + stay;
            _timer.Stop();
            _timer.Interval = stay;
            _timer.Start();
            if (!_covered) Present();
        }

        /// <summary>Take the notification away now (fading), if one is showing.</summary>
        public void Hide()
        {
            _timer.Stop();
            if (_kind == NoticeKind.Working && _text != null && DateTime.UtcNow >= _until - TimeSpan.FromSeconds(1))
                DebugLogger.Log($"[Notice] work in progress hit the {NoticeRules.WorkingLimit.TotalMinutes:0}-minute limit: {_text}");
            _text = null;
            if (!Showing) return;
            int generation = ++_generation;
            if (_card is { } card)
            {
                card.Opacity = 0;
                card.Translation = new Vector3(0, -Rise, 0);
            }
            _ = TakeDownAfterAsync(generation, Motion.Fast);
        }

        /// <summary>
        /// Sleep when idle's countdown is showing in the same spot (true) or has gone (false). A notification waits hidden
        /// under it and comes back afterwards if it still has time left.
        /// </summary>
        public void SetCovered(bool covered)
        {
            if (_covered == covered) return;
            _covered = covered;
            if (covered)
            {
                if (Showing) TakeDown();
            }
            else if (_text != null && DateTime.UtcNow < _until) Present();
        }

        private void Present()
        {
            if (_text == null) return;
            int generation = ++_generation;
            bool entering = !Showing;
            try
            {
                _window ??= new GameSurfaceWindow(clickThrough: true);
                var card = NoticeCard.Build(_kind, NoticeCard.Title(_text, _kind));
                card.MaxWidth = NoticeCard.MaxWidth;
                card.MinWidth = NoticeCard.MinWidth;
                card.HorizontalAlignment = HorizontalAlignment.Center;
                card.VerticalAlignment = VerticalAlignment.Top;
                card.OpacityTransition = new ScalarTransition { Duration = Motion.Fast };
                card.TranslationTransition = new Vector3Transition { Duration = Motion.Normal };
                if (entering)
                {
                    // Drawn where it starts, then let go: it slides down a little and fades in.
                    card.Opacity = 0;
                    card.Translation = new Vector3(0, -Rise, 0);
                    card.Loaded += (_, _) =>
                    {
                        if (generation != _generation) return;
                        card.Opacity = 1;
                        card.Translation = Vector3.Zero;
                    };
                }
                _card = card;
                var ground = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
                ground.Children.Add(card);
                _window.Content = ground;
                // Over whatever is in front, on its display; Scarlett's own window when nothing is.
                var front = LaunchMonitor.Foreground;
                var over = front != IntPtr.Zero ? front : App.MainHwnd;
                // Over Scarlett during a theme preview, below the preview's bar rather than across its edge.
                double edge = Edge + (over == App.MainHwnd && Surfaces.Themes.ThemePreview.Active ? Surfaces.Recovery.RecoveryLook.BarHeight : 0);
                _window.ShowPopup(over, WindowWidth, WindowHeight, AchievementPopupLook.Top, edge, Side);
                Showing = true;
            }
            catch (Exception ex)
            {
                DebugLogger.Log($"[Notice] couldn't show \"{_text}\": {ex.Message}");
                TakeDown();
            }
        }

        private async Task TakeDownAfterAsync(int generation, TimeSpan after)
        {
            await Task.Delay(after);
            if (generation == _generation) TakeDown();
        }

        private void TakeDown()
        {
            ++_generation;
            Showing = false;
            _card = null;
            try
            {
                _window?.Hide();
                if (_window != null) _window.Content = null;
            }
            catch (Exception ex) { DebugLogger.Log($"[Notice] hiding failed: {ex.Message}"); }
        }
    }
}
