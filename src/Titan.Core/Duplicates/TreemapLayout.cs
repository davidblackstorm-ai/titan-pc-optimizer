namespace VoltMachyne.Titan.Core.Duplicates;

public readonly record struct TreemapCell<T>(T Item, double X, double Y, double Width, double Height);

/// <summary>
/// Squarified treemap (Bruls, Huizing, van Wijk 2000): rectangles with an area proportional to the size, as close to
/// squares as possible, so that big folders are easy to see and to click. Pure maths: tested without a window.
/// </summary>
public static class TreemapLayout
{
    public static IReadOnlyList<TreemapCell<T>> Squarify<T>(IEnumerable<T> items, Func<T, double> weight, double x, double y, double width, double height)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(weight);
        var list = items.Select(i => (Item: i, W: weight(i))).Where(i => i.W > 0 && double.IsFinite(i.W)).OrderByDescending(i => i.W).ToList();
        var cells = new List<TreemapCell<T>>(list.Count);
        if (list.Count == 0 || width <= 0 || height <= 0)
        {
            return cells;
        }

        var total = list.Sum(i => i.W);
        var scale = width * height / total; // weight → area
        var queue = list.Select(i => (i.Item, A: i.W * scale)).ToList();
        var row = new List<(T Item, double A)>();
        var index = 0;
        while (index < queue.Count)
        {
            var side = Math.Min(width, height);
            var next = queue[index];
            if (row.Count == 0 || Worst(row, side) >= Worst([.. row, next], side))
            {
                row.Add(next);
                index++;
                continue;
            }

            (x, y, width, height) = LayRow(row, x, y, width, height, cells);
            row.Clear();
        }

        if (row.Count > 0)
        {
            LayRow(row, x, y, width, height, cells);
        }

        return cells;
    }

    /// <summary>The worst aspect ratio in a row laid along a side of length <paramref name="side"/>.</summary>
    private static double Worst<T>(List<(T Item, double A)> row, double side) => WorstOf(row.Select(r => r.A), side);

    private static double WorstOf(IEnumerable<double> areas, double side)
    {
        var a = areas.ToList();
        var s = a.Sum();
        if (s <= 0 || side <= 0)
        {
            return double.MaxValue;
        }

        var max = a.Max();
        var min = a.Min();
        var s2 = s * s;
        var w2 = side * side;
        return Math.Max(w2 * max / s2, s2 / (w2 * min));
    }

    private static (double X, double Y, double W, double H) LayRow<T>(List<(T Item, double A)> row, double x, double y, double width, double height, List<TreemapCell<T>> cells)
    {
        var sum = row.Sum(r => r.A);
        if (width >= height)
        {
            // Column on the left, items stacked top to bottom.
            var colW = sum / height;
            var cy = y;
            foreach (var (item, a) in row)
            {
                var h = a / colW;
                cells.Add(new TreemapCell<T>(item, x, cy, colW, h));
                cy += h;
            }

            return (x + colW, y, Math.Max(0, width - colW), height);
        }

        var rowH = sum / width;
        var cx = x;
        foreach (var (item, a) in row)
        {
            var w = a / rowH;
            cells.Add(new TreemapCell<T>(item, cx, y, w, rowH));
            cx += w;
        }

        return (x, y + rowH, width, Math.Max(0, height - rowH));
    }
}
