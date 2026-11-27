using System.Numerics;
using Ralsei.Rendering.Handle;
using Tmpx.Common;

namespace Ralsei.Rendering;

/// <summary>
/// Makes the data of a vector (<see cref="IRenderingFactory.CreateVector"/>) from outlines: each shape is the closed contours of quadratic
/// curves it is filled inside of (by the nonzero or the even-odd rule), and is sorted into bands across and down so a pixel only looks
/// at the curves near it, as a font's glyphs are when the font is made.
/// </summary>
public sealed class VectorBuilder
{
    private readonly List<QuadraticCurve> curves = [];
    private readonly List<int> curveIndices = [];
    private readonly List<BandEntry> bandEntries = [];
    private readonly List<ShapeEntry> shapeEntries = [];
    private readonly List<ShapeFill> fills = [];

    // For sorting a band's curves, reused
    private readonly List<int>[] bands = Enumerable.Range(0, MaxBands).Select(_ => new List<int>()).ToArray();

    private const int MaxBands = 32;

    public int ShapeCount => shapeEntries.Count;

    public IReadOnlyList<QuadraticCurve> Curves => curves;
    public IReadOnlyList<int> CurveIndices => curveIndices;
    public IReadOnlyList<BandEntry> BandEntries => bandEntries;
    public IReadOnlyList<ShapeEntry> ShapeEntries => shapeEntries;
    public IReadOnlyList<ShapeFill> Fills => fills;

    /// <summary>A straight line, as the curve the GPU draws it as.</summary>
    public static QuadraticCurve Line(Vector2 from, Vector2 to) => new() { P0 = from, P1 = (from + to) * 0.5f, P2 = to };

    public static QuadraticCurve Quadratic(Vector2 from, Vector2 control, Vector2 to) => new() { P0 = from, P1 = control, P2 = to };

    public void Clear()
    {
        curves.Clear();
        curveIndices.Clear();
        bandEntries.Clear();
        shapeEntries.Clear();
        fills.Clear();
    }

    /// <summary>
    /// Adds a shape: the curves of its closed contours (in any order), filled by <paramref name="fill"/>. The shape covers the box around its curves, and a glyph that draws it
    /// places that box. <paramref name="bandCount"/> is how many bands it is sorted into each way, 0 for as many as suit its number of curves.
    /// Returns the index of the shape in the vector.
    /// </summary>
    public int AddShape(ReadOnlySpan<QuadraticCurve> shape, Color? color = null, int bandCount = 0, ShapeFill fill = ShapeFill.NonZero)
    {
        var first = curves.Count;
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (var c in shape)
        {
            curves.Add(c);
            min = Vector2.Min(min, Vector2.Min(c.P0, Vector2.Min(c.P1, c.P2)));
            max = Vector2.Max(max, Vector2.Max(c.P0, Vector2.Max(c.P1, c.P2)));
        }

        if (shape.Length == 0)
            min = max = Vector2.Zero;

        if (bandCount <= 0)
            bandCount = shape.Length <= 2 ? 1 : (int) MathF.Ceiling(MathF.Sqrt(shape.Length) * 2f);
        bandCount = Math.Clamp(bandCount, 1, MaxBands);

        // A shape with no height or no width covers nothing, but its bands still need a scale that is a number
        var size = Vector2.Max(max - min, new Vector2(1e-6f));

        var horizontalBase = bandEntries.Count;
        Sort(first, shape.Length, bandCount, min.Y, size.Y, static c => (c.P0.Y, c.P1.Y, c.P2.Y), static c => Max(c.P0.X, c.P1.X, c.P2.X));
        var verticalBase = bandEntries.Count;
        Sort(first, shape.Length, bandCount, min.X, size.X, static c => (c.P0.X, c.P1.X, c.P2.X), static c => Max(c.P0.Y, c.P1.Y, c.P2.Y));

        shapeEntries.Add(new ShapeEntry
        {
            HorizontalBandEntryBaseIndex = horizontalBase,
            HorizontalBandEntryCount = bandCount,
            HorizontalBandScale = bandCount / size.Y,
            HorizontalBandOffset = -min.Y * (bandCount / size.Y),
            VerticalBandEntryBaseIndex = verticalBase,
            VerticalBandEntryCount = bandCount,
            VerticalBandScale = bandCount / size.X,
            VerticalBandOffset = -min.X * (bandCount / size.X),
            Min = min,
            Max = max,
            Color = color ?? Color.White
        });
        fills.Add(fill);

        return shapeEntries.Count - 1;
    }

    // Puts each curve in the bands its extent across them touches, each band's curves by how far they reach the other way, furthest first
    // (the shader stops at the first that is all behind the pixel), and adds the bands
    private void Sort(int first, int count, int bandCount, float min, float size, Func<QuadraticCurve, (float, float, float)> across, Func<QuadraticCurve, float> reach)
    {
        for (var b = 0; b < bandCount; b++)
            bands[b].Clear();

        for (var i = first; i < first + count; i++)
        {
            var (a, b, c) = across(curves[i]);
            var lo = Math.Clamp((int) ((MathF.Min(a, MathF.Min(b, c)) - min) / size * bandCount), 0, bandCount - 1);
            var hi = Math.Clamp((int) ((MathF.Max(a, MathF.Max(b, c)) - min) / size * bandCount), 0, bandCount - 1);
            for (var band = lo; band <= hi; band++)
                bands[band].Add(i);
        }

        for (var b = 0; b < bandCount; b++)
        {
            var band = bands[b];
            band.Sort((x, y) => reach(curves[y]).CompareTo(reach(curves[x])));
            bandEntries.Add(new BandEntry { CurveIndexBaseIndex = curveIndices.Count, CurveIndexCount = band.Count });
            curveIndices.AddRange(band);
        }
    }

    private static float Max(float a, float b, float c) => MathF.Max(a, MathF.Max(b, c));

    /// <summary>Makes the vector of the shapes added so far.</summary>
    public VectorHandle Create(IRenderingFactory factory) =>
        factory.CreateVector(
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(curves),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(curveIndices),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(bandEntries),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(shapeEntries),
            System.Runtime.InteropServices.CollectionsMarshal.AsSpan(fills));
}
