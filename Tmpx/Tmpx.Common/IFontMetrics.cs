namespace Tmpx.Common;

public interface IFontMetrics
{
    float Ascender { get; }
    float Descender { get; }
    float LineHeight { get; }

    /// <summary>Added to the advance of every glyph of the font, in ems (negative to tighten the text). TextMeshPro's "normal spacing offset" of a font asset, which is in hundredths of an em.</summary>
    float SpacingOffset { get; }
}