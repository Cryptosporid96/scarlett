using System.Linq;
using Scarlett.Services;
using Xunit;

namespace Scarlett.Tests;

public class FrameTimeGraphTests
{
    [Theory]
    [InlineData("compact", true)]
    [InlineData("full", true)]
    [InlineData("row", false)]
    [InlineData("minimal", false)]
    [InlineData("off", false)]
    public void Drawn_only_in_compact_and_full(string style, bool drawn) =>
        Assert.Equal(drawn, FrameTimeGraph.DrawnIn(style));

    [Theory]
    [InlineData(7.9, 1000 / 120.0)]
    [InlineData(8.4, 1000 / 60.0)]
    [InlineData(16.6, 1000 / 60.0)]
    [InlineData(20, 1000 / 30.0)]
    [InlineData(45, 50)]
    [InlineData(90, 100)]
    [InlineData(150, 200)]
    [InlineData(250, 300)]
    public void Top_is_the_first_step_the_worst_frame_fits_under(double worst, double top) =>
        Assert.Equal(top, FrameTimeGraph.Top(worst), 6);

    [Fact]
    public void Columns_copy_the_samples_while_they_fit()
    {
        var columns = new double[10];
        int n = FrameTimeGraph.Columns(new[] { 16.0, 17.0, 40.0 }, columns, out double worst);
        Assert.Equal(3, n);
        Assert.Equal(new[] { 16.0, 17.0, 40.0 }, columns[..3]);
        Assert.Equal(40, worst);
    }

    [Fact]
    public void Columns_keep_a_single_slow_frame_when_squeezed()
    {
        var samples = new double[120];
        for (int i = 0; i < samples.Length; i++) samples[i] = 8.3;
        samples[77] = 50; // one stutter
        var columns = new double[30];
        int n = FrameTimeGraph.Columns(samples, columns, out double worst);
        Assert.Equal(30, n);
        Assert.Equal(50, worst);
        Assert.Contains(50.0, columns);
        Assert.Equal(29, columns.Count(c => c == 8.3));
    }

    [Fact]
    public void Columns_of_nothing_are_none()
    {
        Assert.Equal(0, FrameTimeGraph.Columns(System.Array.Empty<double>(), new double[4], out double worst));
        Assert.Equal(0, worst);
    }

    [Fact]
    public void Y_puts_zero_at_the_bottom_and_clamps_at_the_top()
    {
        Assert.Equal(110f, FrameTimeGraph.Y(0, 20, 10, 100));
        Assert.Equal(60f, FrameTimeGraph.Y(10, 20, 10, 100));
        Assert.Equal(10f, FrameTimeGraph.Y(20, 20, 10, 100));
        Assert.Equal(10f, FrameTimeGraph.Y(500, 20, 10, 100));
    }

    [Fact]
    public void Stamp_changes_with_the_samples_only()
    {
        Assert.Equal("", FrameTimeGraph.Stamp(null));
        Assert.Equal("", FrameTimeGraph.Stamp(System.Array.Empty<double>()));
        Assert.Equal(FrameTimeGraph.Stamp(new[] { 16.6, 16.7 }), FrameTimeGraph.Stamp(new[] { 16.6, 16.7 }));
        Assert.NotEqual(FrameTimeGraph.Stamp(new[] { 16.6, 16.7 }), FrameTimeGraph.Stamp(new[] { 16.6, 33.4 }));
    }

    [Fact]
    public void Top_label_is_whole_milliseconds() =>
        Assert.Equal("17 ms", FrameTimeGraph.TopLabel(1000 / 60.0));
}
