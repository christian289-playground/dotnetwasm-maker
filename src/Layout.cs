using Point = (double X, double Y);

/// <summary>Plan-view geometry: footprints, exact spacing between them and drawer packing.</summary>
public static class Layout
{
    public static Point[] Circle(double r)
    {
        const int segments = 96;
        var points = new Point[segments];
        for (var i = 0; i < segments; i++) points[i] = (r * Math.Cos(2 * Math.PI * i / segments), r * Math.Sin(2 * Math.PI * i / segments));
        return points;
    }

    public static Point[] Rect(double halfX, double halfY) => [(-halfX, -halfY), (halfX, -halfY), (halfX, halfY), (-halfX, halfY)];

    public static Point[] Place(Point[] shape, double x, double y, bool turn) =>
        Array.ConvertAll(shape, p => turn ? (x - p.Y, y + p.X) : (x + p.X, y + p.Y));

    public static double Area(Point[] p)
    {
        var sum = 0.0;
        for (var i = 0; i < p.Length; i++)
        {
            var q = p[(i + 1) % p.Length];
            sum += p[i].X * q.Y - q.X * p[i].Y;
        }
        return Math.Abs(sum) / 2;
    }

    public static (double X0, double Y0, double X1, double Y1) Bounds(IEnumerable<Point> points)
    {
        var b = (X0: double.MaxValue, Y0: double.MaxValue, X1: double.MinValue, Y1: double.MinValue);
        foreach (var (x, y) in points) b = (Math.Min(b.X0, x), Math.Min(b.Y0, y), Math.Max(b.X1, x), Math.Max(b.Y1, y));
        return b;
    }

    /// <summary>Material left between two openings; 0 when they overlap.</summary>
    public static double Gap(Point[] a, Point[] b)
    {
        if (Contains(a, b[0]) || Contains(b, a[0])) return 0;
        var best = double.MaxValue;
        for (var i = 0; i < a.Length; i++)
            for (var j = 0; j < b.Length; j++)
            {
                Point a0 = a[i], a1 = a[(i + 1) % a.Length], b0 = b[j], b1 = b[(j + 1) % b.Length];
                if (Side(a0, a1, b0) * Side(a0, a1, b1) < 0 && Side(b0, b1, a0) * Side(b0, b1, a1) < 0) return 0;
                best = Math.Min(best, Math.Min(ToSegment(a0, b0, b1), ToSegment(b0, a0, a1)));
            }
        return Math.Sqrt(best);
    }

    static double Side(Point a, Point b, Point p) => (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);

    static double ToSegment(Point p, Point a, Point b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, length = dx * dx + dy * dy;
        var t = length == 0 ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / length, 0, 1);
        double x = a.X + dx * t - p.X, y = a.Y + dy * t - p.Y;
        return x * x + y * y;
    }

    static bool Contains(Point[] shape, Point p)
    {
        var inside = false;
        for (int i = 0, j = shape.Length - 1; i < shape.Length; j = i++)
            if (shape[i].Y > p.Y != shape[j].Y > p.Y &&
                p.X < (shape[j].X - shape[i].X) * (p.Y - shape[i].Y) / (shape[j].Y - shape[i].Y) + shape[i].X) inside = !inside;
        return inside;
    }

    /// <summary>
    /// Bottom-left packing over insertion orders and quarter turns. Prefers a tray that fits the drawer,
    /// then one that fits the printer, then the smallest one.
    /// </summary>
    public static (double X, double Y, bool Turn)[] Pack((double W, double D)[] sizes, double wall, (double W, double D) drawer, (double W, double D) bed)
    {
        var n = sizes.Length;
        var best = new (double X, double Y, bool Turn)[n];
        var bestScore = double.MaxValue;
        var placed = new (double X, double Y, double W, double D, bool Turn)[n];
        // For larger sets, branch on the first four items in each order. At each later step
        // compare both orientations locally instead of doubling the number of complete layouts.
        var branch = n <= 6 ? n : 4;
        foreach (var order in Orders(sizes))
            for (var turns = 0; turns < 1 << branch; turns++)
            {
                double width = 0, depth = 0;
                for (var i = 0; i < n; i++)
                {
                    var size = sizes[order[i]];
                    var cost = double.MaxValue;
                    var first = (turns >> i) & 1;
                    for (var turn = first; turn <= (i < branch ? first : 1); turn++)
                    {
                        var (w, d) = turn == 0 ? size : (size.D, size.W);
                        for (var a = -1; a < i; a++)
                        {
                            var x = a < 0 ? 0 : placed[a].X + placed[a].W + wall;
                            var nw = Math.Max(width, x + w);
                            for (var b = -1; b < i; b++)
                            {
                                var y = b < 0 ? 0 : placed[b].Y + placed[b].D + wall;
                                var c = Score(nw, Math.Max(depth, y + d)) + (x + y) * 1e-3;
                                if (c >= cost || !Free(x, y, w, d, i)) continue;
                                placed[i] = (x, y, w, d, turn == 1);
                                cost = c;
                            }
                        }
                    }
                    width = Math.Max(width, placed[i].X + placed[i].W);
                    depth = Math.Max(depth, placed[i].Y + placed[i].D);
                }
                var score = Score(width, depth);
                if (score >= bestScore) continue;
                bestScore = score;
                for (var i = 0; i < n; i++)
                    best[order[i]] = (placed[i].X + placed[i].W / 2 - width / 2, placed[i].Y + placed[i].D / 2 - depth / 2, placed[i].Turn);
            }
        return best;

        double Score(double w, double d)
        {
            w += 2 * wall;
            d += 2 * wall;
            var printable = (w <= bed.W && d <= bed.D) || (d <= bed.W && w <= bed.D);
            return w * d + (w <= drawer.W && d <= drawer.D ? 0 : 1e8) + (printable ? 0 : 1e7);
        }

        bool Free(double x, double y, double w, double d, int count)
        {
            for (var i = 0; i < count; i++)
            {
                var o = placed[i];
                if (x < o.X + o.W + wall - 1e-9 && o.X < x + w + wall - 1e-9 && y < o.Y + o.D + wall - 1e-9 && o.Y < y + d + wall - 1e-9) return false;
            }
            return true;
        }
    }

    static IEnumerable<int[]> Orders((double W, double D)[] sizes)
    {
        var all = Enumerable.Range(0, sizes.Length).ToArray();
        if (sizes.Length <= 4) return Permute(all, 0);
        return [
            [.. all.OrderByDescending(i => sizes[i].W * sizes[i].D)],
            [.. all.OrderByDescending(i => Math.Max(sizes[i].W, sizes[i].D))],
            [.. all.OrderByDescending(i => Math.Min(sizes[i].W, sizes[i].D))]
        ];
    }

    static IEnumerable<int[]> Permute(int[] items, int start)
    {
        if (start >= items.Length - 1)
        {
            yield return items;
            yield break;
        }
        for (var i = start; i < items.Length; i++)
        {
            (items[start], items[i]) = (items[i], items[start]);
            foreach (var result in Permute(items, start + 1)) yield return result;
            (items[start], items[i]) = (items[i], items[start]);
        }
    }
}
