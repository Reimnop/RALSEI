using System.Numerics;
using Ralsei.Core.Data;
using Ralsei.Core.Service;
using Tmpx.Common;
using Tmpx.Parsing;
using Tmpx.Shaping;

namespace Ralsei.Core.Text;

public class TextShaper(FontService fontService)
{
    private const float WorldUnitsPerEm = 1.6f;

    public ShapedRichText ShapeText(
        string text,
        string defaultFontName,
        TextHorizontalAlignment horizontalAlignment,
        TextVerticalAlignment verticalAlignment)
    {
        var output = new ShapedRichText();
        ShapeText(text, defaultFontName, horizontalAlignment, verticalAlignment, output);
        return output;
    }

    public void ShapeText(
        string text,
        string defaultFontName,
        TextHorizontalAlignment horizontalAlignment,
        TextVerticalAlignment verticalAlignment,
        ShapedRichText output)
    {
        output.Glyphs.Clear();

        var tokens = TextParser.Parse(text);
        var emToWorld = Matrix3x2.CreateScale(WorldUnitsPerEm);

        fontService.Shaper.Shape(tokens, horizontalAlignment, verticalAlignment, defaultFontName,
            (transform, color, font, shapeIndex) =>
            {
                // A glyph is a shape of its font's vector; a mark rectangle (-1) is of none
                var vector = font is not null && shapeIndex >= 0 ? fontService.GetVector(font) : default;
                output.Glyphs.Add(new ShapedTextGlyph(
                    transform * emToWorld,
                    ToColorRgba(color),
                    vector,
                    shapeIndex >= 0 ? shapeIndex : -1));
            });
    }

    private static ColorRgba ToColorRgba(Color c)
        => new(c.R / 255f, c.G / 255f, c.B / 255f, c.A / 255f);
}
