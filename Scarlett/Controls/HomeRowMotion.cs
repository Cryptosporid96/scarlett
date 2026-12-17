using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;

namespace Scarlett.Controls
{
    /// <summary>
    /// The Home row's motion, run by the compositor on its own thread. Each tile has one animated number: how far it
    /// has grown (0 at rest, 1 focused). Every position and size in the row is an expression of those numbers and of
    /// the scroll, so a press only starts an animation or two and no frame after it needs the UI thread.
    /// The curve is the one the row always had: each value closes a fixed share of what is left per unit of time.
    /// </summary>
    internal sealed class HomeRowMotion
    {
        /// <summary>A speed at or above this means no animation: values are set, not eased.</summary>
        internal const double Instant = 1000;

        // An ease ends once e^-Settle of the way is left: about a tenth of a pixel in a thousand.
        private const double Settle = 9;
        // Starting an animation costs by the key frame, and a press starts several: no more of them than the curve needs.
        private const int Steps = 12, FollowSteps = 32;

        private const string Width = "(me.cw + me.dw * me.f)", Height = "(me.ch + me.dh * me.f)";
        // To whole screen pixels, as XAML's layout rounds an element's size.
        private const string WholeWidth = "(Floor(" + Width + " * row.scale + 0.5) / row.scale)";
        private const string WholeHeight = "(Floor(" + Height + " * row.scale + 0.5) / row.scale)";

        private readonly Compositor _compositor;
        private readonly CompositionPropertySet _row;
        private readonly ExpressionAnimation _first, _next, _place, _size, _right, _bottom, _fade, _scaled, _unscaled;
        private readonly Dictionary<double, ScalarKeyFrameAnimation> _eases = new();
        private Vector4KeyFrameAnimation? _follow;
        private (double Tile, double Scroll, double Ring) _followSpeeds;
        private float _left = float.NaN, _scale = float.NaN, _lead = float.NaN;

        /// <summary>One tile's numbers: how far it has grown, its two sizes, and where the tiles before it put it.</summary>
        internal sealed class Part
        {
            internal required CompositionPropertySet Set;
            internal required Visual Visual;
            internal readonly float[] Shape = { float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN, float.NaN };
            internal float Laid = float.NaN;
        }

        private static readonly string[] ShapeNames = { "cw", "dw", "ch", "dh", "gap", "ox", "lift", "anchor", "top" };

        /// <param name="canvas">What holds the tiles: scrolling moves it.</param>
        internal HomeRowMotion(UIElement canvas)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(canvas, true);
            var visual = ElementCompositionPreview.GetElementVisual(canvas);
            _compositor = visual.Compositor;
            _row = _compositor.CreatePropertySet();
            foreach (var name in new[] { "scroll", "left", "lead" }) _row.InsertScalar(name, 0);
            _row.InsertScalar("scale", 1);

            visual.StartAnimation("Translation", Expression("Vector3(-row.scroll, 0, 0)"));
            _first = Expression("row.left + me.gap");
            _next = Expression("prev.x + prev.cw + prev.dw * prev.f + me.gap");
            // A cartridge's drawing reaches past its outline by a share of its width (ox) and sits above the baseline (lift).
            _place = Expression("Vector3(me.x - me.ox * " + Width + ", me.anchor - (1 - me.top) * " + Height
                + " + (2 * me.top - 1) * (me.lift + me.ox * " + Width + "), 0)");
            _size = Expression("Vector2(" + WholeWidth + ", " + WholeHeight + ")");
            _right = Expression(WholeWidth);
            _bottom = Expression(WholeHeight);
            _fade = Expression("me.f");
            // A tile XAML laid out at one width (lw), shown at the width it has grown to; and the reverse, for what must not scale with it.
            _scaled = Expression("Vector3(" + Width + " / me.lw, " + Width + " / me.lw, 1)");
            _unscaled = Expression("Vector3(me.lw / Max(1, " + Width + "), me.lw / Max(1, " + Width + "), 1)");
        }

        private ExpressionAnimation Expression(string text)
        {
            var expression = _compositor.CreateExpressionAnimation(text);
            expression.SetReferenceParameter("row", _row);
            return expression;
        }

        /// <summary>The row's own measures: where it starts, and screen pixels per effective pixel.</summary>
        internal void Frame(double left, double scale)
        {
            Set(_row, "left", ref _left, left);
            Set(_row, "scale", ref _scale, scale);
        }

        private static void Set(CompositionPropertySet set, string name, ref float held, double value)
        {
            if (held == (float)value) return;
            set.InsertScalar(name, held = (float)value);
        }

        /// <summary>A tile after <paramref name="previous"/> (null for the first): the compositor keeps it in its place from here on.</summary>
        internal Part Add(UIElement root, Part? previous)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(root, true);
            var set = _compositor.CreatePropertySet();
            set.InsertScalar("f", 0);
            set.InsertScalar("x", 0);
            foreach (var name in ShapeNames) set.InsertScalar(name, 0);
            set.InsertScalar("lw", 1);
            var part = new Part { Set = set, Visual = ElementCompositionPreview.GetElementVisual(root) };

            var x = previous == null ? _first : _next;
            x.SetReferenceParameter("me", set);
            if (previous != null) x.SetReferenceParameter("prev", previous.Set);
            set.StartAnimation("x", x);
            _place.SetReferenceParameter("me", set);
            part.Visual.StartAnimation("Translation", _place);
            return part;
        }

        /// <summary>The tile's picture follows its size, and its wide art fades in as it grows.</summary>
        internal void Draw(Part part, HomeTileArt art, Visual? wide)
        {
            _size.SetReferenceParameter("me", part.Set);
            _right.SetReferenceParameter("me", part.Set);
            _bottom.SetReferenceParameter("me", part.Set);
            art.Follow(_size, _right, _bottom);
            if (wide == null) return;
            _fade.SetReferenceParameter("me", part.Set);
            wide.StartAnimation("Opacity", _fade);
        }

        /// <summary>
        /// The glow follows the same compositor-sized tile, extending past its bounds by its own spread. <paramref name="host"/>
        /// holds it in the row apart from its tile (beneath all of them), so it is kept at the tile's place here.
        /// </summary>
        internal void DrawGlow(Part part, CardGlow glow, UIElement host)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(host, true);
            _place.SetReferenceParameter("me", part.Set);
            ElementCompositionPreview.GetElementVisual(host).StartAnimation("Translation", _place);
            string spread = (CardGlow.Spread * 2).ToString(CultureInfo.InvariantCulture);
            var size = Expression("Vector2(" + WholeWidth + " + " + spread + ", " + WholeHeight + " + " + spread + ")");
            size.SetReferenceParameter("me", part.Set);
            glow.FollowSize(size);
        }

        /// <summary>
        /// A tile whose content XAML lays out and which keeps its proportions as it grows (a cartridge): XAML lays it
        /// out once, at its focused size (<see cref="Laid"/>), and the compositor scales that to the size it has. <paramref name="ring"/> fades in with the growth. <paramref name="steady"/>, if any, is a child
        /// that keeps its own size and its distance from the tile's corner (<paramref name="inset"/>).
        /// </summary>
        internal void Scale(Part part, UIElement ring, UIElement? steady, double inset)
        {
            _scaled.SetReferenceParameter("me", part.Set);
            part.Visual.StartAnimation("Scale", _scaled);
            _fade.SetReferenceParameter("me", part.Set);
            ElementCompositionPreview.GetElementVisual(ring).StartAnimation("Opacity", _fade);
            if (steady == null) return;
            var visual = ElementCompositionPreview.GetElementVisual(steady);
            // About the tile's corner, so the scaling of the tile and this cancel out in its position too.
            visual.CenterPoint = new Vector3((float)-inset, (float)-inset, 0);
            _unscaled.SetReferenceParameter("me", part.Set);
            visual.StartAnimation("Scale", _unscaled);
        }

        /// <summary>The width (of its outline) XAML has laid the tile out at.</summary>
        internal void Laid(Part part, double width) => Set(part.Set, "lw", ref part.Laid, width);

        /// <summary>
        /// A tile's size at rest and how much it grows, the gap before it, and for a cartridge how far its drawing
        /// reaches past its outline (as a share of its width), how far it sits from its anchor, and which edge is anchored.
        /// </summary>
        internal void Shape(Part part, double width, double grows, double height, double growsTall, double gap, double overhang, double lift,
            double anchor, bool topAligned)
        {
            Span<double> values = stackalloc double[] { width, grows, height, growsTall, gap, overhang, lift, anchor, topAligned ? 1 : 0 };
            for (int i = 0; i < values.Length; i++) Set(part.Set, ShapeNames[i], ref part.Shape[i], values[i]);
        }

        /// <summary>Grows the tile toward <paramref name="to"/> (0 at rest, 1 focused) from wherever it is now.</summary>
        internal void Focus(Part part, double to, double speed) => Go(part.Set, "f", to, speed);

        internal void Scroll(double to, double speed) => Go(_row, "scroll", to, speed);

        private void Go(CompositionPropertySet set, string name, double to, double speed)
        {
            if (speed >= Instant || speed <= 0)
            {
                set.StopAnimation(name);
                set.InsertScalar(name, (float)to);
                return;
            }
            var ease = Ease(speed);
            ease.SetScalarParameter("to", (float)to);
            set.StartAnimation(name, ease);
        }

        /// <summary>
        /// The row's ease as key frames: from wherever the value is when it starts, e^(-speed·t) of the way left after t.
        /// Between key frames a cubic matched to the curve's slope at both ends keeps to it.
        /// </summary>
        private ScalarKeyFrameAnimation Ease(double speed)
        {
            if (_eases.TryGetValue(speed, out var ease)) return ease;
            ease = _compositor.CreateScalarKeyFrameAnimation();
            double duration = Settle / speed;
            ease.Duration = TimeSpan.FromSeconds(duration);
            double before = 0;
            for (int i = 1; i <= Steps; i++)
            {
                double at = Progress(i, Steps);
                double span = speed * duration * (at - before), whole = 1 - Math.Exp(-span);
                var curve = _compositor.CreateCubicBezierEasingFunction(
                    new Vector2(1 / 3f, (float)(span / whole / 3)),
                    new Vector2(2 / 3f, (float)(1 - span * Math.Exp(-span) / whole / 3)));
                string value = i == Steps ? "to" : "to + (this.StartingValue - to) * " + Number(Math.Exp(-speed * duration * at));
                ease.InsertExpressionKeyFrame((float)at, value, curve);
                before = at;
            }
            return _eases[speed] = ease;
        }

        // Key frames sit close together at the start, where the value moves fastest.
        private static double Progress(int step, int steps) => (double)step * step / ((double)steps * steps);

        // Plain digits: the expression language has no exponent form, and the smallest factors here are around a millionth.
        private static string Number(double value)
        {
            string digits = value.ToString("0.############", CultureInfo.InvariantCulture);
            return value < 0 ? "(" + digits + ")" : digits;
        }

        /// <summary>
        /// The ring's ease. The ring closes in on the focused tile at its own speed while the tile is itself still moving:
        /// growing at the tiles' speed and sliding with the scroll. Given how far the tile ("tile") and the scroll
        /// ("scroll") have left to go when it starts and where the tile ends up ("to"), this is the path that gives,
        /// from wherever the ring is when it starts.
        /// </summary>
        internal Vector4KeyFrameAnimation Follow(double tileSpeed, double scrollSpeed, double ringSpeed)
        {
            if (_follow != null && _followSpeeds == (tileSpeed, scrollSpeed, ringSpeed)) return _follow;
            var follow = _compositor.CreateVector4KeyFrameAnimation();
            double duration = Settle / Math.Min(tileSpeed, Math.Min(scrollSpeed, ringSpeed));
            follow.Duration = TimeSpan.FromSeconds(duration);
            var linear = _compositor.CreateLinearEasingFunction();
            for (int i = 1; i <= FollowSteps; i++)
            {
                double at = Progress(i, FollowSteps), time = duration * at;
                double own = Math.Exp(-ringSpeed * time);
                string value = i == FollowSteps ? "to" :
                    "to + tile * " + Number(Lag(tileSpeed, ringSpeed, time, own)) +
                    " + scroll * " + Number(Lag(scrollSpeed, ringSpeed, time, own)) +
                    " + (this.StartingValue - to) * " + Number(own);
                follow.InsertExpressionKeyFrame((float)at, value, linear);
            }
            _followSpeeds = (tileSpeed, scrollSpeed, ringSpeed);
            return _follow = follow;
        }

        /// <summary>
        /// Builds the eases for these speeds and runs each once on nothing, so the first press doesn't pay for it.
        /// </summary>
        internal void Warm(double tileSpeed, double scrollSpeed, double ringSpeed)
        {
            if (tileSpeed >= Instant || tileSpeed <= 0) return;
            var scratch = _compositor.CreatePropertySet();
            scratch.InsertScalar("v", 0);
            scratch.InsertVector4("r", Vector4.Zero);
            foreach (double speed in new[] { tileSpeed, scrollSpeed })
            {
                var ease = Ease(speed);
                ease.SetScalarParameter("to", 0);
                scratch.StartAnimation("v", ease);
            }
            var follow = Follow(tileSpeed, scrollSpeed, ringSpeed);
            foreach (var name in new[] { "to", "tile", "scroll" }) follow.SetVector4Parameter(name, Vector4.Zero);
            scratch.StartAnimation("r", follow);
            scratch.StopAnimation("v");
            scratch.StopAnimation("r");
        }

        // How much of a target's remaining move the ring still trails by: the target settles at one speed, the ring chases at another.
        private static double Lag(double targetSpeed, double ringSpeed, double time, double own) =>
            Math.Abs(ringSpeed - targetSpeed) < 1e-6
                ? ringSpeed * time * own
                : ringSpeed / (ringSpeed - targetSpeed) * (Math.Exp(-targetSpeed * time) - own);

        /// <summary>
        /// The label of the row's first group: it stays at the row's start while its group is in view, and leaves with
        /// the group's last tile.
        /// </summary>
        internal void Lead(UIElement label, Part last, double width)
        {
            Set(_row, "lead", ref _lead, width);
            Bind(label, last, "Vector3(Clamp(row.left, row.left - row.scroll, Max(row.left - row.scroll, me.x + " + Width + " - row.scroll - row.lead)), 0, 0)");
        }

        /// <summary>The label of the group that starts at <paramref name="first"/>: over that tile until it reaches the row's start, then it stays there.</summary>
        internal void Trail(UIElement label, Part first) => Bind(label, first, "Vector3(Max(row.left, me.x - row.scroll), 0, 0)");

        /// <summary>
        /// The label of a group between two others: over its <paramref name="first"/> tile until that reaches the row's
        /// start, then it stays there while the group is in view, and leaves with its <paramref name="last"/> tile, so the
        /// next group's label takes the start in its place.
        /// </summary>
        internal void Between(UIElement label, Part first, Part last, double width)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(label, true);
            const string LastWidth = "(last.cw + last.dw * last.f)";
            var expression = Expression("Vector3(Min(Max(row.left, me.x - row.scroll), Max(me.x - row.scroll, last.x + " + LastWidth
                + " - row.scroll - w)), 0, 0)");
            expression.SetReferenceParameter("me", first.Set);
            expression.SetReferenceParameter("last", last.Set);
            expression.SetScalarParameter("w", (float)width);
            ElementCompositionPreview.GetElementVisual(label).StartAnimation("Translation", expression);
        }

        private void Bind(UIElement label, Part part, string text)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(label, true);
            var expression = Expression(text);
            expression.SetReferenceParameter("me", part.Set);
            ElementCompositionPreview.GetElementVisual(label).StartAnimation("Translation", expression);
        }
    }
}
