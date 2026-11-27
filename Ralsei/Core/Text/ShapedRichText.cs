using System.Numerics;
using Ralsei.Core.Data;
using Ralsei.Rendering.Handle;

namespace Ralsei.Core.Text;

/// <summary>One placed shape: a glyph of a font (or a mark rectangle when <see cref="ShapeIndex"/> is -1), or any shape of a vector. The renderer never needs to know about fonts: a font is a vector, and a glyph a shape of it.</summary>
public struct ShapedTextGlyph(Matrix3x2 transform, ColorRgba color, VectorHandle vector, int shapeIndex)
{
    /// <summary>A mark rectangle (the unit square, placed by the transform).</summary>
    public static ShapedTextGlyph Mark(Matrix3x2 transform, ColorRgba color) => new(transform, color, default, -1);

    public Matrix3x2 Transform = transform;
    public ColorRgba Color = color;

    /// <summary>The vector the shape is of (a font's, for a glyph).</summary>
    public VectorHandle Vector = vector;

    /// <summary>The index of the shape in <see cref="Vector"/>. -1 = mark rectangle.</summary>
    public int ShapeIndex = shapeIndex;
}

public class ShapedRichText
{
    public List<ShapedTextGlyph> Glyphs { get; set; } = [];
}
