using Ralsei.Rendering.Handle;
using Tmpx.Common;
using Tmpx.Shaping;

namespace Ralsei.Core.Text;

public class FontInfo(string name, FontStyle style, Font font, VectorHandle vector)
{
    public string Name => name;
    public FontStyle Style => style;
    public Font Font => font;

    /// <summary>The font's glyphs as a vector: the shaper's index of a glyph is the index of its shape in it (see <see cref="ShapedTextGlyph"/>).</summary>
    public VectorHandle Vector => vector;
}
