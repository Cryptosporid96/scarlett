using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using System.Numerics;

namespace Scarlett.Controls
{
    /// <summary>
    /// A scroller that reaches above its control's own top (room for the top row's glows) draws what scrolls up into that
    /// strip, over what sits above the control (the search bar). This clips one element of its scrolled content so that,
    /// scrolled, nothing of it is drawn above the control's top; at rest the strip is still drawn (the top row's glow), and
    /// it closes over the first <c>bleed</c> of scrolling, so there's no jump. The clip follows the scroller on the
    /// compositor, so it keeps up with an animated scroll.
    /// </summary>
    internal static class ScrollTopClip
    {
        /// <param name="element">A child of the scroller's content, not the content itself, laid out from the content's top or as the tiles below.</param>
        /// <param name="line">Where the control's own top is in <paramref name="element"/>'s coordinates, at rest.</param>
        /// <param name="bleed">How far above <paramref name="line"/> may be drawn at rest.</param>
        internal static void Apply(UIElement element, ScrollViewer scroll, double line, double bleed)
        {
            // A rectangle far wider and taller than any page: a geometric clip doesn't go by the visual's size, which
            // XAML doesn't set.
            const float Far = 1_000_000;
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var area = compositor.CreateRectangleGeometry();
            area.Size = new Vector2(2 * Far, 2 * Far);
            var follow = compositor.CreateExpressionAnimation(
                "Vector2(-far, line - bleed + Max(0, -scroll.Translation.Y) + Min(Max(0, -scroll.Translation.Y), bleed))");
            follow.SetScalarParameter("far", Far);
            follow.SetScalarParameter("line", (float)line);
            follow.SetScalarParameter("bleed", (float)bleed);
            follow.SetReferenceParameter("scroll", ElementCompositionPreview.GetScrollViewerManipulationPropertySet(scroll));
            area.StartAnimation(nameof(CompositionRectangleGeometry.Offset), follow);
            visual.Clip = compositor.CreateGeometricClip(area);
        }
    }
}
