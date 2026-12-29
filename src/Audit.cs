using System.Globalization;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Xml;

/// <summary>Tests real object points against the solid Sculta produced, at rest and along the way out.</summary>
public sealed class Solid
{
    const int Cells = 72;
    readonly double[] _p;
    readonly List<int>[] _grid = new List<int>[Cells * Cells];
    readonly double _x0 = double.MaxValue, _y0 = double.MaxValue, _z0 = double.MaxValue, _x1 = double.MinValue, _y1 = double.MinValue, _z1 = double.MinValue;

    /// <param name="triangles">Nine millimetre coordinates per triangle, Z up.</param>
    public Solid(double[] triangles)
    {
        _p = triangles;
        for (var i = 0; i < _p.Length; i += 3)
        {
            (_x0, _x1) = (Math.Min(_x0, _p[i]), Math.Max(_x1, _p[i]));
            (_y0, _y1) = (Math.Min(_y0, _p[i + 1]), Math.Max(_y1, _p[i + 1]));
            (_z0, _z1) = (Math.Min(_z0, _p[i + 2]), Math.Max(_z1, _p[i + 2]));
        }
        for (var i = 0; i < _p.Length; i += 9)
        {
            // Vertical faces never cross a vertical ray.
            if (Math.Abs(Cross(i)) < 1e-9) continue;
            int cx0 = Cell(Min(i), _x0, _x1), cx1 = Cell(Max(i), _x0, _x1), cy0 = Cell(Min(i + 1), _y0, _y1), cy1 = Cell(Max(i + 1), _y0, _y1);
            for (var y = cy0; y <= cy1; y++)
                for (var x = cx0; x <= cx1; x++) (_grid[y * Cells + x] ??= []).Add(i);
        }
    }

    double Min(int i) => Math.Min(_p[i], Math.Min(_p[i + 3], _p[i + 6]));
    double Max(int i) => Math.Max(_p[i], Math.Max(_p[i + 3], _p[i + 6]));
    double Cross(int i) => (_p[i + 3] - _p[i]) * (_p[i + 7] - _p[i + 1]) - (_p[i + 6] - _p[i]) * (_p[i + 4] - _p[i + 1]);
    static int Cell(double v, double min, double max) => Math.Clamp((int)((v - min) / (max - min) * Cells), 0, Cells - 1);

    /// <summary>Counts surfaces above the point: an odd number means it is inside the plastic.</summary>
    public bool Contains(double x, double y, double z)
    {
        if (x <= _x0 || x >= _x1 || y <= _y0 || y >= _y1 || z <= _z0 || z >= _z1) return false;
        if (_grid[Cell(y, _y0, _y1) * Cells + Cell(x, _x0, _x1)] is not { } cell) return false;
        var inside = false;
        foreach (var i in cell)
        {
            var area = Cross(i);
            double u = ((x - _p[i]) * (_p[i + 7] - _p[i + 1]) - (_p[i + 6] - _p[i]) * (y - _p[i + 1])) / area;
            double v = ((_p[i + 3] - _p[i]) * (y - _p[i + 1]) - (x - _p[i]) * (_p[i + 4] - _p[i + 1])) / area;
            if (u < 0 || v < 0 || u + v > 1) continue;
            if (_p[i + 2] + u * (_p[i + 5] - _p[i + 2]) + v * (_p[i + 8] - _p[i + 2]) > z) inside = !inside;
        }
        return inside;
    }
}

public sealed record Fit(int Id, int Resting, int Moving);
public sealed record FitReport(int Points, int Poses, Fit[] Items);

public static class Audit
{
    const int StepsPerLeg = 6;

    public static FitReport Insert(Solid solid, IReadOnlyList<(int Id, Shape Shape, Affine Pose, (double X, double Y, double Z)[] Path)> poses)
    {
        int points = 0, tested = 0;
        var fits = new Fit[poses.Count];
        for (var n = 0; n < fits.Length; n++)
        {
            var (id, shape, pose, path) = poses[n];
            points += shape.Samples.Length / 3;
            // Resting contact is not a clash, so start a hair above the seat.
            (double X, double Y, double Z) at = (0, 0, .05);
            int resting = Hits(at), moving = 0;
            tested++;
            foreach (var leg in path)
            {
                for (var k = 1; k <= StepsPerLeg; k++, tested++)
                {
                    var f = (double)k / StepsPerLeg;
                    moving = Math.Max(moving, Hits((at.X + leg.X * f, at.Y + leg.Y * f, at.Z + leg.Z * f)));
                }
                at = (at.X + leg.X, at.Y + leg.Y, at.Z + leg.Z);
            }
            fits[n] = new(id, resting, moving);

            int Hits((double X, double Y, double Z) by)
            {
                var hits = 0;
                var s = shape.Samples;
                for (var i = 0; i < s.Length; i += 3)
                {
                    var (x, y, z) = pose.Apply(s[i], s[i + 1], s[i + 2]);
                    // The tiny sideways offset keeps rays off shared triangle edges.
                    if (solid.Contains(x + by.X + 1.3e-4, y + by.Y + 0.7e-4, z + by.Z)) hits++;
                }
                return hits;
            }
        }
        return new(points, tested, fits);
    }
}

/// <summary>What a slicer will read back from an exported file.</summary>
public sealed record FileReport(string Format, string Unit, int Triangles, int OpenEdges, double[] Size, double Volume)
{
    public static FileReport ReadStl(byte[] file)
    {
        if (file.Length < 84) throw new InvalidDataException("STL이 너무 짧습니다.");
        var count = (int)BitConverter.ToUInt32(file, 80);
        if (file.Length != 84L + count * 50L) throw new InvalidDataException("STL 삼각형 수와 파일 크기가 다릅니다.");
        var vertices = new List<(float, float, float)>();
        var index = new Dictionary<(float, float, float), int>();
        var triangles = new int[count * 3];
        for (var t = 0; t < count; t++)
        {
            var corners = MemoryMarshal.Cast<byte, float>(file.AsSpan(84 + t * 50 + 12, 36));
            for (var c = 0; c < 3; c++)
            {
                // STL repeats every corner; join them by position to check that the surface is closed.
                var v = (corners[c * 3], corners[c * 3 + 1], corners[c * 3 + 2]);
                if (!index.TryGetValue(v, out var id))
                {
                    index[v] = id = vertices.Count;
                    vertices.Add(v);
                }
                triangles[t * 3 + c] = id;
            }
        }
        return Measure("STL", "mm (단위 표기 없음)", [.. vertices.Select(v => ((double)v.Item1, (double)v.Item2, (double)v.Item3))], triangles);
    }

    public static FileReport Read3mf(byte[] file)
    {
        using var zip = new ZipArchive(new MemoryStream(file));
        var entry = zip.Entries.FirstOrDefault(e => e.FullName.EndsWith(".model", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("3MF 안에 모형이 없습니다.");
        using var xml = XmlReader.Create(entry.Open());
        var unit = "millimeter";
        var vertices = new List<(double, double, double)>();
        var triangles = new List<int>();
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element) continue;
            if (xml.LocalName == "model") unit = xml.GetAttribute("unit") ?? unit;
            else if (xml.LocalName == "vertex") vertices.Add((Number("x"), Number("y"), Number("z")));
            else if (xml.LocalName == "triangle") triangles.AddRange([(int)Number("v1"), (int)Number("v2"), (int)Number("v3")]);
        }
        return Measure("3MF", unit, [.. vertices], [.. triangles]);

        double Number(string name) => double.Parse(xml.GetAttribute(name)!, CultureInfo.InvariantCulture);
    }

    static FileReport Measure(string format, string unit, (double X, double Y, double Z)[] v, int[] triangles)
    {
        if (v.Length == 0) throw new InvalidDataException("파일에 형상이 없습니다.");
        var edges = new Dictionary<long, int>();
        var volume = 0.0;
        for (var i = 0; i < triangles.Length; i += 3)
        {
            var (a, b, c) = (v[triangles[i]], v[triangles[i + 1]], v[triangles[i + 2]]);
            volume += (a.X * (b.Y * c.Z - b.Z * c.Y) + a.Y * (b.Z * c.X - b.X * c.Z) + a.Z * (b.X * c.Y - b.Y * c.X)) / 6;
            for (var e = 0; e < 3; e++)
            {
                // Each edge must be walked once in each direction.
                int from = triangles[i + e], to = triangles[i + (e + 1) % 3];
                var key = (long)Math.Min(from, to) << 32 | (uint)Math.Max(from, to);
                edges[key] = edges.GetValueOrDefault(key) + (from < to ? 1 : -1);
            }
        }
        return new(format, unit, triangles.Length / 3, edges.Values.Count(n => n != 0), [
            v.Max(p => p.X) - v.Min(p => p.X), v.Max(p => p.Y) - v.Min(p => p.Y), v.Max(p => p.Z) - v.Min(p => p.Z)], volume);
    }
}
