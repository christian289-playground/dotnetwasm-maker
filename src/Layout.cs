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
        var p = Bounds(a);
        var q = Bounds(b);
        var dx = Math.Max(0, Math.Max(p.X0 - q.X1, q.X0 - p.X1));
        var dy = Math.Max(0, Math.Max(p.Y0 - q.Y1, q.Y0 - p.Y1));
        // Separated along one axis only: the outlines may still be further apart, never closer.
        if (Math.Max(dx, dy) > 8) return Math.Sqrt(dx * dx + dy * dy);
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
        var placed = new (double X, double Y, double W, double D)[n];
        foreach (var order in Orders(sizes))
            for (var turns = 0; turns < 1 << n; turns++)
            {
                double width = 0, depth = 0;
                for (var i = 0; i < n; i++)
                {
                    var turn = (turns >> order[i] & 1) == 1;
                    var (w, d) = turn ? (sizes[order[i]].D, sizes[order[i]].W) : sizes[order[i]];
                    var pick = (X: 0.0, Y: 0.0);
                    var cost = double.MaxValue;
                    for (var a = -1; a < i; a++)
                        for (var b = -1; b < i; b++)
                        {
                            var x = a < 0 ? 0 : placed[a].X + placed[a].W + wall;
                            var y = b < 0 ? 0 : placed[b].Y + placed[b].D + wall;
                            double nw = Math.Max(width, x + w), nd = Math.Max(depth, y + d);
                            var c = Score(nw, nd) + (x + y) * 1e-3;
                            if (c < cost && Free(x, y, w, d, i)) (pick, cost) = ((x, y), c);
                        }
                    placed[i] = (pick.X, pick.Y, w, d);
                    width = Math.Max(width, pick.X + w);
                    depth = Math.Max(depth, pick.Y + d);
                }
                var score = Score(width, depth);
                if (score >= bestScore) continue;
                bestScore = score;
                for (var i = 0; i < n; i++)
                    best[order[i]] = (placed[i].X + placed[i].W / 2 - width / 2, placed[i].Y + placed[i].D / 2 - depth / 2, (turns >> order[i] & 1) == 1);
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
