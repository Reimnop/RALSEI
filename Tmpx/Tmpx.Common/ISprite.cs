namespace Tmpx.Common;

/// <summary>
/// An inline picture drawn like a glyph, from one or more shapes that stack, the first at the bottom, each in its own colour.
/// Its size is relative to the ascender of the font the text is set in, as TextMeshPro sizes a sprite: a sprite that is 1 high is as
/// high as the font's ascender. The origin is on the baseline, where the pen is.
/// </summary>
public interface ISprite
{
    /// <summary>How far the pen moves on, in ascenders.</summary>
    float AdvanceWidth { get; }

    /// <summary>The top of the sprite above the baseline, in ascenders.</summary>
    float Ascender { get; }

    /// <summary>The bottom of the sprite relative to the baseline (negative when it is below), in ascenders.</summary>
    float Descender { get; }

    /// <summary>The sprite's shapes, bottom first, as indices into the font's shape entries; their coordinates are in ascenders.</summary>
    IReadOnlyList<int> ShapeEntryIndices { get; }
}
