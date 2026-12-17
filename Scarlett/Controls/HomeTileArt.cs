using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using System.Numerics;
using Windows.UI;

namespace Scarlett.Controls
{
    /// <summary>
    /// A Home tile's picture, drawn by the compositor: the art, the colour behind it, the shade and the logo are fitted
    /// to the tile's bounds by the compositor itself, so the tile grows and shrinks without a layout pass. Each layer
    /// fills the tile the way the XAML it stands for did (an Image's stretch and alignment in a Grid), and the corners
    /// are rounded like a Grid's.
    /// </summary>
    internal sealed class HomeTileArt
    {
        private readonly UIElement _host;
        private readonly Compositor _compositor;
        private readonly RectangleClip _clip;

        internal UIElement Host => _host;

        internal HomeTileArt(UIElement host, double cornerRadius)
        {
            _host = host;
            _compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
            Base = _compositor.CreateContainerVisual();
            var radius = new Vector2((float)cornerRadius);
            _clip = _compositor.CreateRectangleClip(0, 0, 0, 0, radius, radius, radius, radius);
            Base.Clip = _clip;
            ElementCompositionPreview.SetElementChildVisual(host, Base);
        }

        /// <summary>The tile's own layers; a group added with <see cref="AddGroup"/> draws over them.</summary>
        internal ContainerVisual Base { get; }

        /// <summary>Layers that fade together (a Grid with its own Opacity), above what the tile has so far.</summary>
        internal ContainerVisual AddGroup()
        {
            var group = _compositor.CreateContainerVisual();
            group.RelativeSizeAdjustment = Vector2.One;
            Base.Children.InsertAtTop(group);
            return group;
        }

        /// <summary>A colour over the whole tile (a Grid's Background): <paramref name="behind"/> the group's layers, or over them.</summary>
        internal void AddColor(ContainerVisual into, Color color, bool behind = false) =>
            Add(into, _compositor.CreateColorBrush(color), 0, behind);

        /// <summary>
        /// A picture fitted to the tile: <paramref name="cover"/> fills it and crops (UniformToFill), otherwise the whole
        /// picture shows (Uniform, always centred). A cover is cropped around its middle when <paramref name="centred"/>,
        /// from its top left corner otherwise (an Image left to stretch crops there). <paramref name="inset"/> is the Image's Margin.
        /// </summary>
        internal void AddArt(ContainerVisual into, LoadedImageSurface art, bool cover, bool centred, double inset = 0)
        {
            var brush = _compositor.CreateSurfaceBrush(art);
            brush.Stretch = cover ? CompositionStretch.UniformToFill : CompositionStretch.Uniform;
            brush.HorizontalAlignmentRatio = brush.VerticalAlignmentRatio = cover && !centred ? 0 : 0.5f;
            Add(into, brush, (float)inset, behind: false);
        }

        /// <summary>A shade from top to bottom over the whole tile.</summary>
        internal void AddShade(ContainerVisual into, Color top, Color bottom)
        {
            var brush = _compositor.CreateLinearGradientBrush();
            brush.StartPoint = new Vector2(0.5f, 0);
            brush.EndPoint = new Vector2(0.5f, 1);
            brush.ColorStops.Add(_compositor.CreateColorGradientStop(0, top));
            brush.ColorStops.Add(_compositor.CreateColorGradientStop(1, bottom));
            Add(into, brush, 0, behind: false);
        }

        private void Add(ContainerVisual into, CompositionBrush brush, float inset, bool behind)
        {
            var layer = _compositor.CreateSpriteVisual();
            layer.Brush = brush;
            layer.RelativeSizeAdjustment = Vector2.One;
            if (inset > 0)
            {
                layer.Offset = new Vector3(inset, inset, 0);
                layer.Size = new Vector2(-2 * inset);
            }
            if (behind) into.Children.InsertAtBottom(layer);
            else into.Children.InsertAtTop(layer);
        }

        /// <summary>
        /// The tile's size is the compositor's from here on: the picture and its rounded edge keep to
        /// <paramref name="size"/> (<paramref name="right"/> and <paramref name="bottom"/> are its two parts), and every
        /// layer follows, with no layout.
        /// </summary>
        internal void Follow(ExpressionAnimation size, ExpressionAnimation right, ExpressionAnimation bottom)
        {
            Base.StartAnimation("Size", size);
            _clip.StartAnimation("Right", right);
            _clip.StartAnimation("Bottom", bottom);
        }

        internal void Close()
        {
            ElementCompositionPreview.SetElementChildVisual(_host, null);
            Base.Dispose();
        }
    }
}
