using System.Globalization;
using System.Text;
using Point = (double X, double Y);

public sealed record Item(int Id, string Model, double X, double Y, bool Turn);

public sealed record Request(
    string Product, double Gap, double Wall, double Screw, double CupDepth, double Pocket,
    double[] Drawer, double[] Bed, bool Auto, double Twist, Item[] Items);

public sealed record Check(string Level, string Id, string Text, int[] Items);

/// <summary>Where an object sits. Matrix maps GLB metres to millimetres with Z up; Path is how it comes out.</summary>
public sealed record Placement(int Id, string Model, double X, double Y, bool Turn, double[] Matrix, double[] Path, double[] Footprint, double FootprintZ);

public sealed record Design(
    string? Code, string? PrintCode, double[] Size, double[] PrintSize, double Volume, double MinSpacing,
    Check[] Checks, Placement[] Items);

public sealed class Designer(IReadOnlyDictionary<string, Shape> shapes, Request request)
{
    const double DrainRadius = 4, SeatOverlap = 1, CornerRadius = 5;

    /// <summary>Poses for the solid audit: object space to design space, plus the way out as (dx,dy,dz) legs.</summary>
    public readonly List<(int Id, Shape Shape, Affine Pose, (double X, double Y, double Z)[] Path)> Poses = [];

    readonly List<Check> _checks = [];
    readonly List<Placement> _placements = [];
    readonly List<Point[]> _outlines = [];
    readonly double _gap = request.Gap, _wall = request.Wall;
    double _minSpacing = -1;

    public Design Build()
    {
        if (!InRange()) return Finish(null, null, [0, 0, 0], [0, 0, 0], 0);
        if (request.Items.Length == 0)
        {
            Error("empty", "담을 물건을 한 개 이상 고르세요.");
            return Finish(null, null, [0, 0, 0], [0, 0, 0], 0);
        }
        if (_wall < .8) Error("wall", $"벽 {N(_wall)} mm는 0.4 mm 노즐로 두 줄을 쌓을 수 없습니다. 0.8 mm 이상으로 올리세요.");
        else if (_wall < 1.6) Warn("wall", $"벽 {N(_wall)} mm는 얇아 쉽게 휘거나 깨질 수 있습니다. 1.6 mm 이상을 권장합니다.");
        if (_gap < .15) Error("gap", $"간극 {N(_gap)} mm는 일반 FDM 공차보다 작아 물건이 끼지 않습니다. 0.15 mm 이상으로 올리세요.");
        else if (_gap < .3) Warn("gap", $"간극 {N(_gap)} mm는 빡빡합니다. 시험 출력으로 먼저 확인하세요.");
        else if (_gap > 2) Warn("gap", $"간극 {N(_gap)} mm에서는 물건이 흔들립니다.");
        return request.Product switch
        {
            "cup" => Cup(),
            "rack" => Rack(),
            "tray" => Tray(),
            _ => throw new ArgumentException($"알 수 없는 제품: {request.Product}")
        };
    }

    bool InRange()
    {
        Limit(_gap, 0, 5, "간극");
        Limit(_wall, .4, 8, "벽 두께");
        if (request.Product != "tray") Limit(request.Screw, 2, 8, "나사 지름");
        if (request.Product == "cup") Limit(request.CupDepth, 15, 150, "컵 깊이");
        if (request.Product == "tray")
        {
            Limit(request.Pocket, 20, 100, "수납 깊이", "%");
            Limit(request.Drawer[0], 60, 600, "서랍 폭");
            Limit(request.Drawer[1], 60, 600, "서랍 깊이");
            Limit(request.Drawer[2], 10, 200, "서랍 높이");
        }
        return _checks.Count == 0;

        void Limit(double value, double min, double max, string name, string unit = "mm")
        {
            if (!(value >= min && value <= max)) Error("range", $"{Join(name, "은", "는")} {N(min)}~{N(max)} {unit} 사이여야 합니다.");
        }
    }

    // ── 컵 홀더 ─────────────────────────────────────────────

    Design Cup()
    {
        double plate = _wall + 1.5, height = _wall + request.CupDepth, top = height + Tab;
        // Radii of the cutting polygon's corners; its flats touch the measured radius plus the gap.
        var radii = Array.ConvertAll(request.Items, i => (shapes[i.Model].RadiusUpTo(request.CupDepth) + _gap) / Math.Cos(Math.PI / 96));
        // A tapered cup can be wider at the lip than at the cut. Leave room for both the lip and the wall.
        var rims = Array.ConvertAll(request.Items, i => shapes[i.Model].Radius.Max());
        var widths = new double[radii.Length];
        for (var i = 0; i < widths.Length; i++)
            widths[i] = Math.Max(2 * radii[i], 2 * (rims[i] + _gap) - _wall);
        var xs = Row(widths, _wall);
        var centers = new Point[xs.Length];
        for (var i = 0; i < xs.Length; i++)
        {
            var atTab = shapes[request.Items[i].Model].RadiusUpTo(request.CupDepth + Tab);
            var setback = Math.Max(plate + Math.Max(.8 + radii[i], atTab + _gap), rims[i] + _gap);
            centers[i] = (xs[i], -setback);
        }

        double left = double.MaxValue, right = double.MinValue;
        for (var i = 0; i < xs.Length; i++)
        {
            left = Math.Min(left, xs[i] - radii[i] - _wall);
            right = Math.Max(right, xs[i] + radii[i] + _wall);
        }
        var body = CupBody(centers, radii, left, right, plate);
        var depth = -Layout.Bounds(body).Y0;
        double width = right - left;

        var code = new StringBuilder($"units(\"mm\")\nbody = extrude2d({List(body)},0,{N(top)})");
        code.Append($"\n | cut(box({N(width + 20)},300,{N(Tab + 1)},at=({N((left + right) / 2)},{N(-plate - 150)},{N(height + (Tab + 1) / 2)})))");
        var volume = Layout.Area(body) * height + width * plate * Tab;
        // Deep collars and small drains in the same revolved cutter cause grazing seams in long rows.
        // Cut the two levels separately, extending each cylinder a millimetre past the exposed faces.
        var boreHeight = request.CupDepth + 1;
        var cutters = centers.Select((p, i) =>
            $"cyl({N(radii[i])},{N(boreHeight)},segs=96) | rot(0,0,{N(request.Twist)}) | move({N(p.X)},{N(p.Y)},{N(_wall + boreHeight / 2)})");
        var drains = centers.Select(p => $"({N(p.X)},{N(p.Y)},{N(_wall / 2)})");
        code.Append($"\n | cut([{string.Join(',', cutters)}])");
        code.Append($"\n | cut(cyl({N(DrainRadius)},{N(_wall + 2)},segs=32),at=[{string.Join(',', drains)}])");
        for (var i = 0; i < xs.Length; i++)
        {
            var r = radii[i];
            volume -= Disc(r, 96) * request.CupDepth + Disc(DrainRadius, 32) * _wall;

            var item = request.Items[i];
            var shape = shapes[item.Model];
            Affine pose = new(0, 1, 0, xs[i], 0, 0, 1, centers[i].Y - shape.Thick / 2, 1, 0, 0, _wall);
            Add(item, xs[i], centers[i].Y, false, shape, pose, [(0, 0, request.CupDepth + 20)],
                Layout.Place(Layout.Circle(radii[i]), xs[i], centers[i].Y, false), height);
            if (request.CupDepth >= shape.Length)
                Error("buried", $"{shape.Name} 높이는 {N(shape.Length, 1)} mm입니다. 꺼낼 수 있도록 컵 깊이를 줄이세요.", item.Id);
            else if (request.CupDepth < shape.Length * .3)
                Warn("shallow", $"{Name(item.Model)} 높이 {N(shape.Length, 1)} mm 중 {N(request.CupDepth)} mm만 잡아 넘어질 수 있습니다.", item.Id);
        }
        volume -= Screws(code, left, right, plate, height + Tab / 2) + Corners(code, left, right, top, plate, true);
        Spacing(_wall);
        if (!request.Auto)
        {
            for (var i = 0; i < centers.Length; i++)
                for (var j = i + 1; j < centers.Length; j++)
                {
                    double dx = xs[i] - xs[j], dy = centers[i].Y - centers[j].Y;
                    var clearance = rims[i] + rims[j];
                    if (clearance > radii[i] + radii[j] + _wall && dx * dx + dy * dy < clearance * clearance)
                        Error("collision", "홀더 위에서 컵의 가장 넓은 부분이 겹칩니다. 더 띄워 주세요.", request.Items[i].Id, request.Items[j].Id);
                }
        }
        double[] size = [width, depth, top];
        Printable(size);
        return Finish(code.ToString(), $" | move({N(-left)},{N(depth)},0)", size, size, volume);
    }

    /// <summary>The body in plan view: a rounded front around every cup, joined to a straight back.</summary>
    Point[] CupBody(Point[] centers, double[] radii, double left, double right, double plate)
    {
        var xs = new SortedSet<double> { left, right };
        // Sculta lists allow 512 points. Reserve room for the straight sides and the back.
        const int segments = 48;
        for (var i = 0; i < centers.Length; i++)
            for (var k = 0; k <= segments; k++) xs.Add(Math.Round(centers[i].X - (radii[i] + _wall) * Math.Cos(Math.PI * k / segments), 4));
        // Stations of neighbouring cups can nearly coincide; hair-thin facets would break the solid.
        var stations = new List<double> { left };
        foreach (var x in xs)
            if (x - stations[^1] > .05 && right - x > .05) stations.Add(x);
        stations.Add(right);
        var body = new List<Point> { (right, 0), (left, 0) };
        for (var s = 0; s < stations.Count; s++)
        {
            var x = stations[s];
            // A lone cup ends in a straight side: keep both ends of the jump.
            double before = s > 0 ? Front((stations[s - 1] + x) / 2, x) : 0, after = s < stations.Count - 1 ? Front((stations[s + 1] + x) / 2, x) : 0;
            if (s > 0) body.Add((x, -before));
            if (s < stations.Count - 1 && (s == 0 || Math.Abs(before - after) > .01)) body.Add((x, -after));
        }
        return [.. body];

        double Front(double probe, double x)
        {
            var front = plate + 2;
            for (var i = 0; i < centers.Length; i++)
            {
                var r = radii[i] + _wall;
                if (Math.Abs(probe - centers[i].X) >= r) continue;
                var dx = x - centers[i].X;
                front = Math.Max(front, -centers[i].Y + Math.Sqrt(Math.Max(0, r * r - dx * dx)));
            }
            return front;
        }
    }

    // ── 공구 거치대 ──────────────────────────────────────────

    Design Rack()
    {
        double plate = _wall + 1.5, shelf = _wall + 2, lip = 4;
        var hangs = new Hang[request.Items.Length];
        for (var i = 0; i < hangs.Length; i++)
        {
            var item = request.Items[i];
            var hang = Hang.Find(shapes[item.Model], _gap, shelf + lip + 1);
            if (hang is null)
            {
                Error("seat", $"{Name(item.Model)}에는 선반에 걸 수 있는 잘록한 부분이 없습니다.", item.Id);
                return Finish(null, null, [0, 0, 0], [0, 0, 0], 0);
            }
            hangs[i] = hang;
            // The tool can slide sideways by the gap, which takes that much support away from one side.
            var overlap = hang.HeadHalf - hang.SlotHalf - _gap;
            if (overlap < SeatOverlap)
                Error("seat", $"{Name(item.Model)}: 옆으로 쏠리면 한쪽이 {(overlap <= 0 ? "선반에 걸리지 않아" : $"{N(overlap, 2)} mm만 걸려")} 빠질 수 있습니다. 간극을 줄이세요.", item.Id);
        }
        var xs = Row(Array.ConvertAll(hangs, h => (h.HeadHalf + _gap) * 2), Math.Max(8, _wall));
        double left = double.MaxValue, right = double.MinValue, headDepth = 0;
        for (var i = 0; i < xs.Length; i++)
        {
            left = Math.Min(left, xs[i] - hangs[i].HeadHalf - _gap - 4 - _wall);
            right = Math.Max(right, xs[i] + hangs[i].HeadHalf + _gap + 4 + _wall);
            headDepth = Math.Max(headDepth, hangs[i].HeadHalfThick * 2);
        }
        double depth = plate + headDepth + 2 * _gap + lip + _wall, width = right - left;
        double reach = (depth - plate) * .62, brace = Math.Min(45, Math.Max(18, reach * .8)), bottom = shelf + brace + 7;

        Point[] profile = [
            (0, -bottom), (0, Tab), (-plate, Tab), (-plate, 0), (-(depth - _wall - lip), 0), (-(depth - _wall), lip),
            (-depth, lip), (-depth, -shelf), (-plate, -shelf), (-plate, -bottom)];
        var code = new StringBuilder($"units(\"mm\")\nbody = extrude2d({List(profile)},{N(left)},{N(right)},plane=\"yz\")");
        var volume = Layout.Area(profile) * width;

        // Braces at both ends and halfway between neighbouring tools.
        var braces = new List<double> { left + 3 + _wall / 2, right - 3 - _wall / 2 };
        var order = Enumerable.Range(0, xs.Length).OrderBy(i => xs[i]).ToArray();
        for (var i = 1; i < order.Length; i++)
        {
            int a = order[i - 1], b = order[i];
            braces.Add((xs[a] + hangs[a].HeadHalf + xs[b] - hangs[b].HeadHalf) / 2);
        }
        Point[] rib = [(-plate + 1, -shelf + 1), (-plate - reach, -shelf + 1), (-plate - reach, -shelf), (-plate, -shelf - brace), (-plate + 1, -shelf - brace)];
        code.Append($"\n | add(extrude2d({List(rib)},{N(-_wall / 2)},{N(_wall / 2)},plane=\"yz\"),at=[{string.Join(',', braces.Select(x => $"({N(x)},0,0)"))}])");
        volume += braces.Count * reach * brace / 2 * _wall;

        for (var i = 0; i < xs.Length; i++)
        {
            var item = request.Items[i];
            var shape = shapes[item.Model];
            var h = hangs[i];
            var y = -(depth - _wall - lip - _gap - h.HeadHalfThick);
            if (h.Drops)
            {
                var r = h.SlotHalf / Math.Cos(Math.PI / 96);
                code.Append($"\n | cut(cyl({N(r)},{N(shelf + 2)},segs=96,at=({N(xs[i])},{N(y)},{N(-shelf / 2)})))");
                volume -= Disc(r, 96) * shelf;
            }
            else
            {
                double back = y + h.SlotHalfThick, front = -depth - 5, z0 = -shelf - 1, z1 = lip + 1;
                code.Append($"\n | cut(box({N(h.SlotHalf * 2)},{N(back - front)},{N(z1 - z0)},at=({N(xs[i])},{N((back + front) / 2)},{N((z0 + z1) / 2)})))");
                volume -= h.SlotHalf * 2 * ((back + depth) * shelf + lip * (_wall + lip / 2));
            }
            var pose = h.HeadAtStart
                ? new Affine(0, 1, 0, xs[i], 0, 0, -1, y + shape.Thick / 2, -1, 0, 0, h.SeatFromTop)
                : new Affine(0, 1, 0, xs[i], 0, 0, 1, y - shape.Thick / 2, 1, 0, 0, h.SeatFromTop - shape.Length);
            Add(item, xs[i], y, false, shape, pose,
                h.Drops ? [(0, 0, shape.Length + 10)] : [(0, 0, lip + 1), (0, -(depth + y) - h.HeadHalfThick - 30, 0)],
                Layout.Place(Layout.Rect(h.HeadHalf + _gap, h.HeadHalfThick + _gap), xs[i], y, false), .3);
        }
        volume -= Screws(code, left, right, plate, Tab / 2) + Corners(code, left, right, Tab, plate, true) + Corners(code, left, right, -bottom, plate, false);
        Spacing(1);
        double[] size = [width, depth, bottom + Tab], print = [width, bottom + Tab, depth];
        Printable(print);
        // Lying on its back, the shelf, braces and 45° lip all grow without support.
        return Finish(code.ToString(), $" | rot(-90,0,0) | move({N(-left)},{N(bottom)},0)", size, print, volume);
    }

    // ── 서랍 정리함 ──────────────────────────────────────────

    Design Tray()
    {
        var items = request.Items;
        var outlines = Array.ConvertAll(items, i => shapes[i.Model].Outline(_gap));
        if (request.Auto)
        {
            var sizes = Array.ConvertAll(outlines, o => { var b = Layout.Bounds(o); return (b.X1 - b.X0, b.Y1 - b.Y0); });
            var spots = Layout.Pack(sizes, _wall, (request.Drawer[0], request.Drawer[1]), (request.Bed[0], request.Bed[1]));
            items = [.. items.Select((item, i) => item with { X = spots[i].X, Y = spots[i].Y, Turn = spots[i].Turn })];
        }
        var pockets = new Point[items.Length][];
        double deepest = 0, tallest = 0;
        for (var i = 0; i < items.Length; i++)
        {
            pockets[i] = Layout.Place(outlines[i], items[i].X, items[i].Y, items[i].Turn);
            deepest = Math.Max(deepest, Depth(items[i]));
        }
        var b = Layout.Bounds(pockets.SelectMany(p => p));
        double left = b.X0 - _wall, right = b.X1 + _wall, near = b.Y0 - _wall, far = b.Y1 + _wall;
        double width = right - left, depth = far - near, height = _wall + deepest;

        // The corner radius equals the wall, so a pocket in the corner keeps the full wall around it.
        var outer = RoundedRect(left, near, right, far, _wall);
        var code = new StringBuilder($"units(\"mm\")\nbody = extrude2d({List(outer)},0,{N(height)})");
        var volume = Layout.Area(outer) * height;
        for (var i = 0; i < items.Length; i++)
        {
            var shape = shapes[items[i].Model];
            double floor = height - Depth(items[i]), x = items[i].X, y = items[i].Y;
            code.Append($"\n | cut(extrude2d({List(pockets[i])},{N(floor)},{N(height + 1)}))");
            volume -= Layout.Area(pockets[i]) * (height - floor);
            tallest = Math.Max(tallest, floor + shape.Thick);
            var half = shape.Length / 2;
            var pose = items[i].Turn
                ? new Affine(0, -1, 0, x, 1, 0, 0, y - half, 0, 0, 1, floor)
                : new Affine(1, 0, 0, x - half, 0, 1, 0, y, 0, 0, 1, floor);
            Add(items[i], x, y, items[i].Turn, shape, pose, [(0, 0, height - floor + 20)], pockets[i], height);
        }
        Spacing(_wall);
        if (width > request.Drawer[0] || depth > request.Drawer[1])
            Error("drawer", $"정리함 {N(width, 1)} × {N(depth, 1)} mm가 서랍 안치수 {N(request.Drawer[0])} × {N(request.Drawer[1])} mm보다 큽니다.");
        if (tallest > request.Drawer[2])
            Error("height", $"물건 윗면이 {N(tallest, 1)} mm로 서랍 높이 {N(request.Drawer[2])} mm를 넘어 서랍이 닫히지 않습니다.");
        double[] size = [width, depth, height];
        Printable(size);
        return Finish(code.ToString(), $" | move({N(-left)},{N(-near)},0)", size, size, volume);

        double Depth(Item item) => shapes[item.Model].Thick * request.Pocket / 100;
    }

    static Point[] RoundedRect(double x0, double y0, double x1, double y1, double r)
    {
        var points = new List<Point>();
        Point[] centers = [(x1 - r, y1 - r), (x0 + r, y1 - r), (x0 + r, y0 + r), (x1 - r, y0 + r)];
        for (var c = 0; c < 4; c++)
            for (var k = 0; k <= 8; k++)
            {
                var angle = Math.PI / 2 * (c + k / 8.0);
                points.Add((centers[c].X + r * Math.Cos(angle), centers[c].Y + r * Math.Sin(angle)));
            }
        return [.. points];
    }

    // ── 공통 ────────────────────────────────────────────────

    /// <summary>Height of the strip that carries the screws, above everything that sits in front of them.</summary>
    double Tab => request.Screw * 2 + 12;

    double[] Row(double[] widths, double space)
    {
        if (!request.Auto) return Array.ConvertAll(request.Items, i => i.X);
        var x = -(widths.Sum() + space * (widths.Length - 1)) / 2;
        return Array.ConvertAll(widths, w => { x += w + space; return x - space - w / 2; });
    }

    /// <summary>Countersunk wall screws; returns the removed volume.</summary>
    double Screws(StringBuilder code, double left, double right, double plate, double z)
    {
        double hole = (request.Screw + .4) / 2, head = request.Screw, sink = head - hole, inset = request.Screw + 7;
        if (plate - sink < 1) Error("screw", $"M{N(request.Screw)} 접시머리 아래에 {N(plate - sink, 2)} mm만 남습니다. 벽을 두껍게 하거나 작은 나사를 고르세요.");
        var xs = right - left > 180 ? new[] { left + inset, (left + right) / 2, right - inset } : [left + inset, right - inset];
        var deep = plate - sink;
        code.Append($"\n | cut(revolve([(0,-1),({N(hole)},-1),({N(hole)},{N(deep)}),({N(head)},{N(plate)}),({N(head)},{N(plate + 1)}),(0,{N(plate + 1)})],segs=48) | rot(90,0,0),at=[{string.Join(',', xs.Select(x => $"({N(x)},0,{N(z)})"))}])");
        return xs.Length * (Disc(hole, 48) * deep + Disc(1, 48) * sink * (hole * hole + hole * head + head * head) / 3);
    }

    /// <summary>Rounds both corners of the back plate at one height; returns the removed volume.</summary>
    static double Corners(StringBuilder code, double left, double right, double z, double plate, bool top)
    {
        const double r = CornerRadius;
        var removed = 0.0;
        double up = top ? 1 : -1;
        foreach (var (x, side) in new[] { (left, -1.0), (right, 1.0) })
        {
            var points = new List<Point>();
            for (var k = 0; k <= 10; k++)
            {
                var a = Math.PI / 2 * k / 10;
                points.Add((x - side * r * (1 - Math.Sin(a)), z - up * r * (1 - Math.Cos(a))));
            }
            points.AddRange([(x + side, z - up * r), (x + side, z + up), (x - side * r, z + up)]);
            code.Append($"\n | cut(extrude2d({List([.. points])},{N(-plate - 1)},1,plane=\"xz\"))");
            removed += (Layout.Area([.. points]) - (2 * r + 1)) * plate;
        }
        return removed;
    }

    static double Disc(double r, int segments) => segments / 2.0 * Math.Sin(2 * Math.PI / segments) * r * r;

    void Add(Item item, double x, double y, bool turn, Shape shape, Affine pose, (double X, double Y, double Z)[] path, Point[] footprint, double z)
    {
        Poses.Add((item.Id, shape, pose, path));
        _outlines.Add(footprint);
        _placements.Add(new(item.Id, item.Model, x, y, turn, pose.After(shape.FromModel).ToColumns(),
            [.. path.SelectMany(p => new[] { p.X, p.Y, p.Z })], [.. footprint.SelectMany(p => new[] { p.X, p.Y })], z));
    }

    /// <summary>Checks every pair of openings for the material that must remain between them.</summary>
    void Spacing(double required)
    {
        var bounds = _outlines.Select(Layout.Bounds).ToArray();
        for (var i = 0; i < _outlines.Count; i++)
            for (var j = i + 1; j < _outlines.Count; j++)
            {
                // Skip distant pairs only if they can neither collide nor improve the minimum.
                var p = bounds[i];
                var q = bounds[j];
                var cutoff = _minSpacing < 0 ? double.MaxValue : Math.Max(required, _minSpacing);
                if (p.X0 - q.X1 >= cutoff || q.X0 - p.X1 >= cutoff || p.Y0 - q.Y1 >= cutoff || q.Y0 - p.Y1 >= cutoff) continue;
                var gap = Layout.Gap(_outlines[i], _outlines[j]);
                _minSpacing = _minSpacing < 0 ? gap : Math.Min(_minSpacing, gap);
                if (gap >= required - .005) continue;
                string a = Name(_placements[i].Model), b = Name(_placements[j].Model);
                Error("collision", gap == 0 ? $"{Join(a, "과", "와")} {b} 자리가 겹칩니다." : $"{Join(a, "과", "와")} {b} 사이가 {N(gap, 2)} mm입니다. {N(required)} mm 이상 띄우세요.",
                    _placements[i].Id, _placements[j].Id);
            }
    }

    void Printable(double[] size)
    {
        var bed = request.Bed;
        var fits = (size[0] <= bed[0] && size[1] <= bed[1]) || (size[1] <= bed[0] && size[0] <= bed[1]);
        if (!fits) Error("bed", $"출력 크기 {N(size[0], 1)} × {N(size[1], 1)} mm가 출력판 {N(bed[0])} × {N(bed[1])} mm를 벗어납니다.");
        if (size[2] > bed[2]) Error("bed", $"출력 높이 {N(size[2], 1)} mm가 프린터 한계 {N(bed[2])} mm를 넘습니다.");
    }

    Design Finish(string? code, string? printPose, double[] size, double[] printSize, double volume) =>
        new(code, code + printPose, size, printSize, volume, _minSpacing, [.. _checks], [.. _placements]);

    void Error(string id, string text, params int[] items) => _checks.Add(new("error", id, text, items));
    void Warn(string id, string text, params int[] items) => _checks.Add(new("warn", id, text, items));

    /// <summary>Picks the particle that fits a Korean word's final consonant.</summary>
    static string Join(string word, string closed, string open) => word + ((word[^1] - '가') % 28 > 0 ? closed : open);

    string Name(string model) => shapes[model].Name;

    static string N(double value, int digits = 4) => Math.Round(value, digits).ToString("0.####", CultureInfo.InvariantCulture);
    static string List(Point[] points) => $"[{string.Join(',', points.Select(p => $"({N(p.X)},{N(p.Y)})"))}]";
}
