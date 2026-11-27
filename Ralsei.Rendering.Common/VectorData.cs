using Ralsei.Rendering;
using Tmpx.Common;

namespace Ralsei.Rendering.Common;

/// <summary>A vector's shapes, with indices of its own (see <see cref="IRenderingFactory.CreateVector"/>); a renderer places them in its buffers with <see cref="VectorStore"/>.</summary>
public sealed class VectorData(QuadraticCurve[] curves, int[] curveIndices, BandEntry[] bandEntries, ShapeEntry[] shapeEntries, ShapeFill[]? fills = null)
{
    public QuadraticCurve[] Curves => curves;
    public int[] CurveIndices => curveIndices;
    public BandEntry[] BandEntries => bandEntries;
    public ShapeEntry[] ShapeEntries => shapeEntries;

    /// <summary>The rule each shape is filled by (as many as there are shapes).</summary>
    public ShapeFill[] Fills { get; } = Fit(fills, shapeEntries.Length);

    // A shape the fills do not reach is filled by the nonzero rule
    private static ShapeFill[] Fit(ShapeFill[]? fills, int count)
    {
        if (fills is not null && fills.Length == count)
            return fills;

        var fitted = new ShapeFill[count];
        fills?.AsSpan(0, Math.Min(fills.Length, count)).CopyTo(fitted);
        return fitted;
    }
}
