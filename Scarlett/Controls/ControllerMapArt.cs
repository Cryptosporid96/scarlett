using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Scarlett.Models;
using Scarlett.Services;
using Scarlett.Theming;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Windows.Foundation;
using static Scarlett.Controls.ControllerMapPreview;

namespace Scarlett.Controls
{
    /// <summary>
    /// The device picture of the Controller panel, for the device profile in use: the front of the device (the ROG Ally
    /// photo once it has been downloaded, otherwise a line drawing: the Legion Go models, or the standard gamepad), with
    /// Scarlett's own marks for what a front view can't show (the bumpers and triggers as tabs on the top edge). The back
    /// paddles are not drawn: they are behind the device. Buttons can be lit up (the focused label's), the ones that are
    /// changed are a shade lighter, and <see cref="Anchors"/> says where every button is, for the labels' connector lines
    /// (<see cref="IsBehind"/>: the button is on the back, so its line should pass under the picture).
    /// Everything is drawn in the 800 × 350 frame the photos and drawings share.
    /// </summary>
    internal sealed class ControllerMapArt
    {
        public const double Width = LineDrawing.Width, Height = LineDrawing.Height;

        /// <summary>
        /// Where Scarlett draws its own marks on a picture: x of the left shoulder (bumper and trigger tabs), the top edge
        /// of the device there, how much the tabs tilt (degrees, left side), and where the left back paddle sits.
        /// The right side is the mirror image. Measured from the drawings' outlines; the photos use their stick position.
        /// </summary>
        private sealed record Marks(double ShoulderX, double TopY, double Tilt, Point Paddle);

        private static readonly Marks XboxMarks = new(250, 44, -12, new Point(218, 262));
        private static readonly Dictionary<string, Marks> LegionMarks = new()
        {
            ["legion-go"] = new(112, 24, -3, new Point(92, 262)),
            ["legion-go-2"] = new(128, 30, -8, new Point(112, 262)),
            ["legion-go-s"] = new(118, 26, -6, new Point(98, 255)),
        };

        private static readonly GamepadInputId[] PhotoButtons =
        {
            GamepadInputId.A, GamepadInputId.B, GamepadInputId.X, GamepadInputId.Y, GamepadInputId.LS, GamepadInputId.RS,
            GamepadInputId.DPadUp, GamepadInputId.DPadDown, GamepadInputId.DPadLeft, GamepadInputId.DPadRight,
        };

        private readonly Dictionary<GamepadInputId, Point> _anchors = new();

        /// <summary>The picture, 800 × 350.</summary>
        public Grid Element { get; } = new() { Width = Width, Height = Height, IsHitTestVisible = false };

        /// <summary>Where each button drawn is, in <see cref="Element"/>'s 800 × 350 frame.</summary>
        public IReadOnlyDictionary<GamepadInputId, Point> Anchors => _anchors;

        /// <summary>The button is on the back of the device: its anchor is hidden by the picture.</summary>
        public static bool IsBehind(GamepadInputId id) => id is GamepadInputId.BackLeft or GamepadInputId.BackRight;

        /// <param name="selected">Buttons to light up.</param>
        /// <param name="mapped">Buttons drawn a shade lighter (changed in the map).</param>
        /// <param name="paddles">Draw the back paddles (the device has them).</param>
        /// <param name="changed">
        /// Called when the picture should be made again: the device photo was still downloading and has arrived, or it
        /// failed to load. Null: keep what was drawn.
        /// </param>
        public static ControllerMapArt Create(ISet<GamepadInputId> selected, ISet<GamepadInputId> mapped, bool paddles, Action? changed = null) =>
            new(DeviceProfile.Get(SettingsStore.Data.DeviceProfile), selected, mapped, paddles, changed);

        /// <summary>
        /// The picture alone, scaled to fit (for the preview pane beside a menu): <paramref name="selected"/> lit up, the
        /// changed buttons of the map being edited a shade lighter.
        /// </summary>
        public static FrameworkElement Picture(IEnumerable<GamepadInputId> selected, double maxHeight = 240)
        {
            var box = new Viewbox { Stretch = Stretch.Uniform, MaxHeight = maxHeight, IsHitTestVisible = false };
            var lit = selected.ToHashSet();
            void Build() => box.Child = Create(lit, MappedNow(), PaddlesExist, Build).Element;
            Build();
            return box;
        }

        /// <summary>The device has back paddles (as the mapping API sees it).</summary>
        public static bool PaddlesExist => ControllerMap.Exists(GamepadInputId.BackLeft);

        /// <summary>
        /// Buttons that do something other than their default in a map: a changed primary, or a secondary function.
        /// In apps (the map being edited fixes the gamepad as itself) the front buttons are themselves, so only the back
        /// paddles' primaries count there; in the In games map they are the Global map's.
        /// </summary>
        public static HashSet<GamepadInputId> MappedButtons(Game? map)
        {
            bool locked = ControllerMap.PadIsItself;
            return ControllerMap.Buttons()
                .Where(b => b.Exists && (((b.IsPaddle || !locked) && !ControllerMap.GetPrimary(map, b.Id).IsDefault) || ControllerMap.HasSecondary(map, b.Id)))
                .Select(b => b.Id).ToHashSet();
        }

        /// <summary>The changed buttons of what the picture page edits now: the Desktop map's (against its default layout), or <see cref="MappedButtons"/> of the map being edited.</summary>
        public static HashSet<GamepadInputId> MappedNow() =>
            ControllerMap.EditingDesktop
                ? DesktopMap.Buttons.Where(id => ControllerMap.Exists(id) && ControllerMap.DesktopIsChanged(id)).ToHashSet()
                : MappedButtons(ControllerMap.PadMap);

        private ControllerMapArt(DeviceProfile device, ISet<GamepadInputId> selected, ISet<GamepadInputId> mapped, bool paddles, Action? changed)
        {
            var overlay = new Canvas { Width = Width, Height = Height };
            Marks marks;
            string? board = device.Ally?.BoardPrefix;
            if (board != null && DevicePhotos.IsReady(board, "front") && DevicePhotos.Buttons(board, "front") is { } buttons)
            {
                var image = new Image { Stretch = Stretch.Fill, Width = Width, Height = Height };
                image.ImageFailed += (_, e) =>
                {
                    DebugLogger.Log($"[Controller] device picture failed: {e.ErrorMessage}");
                    changed?.Invoke();
                };
                image.Source = new BitmapImage(DevicePhotos.Uri(board, "front"));
                Element.Children.Add(image);
                foreach (var id in PhotoButtons)
                    if (buttons.TryGetProperty(id.ToString(), out var at))
                        _anchors[id] = new Point(at[0].GetDouble(), at[1].GetDouble());
                foreach (var id in mapped)
                    if (!selected.Contains(id)) AllyPhotoPreview.AddHighlight(overlay, buttons, id, selected: false);
                foreach (var id in selected) AllyPhotoPreview.AddHighlight(overlay, buttons, id, selected: true);
                marks = PhotoMarks(board, buttons);
            }
            else
            {
                // Not downloaded yet (or not an Ally): the drawing now, the photo when it arrives.
                if (board != null && changed != null && DevicePhotos.Info(board, "front") != null) WaitForPhoto(board, changed);
                var legion = LegionDrawing.FrontPen(device.Id);
                Element.Children.Add(LineDrawing.FrontView(legion ?? new Action<LineDrawing.Pen>(XboxControllerDrawing.DrawFront), selected, mapped, _anchors));
                marks = legion != null && LegionMarks.TryGetValue(device.Id, out var m) ? m : XboxMarks;
            }
            DrawMarks(overlay, marks, selected, mapped, paddles);
            Element.Children.Add(overlay);
        }

        private static async void WaitForPhoto(string board, Action changed)
        {
            // EnsureAsync never throws; this continues on the UI thread it was started from.
            if (await DevicePhotos.EnsureAsync(board, "front")) changed();
        }

        /// <summary>
        /// The photos have no shoulder or paddle positions in the front view: the shoulders sit above the stick, and the
        /// paddle where the back view has it (seen from behind, so mirrored), low on the grip.
        /// </summary>
        private static Marks PhotoMarks(string board, JsonElement front)
        {
            double stickX = front.TryGetProperty("LS", out var ls) ? ls[0].GetDouble() : 85;
            double paddleX = DevicePhotos.Buttons(board, "back") is { } back && back.TryGetProperty("BackLeft", out var bl)
                ? Width - bl[0].GetDouble() : 170;
            return new Marks(stickX + 15, 24, -6, new Point(paddleX, 250));
        }

        /// <summary>Tabs for the triggers and bumpers on the top edge, and where the back paddles are; both sides.</summary>
        private void DrawMarks(Canvas overlay, Marks m, ISet<GamepadInputId> selected, ISet<GamepadInputId> mapped, bool paddles)
        {
            foreach (bool left in new[] { true, false })
            {
                double X(double x) => left ? x : Width - x;
                double tilt = left ? m.Tilt : -m.Tilt;
                var trigger = left ? GamepadInputId.LT : GamepadInputId.RT;
                var bumper = left ? GamepadInputId.LB : GamepadInputId.RB;
                // The trigger sits behind and above the bumper, so it is drawn first.
                var triggerAt = new Point(X(m.ShoulderX - 6), Math.Max(10, m.TopY - 19));
                var bumperAt = new Point(X(m.ShoulderX + 8), m.TopY - 3);
                Mark(overlay, LineDrawing.Pill(triggerAt.X, triggerAt.Y, 52, 17, tilt), trigger, selected, mapped);
                Mark(overlay, LineDrawing.Pill(bumperAt.X, bumperAt.Y, 92, 12, tilt), bumper, selected, mapped);
                _anchors[trigger] = triggerAt;
                _anchors[bumper] = bumperAt;
                if (!paddles) continue;
                // The paddles are on the back of the grips, so nothing is drawn for them: the anchor is where a label's
                // line ends, out of sight behind the device.
                var paddle = left ? GamepadInputId.BackLeft : GamepadInputId.BackRight;
                var paddleAt = new Point(X(m.Paddle.X), m.Paddle.Y);
                _anchors[paddle] = paddleAt;
            }
        }

        private static void Mark(Canvas overlay, string data, GamepadInputId id, ISet<GamepadInputId> selected, ISet<GamepadInputId> mapped)
        {
            bool on = selected.Contains(id), isMapped = mapped.Contains(id);
            if (on) overlay.Children.Add(Shape(data, null, new SolidColorBrush(Palette.Alpha(Palette.Accent, 0x59)), 9, round: true));
            var shape = Shape(data,
                new SolidColorBrush(on ? Accent : isMapped ? LineDrawing.Mapped : Palette.Alpha(LineDrawing.Idle, 0xE0)),
                new SolidColorBrush(on ? Accent : isMapped ? LineDrawing.Bright : LineDrawing.Line), 1.6, round: true);
            overlay.Children.Add(shape);
        }
    }
}
