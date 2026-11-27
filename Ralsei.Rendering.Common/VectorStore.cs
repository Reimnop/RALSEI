using Tmpx.Common;

namespace Ralsei.Rendering.Common;

/// <summary>The four buffers the shapes of vectors are drawn from.</summary>
public enum VectorBuffer
{
    Curves,
    CurveIndices,
    BandEntries,
    ShapeEntries
}

/// <summary>Where a vector was put in the buffers, and its data as it goes there: its indices made into indices of the buffers.</summary>
public readonly record struct VectorPlacement(
    int CurveOffset, QuadraticCurve[] Curves,
    int CurveIndexOffset, int[] CurveIndices,
    int BandEntryOffset, BandEntry[] BandEntries,
    int ShapeEntryOffset, ShapeEntry[] ShapeEntries,
    ShapeFill[] Fills);

/// <summary>
/// Where the vectors a renderer has are in its four buffers of shapes, as meshes are in its vertex and index buffers: each vector is given a
/// range of each when it is made, and the ranges are given back when it is deleted. The renderer uploads the ranges (and grows a buffer, keeping
/// what is in it, when it is smaller than <see cref="Capacity"/>); a vector's place never moves, so the glyphs that name its shapes stay right.
/// </summary>
public sealed class VectorStore(int initialCapacity = 1024)
{
    private readonly PooledSuballocator[] allocators =
    [
        new(initialCapacity), new(initialCapacity), new(initialCapacity), new(initialCapacity)
    ];

    // Allocation (offset, size) of each buffer for each vector by id; a size of 0 is nothing (an empty part takes no room)
    private Allocation[][] placed = [];
    private int[] shapeCounts = [];

    /// <summary>How many items the buffer needs room for.</summary>
    public int Capacity(VectorBuffer buffer) => allocators[(int) buffer].Capacity;

    /// <summary>Gives vector <paramref name="id"/> its ranges, and its data as it is to be uploaded there.</summary>
    public VectorPlacement Place(int id, VectorData vector)
    {
        if (id >= placed.Length)
        {
            Array.Resize(ref placed, Math.Max(id + 1, placed.Length * 2));
            Array.Resize(ref shapeCounts, placed.Length);
        }

        if (placed[id] is not null)
            Free(id);

        var curves = Allocate(VectorBuffer.Curves, vector.Curves.Length);
        var curveIndices = Allocate(VectorBuffer.CurveIndices, vector.CurveIndices.Length);
        var bandEntries = Allocate(VectorBuffer.BandEntries, vector.BandEntries.Length);
        var shapeEntries = Allocate(VectorBuffer.ShapeEntries, vector.ShapeEntries.Length);
        placed[id] = [curves, curveIndices, bandEntries, shapeEntries];
        shapeCounts[id] = vector.ShapeEntries.Length;

        var indices = new int[vector.CurveIndices.Length];
        for (var i = 0; i < indices.Length; i++)
            indices[i] = vector.CurveIndices[i] + curves.Offset;

        var bands = new BandEntry[vector.BandEntries.Length];
        for (var i = 0; i < bands.Length; i++)
            bands[i] = vector.BandEntries[i] with { CurveIndexBaseIndex = vector.BandEntries[i].CurveIndexBaseIndex + curveIndices.Offset };

        var shapes = new ShapeEntry[vector.ShapeEntries.Length];
        for (var i = 0; i < shapes.Length; i++)
        {
            var shape = vector.ShapeEntries[i];
            shape.HorizontalBandEntryBaseIndex += bandEntries.Offset;
            shape.VerticalBandEntryBaseIndex += bandEntries.Offset;
            shapes[i] = shape;
        }

        return new VectorPlacement(curves.Offset, vector.Curves, curveIndices.Offset, indices, bandEntries.Offset, bands, shapeEntries.Offset, shapes, vector.Fills);
    }

    /// <summary>Gives back the ranges of vector <paramref name="id"/>.</summary>
    public void Free(int id)
    {
        if ((uint) id >= (uint) placed.Length || placed[id] is not { } allocations)
            return;

        for (var i = 0; i < allocations.Length; i++)
        {
            if (allocations[i].Size > 0)
                allocators[i].Free(allocations[i]);
        }

        placed[id] = null!;
    }

    /// <summary>The index in the buffer of shape entries of a shape of a vector; -1 for a mark rectangle, or a shape of a vector that is not there.</summary>
    public int ShapeEntryIndex(int vectorId, int shapeIndex)
    {
        if (shapeIndex < 0 || (uint) vectorId >= (uint) placed.Length || placed[vectorId] is not { } allocations)
            return -1;

        var shapes = allocations[(int) VectorBuffer.ShapeEntries];
        return shapeIndex < shapeCounts[vectorId] ? shapes.Offset + shapeIndex : -1;
    }

    public int ShapeEntryIndex(in RenderGlyph glyph) => ShapeEntryIndex(glyph.VectorId, glyph.ShapeIndex);

    private Allocation Allocate(VectorBuffer buffer, int count) =>
        count == 0 ? default : allocators[(int) buffer].Allocate(count);
}
