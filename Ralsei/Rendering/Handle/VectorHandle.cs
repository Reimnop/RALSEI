namespace Ralsei.Rendering.Handle;

/// <summary>A vector: a set of shapes made of quadratic curves, which the GPU fills itself (the Slug algorithm), as a font's glyphs are. A glyph of a text names a vector and the index of a shape in it.</summary>
public readonly struct VectorHandle(int id) : IRenderingResourceHandle
{
    public int Id => id;
}
