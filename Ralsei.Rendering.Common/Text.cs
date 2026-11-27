namespace Ralsei.Rendering.Common;

/// <summary>A text: placed shapes of vectors (glyphs of fonts, or any other), drawn together.</summary>
public class Text(RenderGlyph[] glyphs)
{
    public RenderGlyph[] Glyphs => glyphs;

    /// <summary>The vectors the glyphs are shapes of, each once: what a renderer needs before it can draw the text.</summary>
    public int[] Vectors { get; } = glyphs.Where(x => x.ShapeIndex >= 0).Select(x => x.VectorId).Distinct().ToArray();
}
