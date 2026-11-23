using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.RegularExpressions;
using DotMake.CommandLine;
using SimpleStructuredBinaryFormat;
using Tmpx.Common;

namespace Tmpx.Generator;

[CliCommand(
    Name = "sprites",
    Description = "Generates a TMPX sprite font from the SVG sprites that extract_tmp_sprites.py writes.",
    Parent = typeof(GenerateCommand),
    ShortFormAutoGenerate = CliNameAutoGenerate.None)]
public partial class GenerateSpritesCommand
{
    [CliOption(
        Description = "The path to the manifest.json that lists the sprites.",
        Name = "input",
        Alias = "i",
        Required = true)]
    public required string InputPath { get; set; }

    [CliOption(
        Description = "The path to the output TMPX font file.",
        Name = "output",
        Alias = "o",
        Required = true)]
    public required string OutputPath { get; set; }

    [CliOption(
        Description = "Family name of the generated font.",
        Name = "family-name",
        Alias = "fn",
        Required = false)]
    public string FamilyName { get; set; } = "Sprites";

    [CliOption(
        Description = "The sprite asset that '<sprite=3>' and '<sprite name=\"x\">' look in when a tag names no asset. Defaults to the first one.",
        Name = "default-asset",
        Alias = "da",
        Required = false)]
    public string? DefaultAsset { get; set; }

    [CliOption(
        Description = "Amount of horizontal and vertical bands to split each shape into.",
        Name = "bands",
        Alias = "b",
        Required = false)]
    public int Bands { get; set; } = 16;

    [CliOption(
        Description = "Write the file without compression (for platforms without Brotli).",
        Name = "raw",
        Required = false)]
    public bool Raw { get; set; }

    private record Manifest(List<ManifestAsset> Assets);

    private record ManifestAsset(string Name, List<ManifestSprite> Sprites);

    private record ManifestSprite(
        string Name,
        int Index,
        string File,
        float CellWidth,
        float CellHeight,
        float Width,
        float Height,
        float BearingX,
        float BearingY,
        float Advance,
        float Scale);

    private record Layer(Color Color, List<List<Vector2>> Contours);

    public void Run()
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(
            File.ReadAllText(InputPath),
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("The manifest is empty.");
        var directory = Path.GetDirectoryName(Path.GetFullPath(InputPath))!;

        var defaultAsset = DefaultAsset ?? manifest.Assets[0].Name;
        if (manifest.Assets.All(x => !string.Equals(x.Name, defaultAsset, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"The default asset '{defaultAsset}' is not in the manifest.");

        var packer = new GlyphPacker();
        var spriteMap = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase);

        foreach (var asset in manifest.Assets)
        {
            var isDefault = string.Equals(asset.Name, defaultAsset, StringComparison.OrdinalIgnoreCase);
            foreach (var entry in asset.Sprites)
            {
                var sprite = BuildSprite(entry, Path.Combine(directory, entry.File), packer);

                spriteMap[SpriteKeys.ByName(asset.Name, entry.Name)] = sprite;
                spriteMap[SpriteKeys.ByIndex(asset.Name, entry.Index)] = sprite;
                if (isDefault)
                {
                    spriteMap[SpriteKeys.ByName(null, entry.Name)] = sprite;
                    spriteMap[SpriteKeys.ByIndex(null, entry.Index)] = sprite;
                }
            }
        }

        var font = new Font
        {
            FamilyName = FamilyName,
            StyleName = "Regular",
            Metrics = new FontMetrics { Ascender = 1f, Descender = 0f, LineHeight = 1f },
            SpriteMap = spriteMap,
            Curves = packer.Curves.ToArray(),
            CurveIndices = packer.CurveIndices.ToArray(),
            BandEntries = packer.BandEntries.ToArray(),
            ShapeEntries = packer.ShapeEntries.ToArray()
        };

        using var stream = File.Create(OutputPath);
        SsbfDocument.Save(stream, TmpxWriter.Write(font), !Raw, true);

        Console.WriteLine(
            $"Wrote {manifest.Assets.Sum(x => x.Sprites.Count)} sprites " +
            $"({font.ShapeEntries.Length} shapes, {font.Curves.Length} curves) to {OutputPath}");
    }

    private Sprite BuildSprite(ManifestSprite entry, string svgPath, GlyphPacker packer)
    {
        // TextMeshPro scales a sprite so that its height is the font's ascender times the sprite's scale, and the sprite's cell is placed
        // by its bearings, with y counted from the baseline. The unit is therefore one ascender.
        var unit = entry.Scale / entry.Height;
        var pixelX = entry.Width / entry.CellWidth;
        var pixelY = entry.Height / entry.CellHeight;

        Vector2 ToSprite(Vector2 p)
            => new((entry.BearingX + p.X * pixelX) * unit, (entry.BearingY - p.Y * pixelY) * unit);

        var tolerance = 0.1f * unit; // a tenth of a pixel of the atlas cell

        var sprite = new Sprite
        {
            AdvanceWidth = entry.Advance * unit,
            Ascender = entry.BearingY * unit,
            Descender = (entry.BearingY - entry.Height) * unit
        };

        foreach (var layer in ReadLayers(File.ReadAllText(svgPath)))
        {
            var curves = new List<QuadraticCurve>();
            foreach (var contour in layer.Contours)
                AddContour(contour, ToSprite, tolerance, curves);

            if (curves.Count == 0)
                continue;

            var min = new Vector2(float.PositiveInfinity);
            var max = new Vector2(float.NegativeInfinity);
            foreach (var curve in curves)
            {
                min = Vector2.Min(min, Vector2.Min(curve.P0, Vector2.Min(curve.P1, curve.P2)));
                max = Vector2.Max(max, Vector2.Max(curve.P0, Vector2.Max(curve.P1, curve.P2)));
            }

            BandAccelerator.Process(curves, min, max, Bands, out var indices, out var horizontal, out var vertical);
            var shape = packer.AddGlyph(curves, indices, horizontal, vertical, 0f, min, max, layer.Color);
            sprite.ShapeEntryIndices.Add(shape.ShapeEntryIndex);
        }

        if (sprite.ShapeEntryIndices.Count == 0)
            Console.WriteLine($"Warning: sprite '{entry.Name}' has no shapes");

        return sprite;
    }

    private static List<Layer> ReadLayers(string svg)
    {
        var layers = new List<Layer>();
        foreach (Match path in PathRegex().Matches(svg))
        {
            var fill = path.Groups["fill"].Value;
            var color = new Color(
                byte.Parse(fill[..2], NumberStyles.HexNumber),
                byte.Parse(fill[2..4], NumberStyles.HexNumber),
                byte.Parse(fill[4..6], NumberStyles.HexNumber),
                255);
            layers.Add(new Layer(color, ReadPathData(path.Groups["d"].Value)));
        }

        return layers;
    }

    /// <summary>Reads path data made of absolute M, L, C and Z, as the extractor writes it. A contour comes back as its start point
    /// followed by three points for each segment, a line's two control points being a third and two thirds along it
    /// (see <see cref="AddContour"/>).</summary>
    private static List<List<Vector2>> ReadPathData(string d)
    {
        var contours = new List<List<Vector2>>();
        var tokens = TokenRegex().Matches(d).Select(x => x.Value).ToArray();

        List<Vector2>? current = null;
        var i = 0;
        float Number() => float.Parse(tokens[i++], CultureInfo.InvariantCulture);
        Vector2 Point() => new(Number(), Number());

        while (i < tokens.Length)
        {
            var command = tokens[i++][0];
            switch (command)
            {
                case 'M':
                    current = [Point()];
                    contours.Add(current);
                    break;
                case 'L':
                    Segment(current, Point(), null, null);
                    break;
                case 'C':
                {
                    var c1 = Point();
                    var c2 = Point();
                    Segment(current, Point(), c1, c2);
                    break;
                }
                case 'Z':
                    break;
                default:
                    throw new InvalidDataException($"Unsupported path command '{command}'.");
            }
        }

        return contours;

        static void Segment(List<Vector2>? contour, Vector2 end, Vector2? c1, Vector2? c2)
        {
            if (contour is null)
                throw new InvalidDataException("A path starts without a move.");

            var start = contour[^1];
            contour.Add(c1 ?? start + (end - start) / 3f);
            contour.Add(c2 ?? start + (end - start) * (2f / 3f));
            contour.Add(end);
        }
    }

    /// <summary>Turns a closed contour, a start point followed by cubic segments of three points each, into quadratic curves.</summary>
    private static void AddContour(List<Vector2> contour, Func<Vector2, Vector2> transform, float tolerance, List<QuadraticCurve> curves)
    {
        var start = transform(contour[0]);
        var first = curves.Count;
        var current = start;

        for (var i = 1; i + 2 < contour.Count; i += 3)
        {
            var c1 = transform(contour[i]);
            var c2 = transform(contour[i + 1]);
            var end = transform(contour[i + 2]);
            CubicToQuadratics(current, c1, c2, end, tolerance, curves);
            current = end;
        }

        if (Vector2.DistanceSquared(current, start) > 1e-12f)
            curves.Add(new QuadraticCurve { P0 = current, P1 = current, P2 = start });

        // Drop what the polygon collapses to
        if (curves.Count - first < 2)
            curves.RemoveRange(first, curves.Count - first);
    }

    private static void CubicToQuadratics(Vector2 p0, Vector2 c1, Vector2 c2, Vector2 p3, float tolerance, List<QuadraticCurve> output, int depth = 0)
    {
        // A cubic differs from its best quadratic by at most sqrt(3)/36 of its third difference; halving it takes an eighth off
        var error = MathF.Sqrt(3f) / 36f * (p3 - 3f * c2 + 3f * c1 - p0).Length();

        if (error <= tolerance || depth >= 8)
        {
            var control = (3f * (c1 + c2) - p0 - p3) * 0.25f;
            output.Add(new QuadraticCurve { P0 = p0, P1 = control, P2 = p3 });
            return;
        }

        var m01 = (p0 + c1) * 0.5f;
        var m12 = (c1 + c2) * 0.5f;
        var m23 = (c2 + p3) * 0.5f;
        var m012 = (m01 + m12) * 0.5f;
        var m123 = (m12 + m23) * 0.5f;
        var mid = (m012 + m123) * 0.5f;

        CubicToQuadratics(p0, m01, m012, mid, tolerance, output, depth + 1);
        CubicToQuadratics(mid, m123, m23, p3, tolerance, output, depth + 1);
    }

    [GeneratedRegex("""<path\s+fill="#(?<fill>[0-9A-Fa-f]{6})"\s+d="(?<d>[^"]*)"\s*/>""")]
    private static partial Regex PathRegex();

    [GeneratedRegex(@"[MLCZ]|-?\d*\.?\d+")]
    private static partial Regex TokenRegex();
}
