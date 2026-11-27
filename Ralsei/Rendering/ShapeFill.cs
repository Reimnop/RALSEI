namespace Ralsei.Rendering;

/// <summary>What of a shape of a vector is filled, by how many times its curves go around a point.</summary>
public enum ShapeFill : byte
{
    /// <summary>Where they go around any number of times but none (a font's glyphs; overlapping parts add up).</summary>
    NonZero,

    /// <summary>Where they go around an odd number of times (a figure inside another is a hole, whichever way it goes).</summary>
    EvenOdd
}
