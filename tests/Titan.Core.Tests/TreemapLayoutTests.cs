using VoltMachyne.Titan.Core.Duplicates;
using Xunit;

namespace VoltMachyne.Titan.Core.Tests;

public sealed class TreemapLayoutTests
{
    [Fact]
    public void Areas_are_proportional_fill_the_box_and_never_overlap()
    {
        var sizes = new[] { 6.0, 6, 4, 3, 2, 2, 1 };
        var cells = TreemapLayout.Squarify(sizes.Select((s, i) => (i, s)), t => t.s, 0, 0, 600, 400);

        Assert.Equal(sizes.Length, cells.Count);
        Assert.Equal(600 * 400, cells.Sum(c => c.Width * c.Height), 6);
        foreach (var c in cells)
        {
            Assert.Equal(c.Item.s / sizes.Sum() * 600 * 400, c.Width * c.Height, 6);
            Assert.InRange(c.X, -1e-9, 600);
            Assert.InRange(c.Y, -1e-9, 400);
            Assert.True(c.X + c.Width <= 600 + 1e-6 && c.Y + c.Height <= 400 + 1e-6);
        }

        for (var i = 0; i < cells.Count; i++)
        {
            for (var j = i + 1; j < cells.Count; j++)
            {
                var a = cells[i];
                var b = cells[j];
                var overlapW = Math.Min(a.X + a.Width, b.X + b.Width) - Math.Max(a.X, b.X);
                var overlapH = Math.Min(a.Y + a.Height, b.Y + b.Height) - Math.Max(a.Y, b.Y);
                Assert.False(overlapW > 1e-6 && overlapH > 1e-6, $"{i} and {j} overlap");
            }
        }
    }

    [Fact]
    public void Rectangles_stay_close_to_squares()
    {
        var cells = TreemapLayout.Squarify(Enumerable.Range(1, 30).Select(i => (double)i), v => v, 0, 0, 800, 500);
        var worst = cells.Max(c => Math.Max(c.Width / c.Height, c.Height / c.Width));
        Assert.True(worst < 4.5, $"worst aspect ratio {worst:0.0}");
    }

    [Fact]
    public void Empty_zero_and_invalid_sizes_are_left_out()
    {
        Assert.Empty(TreemapLayout.Squarify(Array.Empty<double>(), v => v, 0, 0, 100, 100));
        Assert.Empty(TreemapLayout.Squarify([5.0], v => v, 0, 0, 0, 100));
        var cells = TreemapLayout.Squarify([0.0, -3, double.NaN, 5], v => v, 0, 0, 100, 50);
        var only = Assert.Single(cells);
        Assert.Equal(100, only.Width, 6);
        Assert.Equal(50, only.Height, 6);
    }
}
