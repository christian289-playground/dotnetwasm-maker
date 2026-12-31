using System.Runtime.InteropServices.JavaScript;
using System.Text.Json;
using System.Text.Json.Serialization;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Design))]
[JsonSerializable(typeof(FitReport))]
[JsonSerializable(typeof(FileReport))]
internal sealed partial class Json : JsonSerializerContext;

public static partial class Maker
{
    static readonly Dictionary<string, Shape> Shapes = [];
    static Designer? _designer;

    /// <summary>Measures a GLB once; returns its length, width and thickness in millimetres.</summary>
    [JSExport]
    public static double[] Measure(string model, string name, double[] metres, int[] triangles)
    {
        var shape = new Shape(name, metres, triangles);
        Shapes[model] = shape;
        return [shape.Length, shape.Width, shape.Thick];
    }

    [JSExport]
    public static string Design(string request)
    {
        _designer = new(Shapes, JsonSerializer.Deserialize(request, Json.Default.Request)!);
        return JsonSerializer.Serialize(_designer.Build(), Json.Default.Design);
    }

    /// <summary>Tests the generated solid against the objects of the latest design.</summary>
    [JSExport]
    public static string Fit(double[] triangles) =>
        JsonSerializer.Serialize(Audit.Insert(new(triangles), _designer!.Poses), Json.Default.FitReport);

    /// <summary>
    /// Filament for a solid of this volume and surface: three 0.4 mm perimeters on every face, sparse infill inside.
    /// Returns grams and metres of 1.75 mm filament.
    /// </summary>
    [JSExport]
    public static double[] Filament(double volume, double surface, double density, double infill)
    {
        var skin = Math.Min(volume, surface * 1.2);
        var plastic = skin + (volume - skin) * infill / 100;
        return [plastic * density / 1000, plastic / (Math.PI * .875 * .875) / 1000];
    }

    [JSExport]
    public static string ReadFile(string format, byte[] file) =>
        JsonSerializer.Serialize(format == "stl" ? FileReport.ReadStl(file) : FileReport.Read3mf(file), Json.Default.FileReport);
}
