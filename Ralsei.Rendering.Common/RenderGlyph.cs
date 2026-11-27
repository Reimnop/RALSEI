using System.Numerics;
using System.Runtime.InteropServices;
using Ralsei.Core.Data;

namespace Ralsei.Rendering.Common;

[StructLayout(LayoutKind.Sequential)]
public struct RenderGlyph
{
    public Matrix3x2 Transform; // 0 - 24 (6 floats)
    public ColorRgba Color; // 24 - 40 (4 floats)

    /// <summary>The vector the shape is of; a renderer turns it and <see cref="ShapeIndex"/> into the index of the shape in its buffers (<see cref="VectorStore.ShapeEntryIndex"/>).</summary>
    public int VectorId;

    /// <summary>The index of the shape in its vector. -1 = mark rectangle.</summary>
    public int ShapeIndex;
}
