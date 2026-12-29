/// <summary>Row-major rigid transform with uniform scale: (x,y,z) → rows · (x,y,z,1).</summary>
public readonly record struct Affine(
    double Xx, double Xy, double Xz, double X0,
    double Yx, double Yy, double Yz, double Y0,
    double Zx, double Zy, double Zz, double Z0)
{
    public (double X, double Y, double Z) Apply(double x, double y, double z) => (
        Xx * x + Xy * y + Xz * z + X0,
        Yx * x + Yy * y + Yz * z + Y0,
        Zx * x + Zy * y + Zz * z + Z0);

    /// <summary>First <paramref name="inner"/>, then this transform.</summary>
    public Affine After(Affine inner)
    {
        var (x0, y0, z0) = Apply(inner.X0, inner.Y0, inner.Z0);
        return new(
            Xx * inner.Xx + Xy * inner.Yx + Xz * inner.Zx, Xx * inner.Xy + Xy * inner.Yy + Xz * inner.Zy, Xx * inner.Xz + Xy * inner.Yz + Xz * inner.Zz, x0,
            Yx * inner.Xx + Yy * inner.Yx + Yz * inner.Zx, Yx * inner.Xy + Yy * inner.Yy + Yz * inner.Zy, Yx * inner.Xz + Yy * inner.Yz + Yz * inner.Zz, y0,
            Zx * inner.Xx + Zy * inner.Yx + Zz * inner.Zx, Zx * inner.Xy + Zy * inner.Yy + Zz * inner.Zy, Zx * inner.Xz + Zy * inner.Yz + Zz * inner.Zz, z0);
    }

    /// <summary>Column-major 4×4, the layout WebGL matrices use.</summary>
    public double[] ToColumns() => [Xx, Yx, Zx, 0, Xy, Yy, Zy, 0, Xz, Yz, Zz, 0, X0, Y0, Z0, 1];
}

/// <summary>
/// A model measured from its triangles, in millimetres: L runs along the longest side from 0,
/// W is centred on 0 and T (the thinnest side) rises from 0, as if the object lay on a table.
/// </summary>
public sealed class Shape
{
    public const int Slices = 96;
    const int SampleTarget = 700;

    public readonly string Name;
    public readonly double Length, Width, Thick;
    public readonly double Step;
    /// <summary>Largest |W|, largest |T − Thick/2| and largest distance from the long axis in each slice.</summary>
    public readonly double[] HalfWidth = new double[Slices], HalfThick = new double[Slices], Radius = new double[Slices];
    /// <summary>Points spread over the triangle edges, for testing against the generated solid.</summary>
    public readonly double[] Samples;
    public readonly Affine FromModel;

    public Shape(string name, double[] metres, int[] triangles)
    {
        Name = name;
        Span<double> min = [double.MaxValue, double.MaxValue, double.MaxValue];
        Span<double> max = [double.MinValue, double.MinValue, double.MinValue];
        for (var i = 0; i < metres.Length; i++)
        {
            var axis = i % 3;
            min[axis] = Math.Min(min[axis], metres[i]);
            max[axis] = Math.Max(max[axis], metres[i]);
        }
        int l = 0, t = 0;
        for (var axis = 1; axis < 3; axis++)
        {
            if (max[axis] - min[axis] > max[l] - min[l]) l = axis;
            if (max[axis] - min[axis] <= max[t] - min[t]) t = axis;
        }
        var w = 3 - l - t;
        // Mirroring would turn a right-handed tool into a left-handed one, so flip W for odd axis orders.
        var sign = (w - l + 3) % 3 == 1 ? 1000.0 : -1000.0;
        Length = (max[l] - min[l]) * 1000;
        Width = (max[w] - min[w]) * 1000;
        Thick = (max[t] - min[t]) * 1000;
        Step = Length / Slices;
        FromModel = new(
            Pick(l, 0), Pick(l, 1), Pick(l, 2), -min[l] * 1000,
            Pick(w, 0) * sign / 1000, Pick(w, 1) * sign / 1000, Pick(w, 2) * sign / 1000, -(min[w] + max[w]) / 2 * sign,
            Pick(t, 0), Pick(t, 1), Pick(t, 2), -min[t] * 1000);

        var points = new double[metres.Length];
        for (var i = 0; i < metres.Length; i += 3)
            (points[i], points[i + 1], points[i + 2]) = FromModel.Apply(metres[i], metres[i + 1], metres[i + 2]);

        var total = 0.0;
        for (var i = 0; i < triangles.Length; i += 3)
            for (var e = 0; e < 3; e++)
                total += Slice(points, triangles[i + e] * 3, triangles[i + (e + 1) % 3] * 3);

        // Spread by edge length: long flat faces have few vertices but still need testing.
        var spacing = total / SampleTarget;
        var next = spacing / 2;
        var samples = new List<double>(SampleTarget * 3);
        for (var i = 0; i < triangles.Length; i += 3)
            for (var e = 0; e < 3; e++)
            {
                int a = triangles[i + e] * 3, b = triangles[i + (e + 1) % 3] * 3;
                var length = Distance(points, a, b);
                for (; next < length; next += spacing)
                    for (var axis = 0; axis < 3; axis++)
                        samples.Add(points[a + axis] + (points[b + axis] - points[a + axis]) * next / length);
                next -= length;
            }
        Samples = [.. samples];

        static double Pick(int axis, int column) => axis == column ? 1000 : 0;
    }

    static double Distance(double[] p, int a, int b)
    {
        double x = p[b] - p[a], y = p[b + 1] - p[a + 1], z = p[b + 2] - p[a + 2];
        return Math.Sqrt(x * x + y * y + z * z);
    }

    /// <summary>Clips one edge to every slice it crosses, so sparse meshes are still measured everywhere.</summary>
    double Slice(double[] p, int a, int b)
    {
        double la = p[a], lb = p[b];
        var first = Math.Clamp((int)(Math.Min(la, lb) / Step), 0, Slices - 1);
        var last = Math.Clamp((int)(Math.Max(la, lb) / Step), 0, Slices - 1);
        if (first == last)
        {
            Widen(first, p[a + 1], p[a + 2]);
            Widen(first, p[b + 1], p[b + 2]);
        }
        else
        {
            for (var k = first; k <= last; k++)
            {
                Cross(k, k * Step);
                Cross(k, (k + 1) * Step);
            }
        }
        return Distance(p, a, b);

        void Cross(int k, double l)
        {
            var f = Math.Clamp((l - la) / (lb - la), 0, 1);
            Widen(k, p[a + 1] + (p[b + 1] - p[a + 1]) * f, p[a + 2] + (p[b + 2] - p[a + 2]) * f);
        }
    }

    void Widen(int k, double w, double t)
    {
        t -= Thick / 2;
        HalfWidth[k] = Math.Max(HalfWidth[k], Math.Abs(w));
        HalfThick[k] = Math.Max(HalfThick[k], Math.Abs(t));
        Radius[k] = Math.Max(Radius[k], Math.Sqrt(w * w + t * t));
    }

    /// <summary>Largest radius between the base and <paramref name="height"/>, standing upright.</summary>
    public double RadiusUpTo(double height)
    {
        var r = 0.0;
        for (var k = 0; k < Slices && k * Step < height; k++) r = Math.Max(r, Radius[k]);
        return r;
    }

    /// <summary>The silhouette seen from above, grown by <paramref name="gap"/>, centred on the origin.</summary>
    public (double X, double Y)[] Outline(double gap)
    {
        const double fingerHalf = 11;
        var reach = (int)Math.Ceiling(gap / Step);
        var grown = new double[Slices];
        for (var k = 0; k < Slices; k++)
        {
            for (var j = Math.Max(0, k - reach); j <= Math.Min(Slices - 1, k + reach); j++)
                grown[k] = Math.Max(grown[k], HalfWidth[j]);
            grown[k] += gap;
            // Room for a finger beside a thin shaft, otherwise it cannot be lifted out.
            if (Math.Abs((k + .5) * Step - Length / 2) < fingerHalf) grown[k] = Math.Max(grown[k], fingerHalf);
        }
        var side = new List<(double X, double Y)>(Slices + 1);
        for (var k = 0; k <= Slices; k++)
        {
            var x = k * Step - Length / 2 + (k == 0 ? -gap : k == Slices ? gap : 0);
            var y = Math.Max(grown[Math.Max(0, k - 1)], grown[Math.Min(Slices - 1, k)]);
            // Straight runs need only their end points.
            if (side.Count > 1 && Math.Abs(side[^1].Y - y) < 1e-6 && Math.Abs(side[^2].Y - y) < 1e-6) side[^1] = (x, y);
            else side.Add((x, y));
        }
        var outline = new (double, double)[side.Count * 2];
        for (var i = 0; i < side.Count; i++)
        {
            outline[i] = (side[i].X, -side[i].Y);
            outline[^(i + 1)] = side[i];
        }
        return outline;
    }
}

/// <summary>How a tool hangs with its wide end up: the slot it needs and where it comes to rest.</summary>
public sealed record Hang(bool HeadAtStart, double SlotHalf, double SlotHalfThick, bool Drops, double HeadHalf, double SeatFromTop, double HeadHalfThick)
{
    /// <param name="travel">Shelf thickness plus how far the tool is lifted while it leaves the slot.</param>
    public static Hang? Find(Shape s, double gap, double travel)
    {
        const int n = Shape.Slices;
        double Area(int from) { var best = 0.0; for (var k = from; k < from + n / 3; k++) best = Math.Max(best, s.HalfWidth[k] * s.HalfThick[k]); return best; }
        var headAtStart = Area(0) >= Area(n - n / 3);
        int At(int fromTop) => headAtStart ? fromTop : n - 1 - fromTop;

        var peak = 0;
        for (var i = 1; i < n / 2; i++) if (s.HalfWidth[At(i)] > s.HalfWidth[At(peak)]) peak = i;
        var head = s.HalfWidth[At(peak)];
        var neck = peak;
        while (neck < n && s.HalfWidth[At(neck)] > head * .62) neck++;
        var window = (int)Math.Ceiling(travel / s.Step) + 1;
        if (neck + window >= n) return null;
        // Collars just below the head are wider than the shaft: hang on the narrowest stretch near them.
        var narrowest = double.MaxValue;
        for (int start = neck, last = Math.Min(neck + n / 6, n - window - 1); start <= last; start++)
        {
            var widest = 0.0;
            for (var i = start; i <= start + window; i++) widest = Math.Max(widest, s.HalfWidth[At(i)]);
            if (widest < narrowest - .05) (narrowest, neck) = (widest, start);
        }

        double half = 0, thick = 0, below = 0, headThick = 0;
        for (var i = neck; i <= neck + window; i++)
        {
            half = Math.Max(half, s.HalfWidth[At(i)]);
            thick = Math.Max(thick, s.HalfThick[At(i)]);
        }
        half += gap;
        thick += gap;
        for (var i = neck; i < n; i++) below = Math.Max(below, s.Radius[At(i)]);
        for (var i = 0; i < neck; i++) headThick = Math.Max(headThick, s.HalfThick[At(i)]);
        // A slim shaft slips whole through a round hole barely wider than its neck: insert from above.
        below += gap;
        var drops = below <= Math.Max(half * 1.3, half + .5);
        if (drops) half = below;

        // Lower it until the first slice that is wider than the opening touches the shelf.
        var seat = neck - 1;
        while (seat >= 0 && s.HalfWidth[At(seat)] <= half) seat--;
        return new(headAtStart, half, thick, drops, head, (seat + 1) * s.Step, headThick);
    }
}
