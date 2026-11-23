using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Tmpx.Common;
using Tmpx.Parsing;
using Tmpx.Shaping;

namespace Tmpx.Tests.Shaping;

public class SpriteTest
{
    private const float Ascender = 0.8f;

    private sealed class Resolver(params Font[] fonts) : IFontResolver
    {
        public bool TryResolve(string name, FontStyle style, [MaybeNullWhen(false)] out IFont font)
        {
            font = fonts.FirstOrDefault(x => string.Equals(x.FamilyName, name, StringComparison.OrdinalIgnoreCase));
            return font is not null;
        }
    }

    private record Emitted(Matrix3x2 Transform, Color Color, IFont? Font, int ShapeEntryIndex);

    private static readonly Font TextFont = new()
    {
        FamilyName = "text",
        Metrics = new FontMetrics { Ascender = Ascender, Descender = -0.2f, LineHeight = 1f },
        GlyphMap = new Dictionary<char, Glyph>
        {
            ['a'] = new() { AdvanceWidth = 0.5f, ShapeEntryIndex = 100 },
            ['b'] = new() { AdvanceWidth = 0.5f, ShapeEntryIndex = 101 }
        }
    };

    private static readonly Font SpriteFont = new()
    {
        FamilyName = "sprites",
        SpriteMap = new Dictionary<string, Sprite>(StringComparer.OrdinalIgnoreCase)
        {
            [SpriteKeys.ByName("pad", "jump")] = TwoLayers(10, 11),
            [SpriteKeys.ByIndex("pad", 1)] = TwoLayers(10, 11),
            [SpriteKeys.ByName("pad", "duck")] = TwoLayers(12, 13),
            [SpriteKeys.ByName("keys", "jump")] = TwoLayers(20, 21),
            [SpriteKeys.ByName(null, "jump")] = TwoLayers(10, 11),
            [SpriteKeys.ByIndex(null, 1)] = TwoLayers(10, 11)
        }
    };

    private static Sprite TwoLayers(int bottom, int top)
        => new() { AdvanceWidth = 1.5f, Ascender = 1.2f, Descender = -0.5f, ShapeEntryIndices = [bottom, top] };

    private static List<Emitted> Shape(string text)
    {
        var registry = new FontFallbackChainRegistry("default");
        registry.RegisterFallbackChain("default", "text", "sprites");

        var shaper = new Shaper(new Resolver(TextFont, SpriteFont), registry);
        var emitted = new List<Emitted>();
        shaper.Shape(
            TextParser.Parse(text),
            TextHorizontalAlignment.Left,
            TextVerticalAlignment.Top,
            "default",
            (transform, color, font, index) => emitted.Add(new Emitted(transform, color, font, index)));
        return emitted;
    }

    [Fact]
    public void SpriteByIndex_EmitsItsLayersBottomFirst()
    {
        var emitted = Shape("<sprite=1>");

        Assert.Equal([10, 11], emitted.Select(x => x.ShapeEntryIndex));
        Assert.All(emitted, x => Assert.Same(SpriteFont, x.Font));
    }

    [Fact]
    public void SpriteByName_InDefaultAsset()
    {
        var emitted = Shape("<sprite name=\"jump\">");

        Assert.Equal([10, 11], emitted.Select(x => x.ShapeEntryIndex));
    }

    [Fact]
    public void SpriteByName_InNamedAsset()
    {
        Assert.Equal([20, 21], Shape("<sprite=\"keys\" name=\"jump\">").Select(x => x.ShapeEntryIndex));
        Assert.Equal([12, 13], Shape("<sprite=\"PAD\" name=\"DUCK\">").Select(x => x.ShapeEntryIndex));
        Assert.Equal([10, 11], Shape("<sprite=\"pad\" index=1>").Select(x => x.ShapeEntryIndex));
    }

    [Fact]
    public void UnknownSprite_IsLeftAsText()
    {
        var emitted = Shape("a<sprite=99>b");

        // The tag's own characters have no glyphs here; only the letters either side of it come out
        Assert.Equal([100, 101], emitted.Select(x => x.ShapeEntryIndex));
    }

    [Fact]
    public void Sprite_AdvancesThePen()
    {
        var emitted = Shape("a<sprite=1>b");

        var pen = emitted.Single(x => x.ShapeEntryIndex == 101).Transform.Translation.X;
        // 'a' is 0.5 wide, and the sprite is 1.5 ascenders of a font whose ascender is 0.8
        Assert.Equal(0.5f + 1.5f * Ascender, pen, 4);
    }

    [Fact]
    public void Sprite_IsSizedByTheTextFontsAscender()
    {
        var emitted = Shape("<size=2em><sprite=1>");

        Assert.Equal(2f * Ascender, emitted[0].Transform.M11, 4);
        Assert.Equal(2f * Ascender, emitted[0].Transform.M22, 4);
    }

    [Fact]
    public void Sprite_KeepsItsOwnColourUnlessTinted()
    {
        var plain = Shape("<color=#FF0000><sprite=1>");
        var tinted = Shape("<color=#FF0000><sprite=1 tint=1>");
        var coloured = Shape("<color=#FF0000><sprite=1 color=#00FF00>");

        Assert.Equal(new Color(255, 255, 255, 255), plain[0].Color);
        Assert.Equal(new Color(255, 0, 0, 255), tinted[0].Color);
        Assert.Equal(new Color(0, 255, 0, 255), coloured[0].Color);
    }

    [Fact]
    public void Sprite_FollowsTheTextsAlpha()
    {
        var emitted = Shape("<alpha=#80><sprite=1>");

        Assert.Equal(0x80, emitted[0].Color.A);
    }

    [Fact]
    public void Sprite_SitsOnTheBaselineAndGrowsTheLine()
    {
        var emitted = Shape("a<sprite=1>");

        var letter = emitted.Single(x => x.ShapeEntryIndex == 100).Transform.Translation.Y;
        var sprite = emitted.First(x => x.ShapeEntryIndex == 10).Transform.Translation.Y;

        // Same baseline
        Assert.Equal(letter, sprite, 4);
        // With the text at the top, the baseline is as far above the bottom of the line as the deepest thing reaches below it:
        // the sprite goes 0.5 ascenders down, the font only 0.2
        Assert.Equal(0.5f * Ascender, letter, 4);
    }

    [Fact]
    public void Sprite_ClosingTagIsConsumed()
    {
        Assert.Empty(Shape("</sprite>"));
    }
}
