using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using SimpleStructuredBinaryFormat;
using Tmpx.Common;
using Tmpx.Parsing;
using Tmpx.Shaping;

namespace Tmpx.Tests.Shaping;

public class SpacingOffsetTest
{
    private sealed class Resolver(params Font[] fonts) : IFontResolver
    {
        public bool TryResolve(string name, FontStyle style, [MaybeNullWhen(false)] out IFont font)
        {
            font = fonts.FirstOrDefault(x => string.Equals(x.FamilyName, name, StringComparison.OrdinalIgnoreCase));
            return font is not null;
        }
    }

    private static Font MakeFont(string name, float spacingOffset) => new()
    {
        FamilyName = name,
        Metrics = new FontMetrics { Ascender = 0.8f, Descender = -0.2f, LineHeight = 1f, SpacingOffset = spacingOffset },
        GlyphMap = new Dictionary<char, Glyph>
        {
            ['a'] = new() { AdvanceWidth = 0.6f, ShapeEntryIndex = 0 },
            ['b'] = new() { AdvanceWidth = 0.6f, ShapeEntryIndex = 1 }
        }
    };

    private static List<float> PenPositions(Font font, string text, params Font[] others)
    {
        var registry = new FontFallbackChainRegistry("default");
        registry.RegisterFallbackChain("default", [font.FamilyName, .. others.Select(x => x.FamilyName)]);

        var positions = new List<float>();
        new Shaper(new Resolver([font, .. others]), registry).Shape(
            TextParser.Parse(text),
            TextHorizontalAlignment.Left,
            TextVerticalAlignment.Top,
            "default",
            (transform, _, _, _) => positions.Add(transform.Translation.X));
        return positions;
    }

    [Fact]
    public void SpacingOffset_IsAddedToEveryAdvance()
    {
        var positions = PenPositions(MakeFont("tight", -0.1f), "aab");

        Assert.Equal([0f, 0.5f, 1.0f], positions);
    }

    [Fact]
    public void SpacingOffset_ScalesWithTheFontSize()
    {
        // 2em: advance 1.2, offset -0.2
        var positions = PenPositions(MakeFont("tight", -0.1f), "<size=2em>ab");

        Assert.Equal(1.0f, positions[1], 4);
    }

    [Fact]
    public void SpacingOffset_NoneByDefault()
    {
        Assert.Equal([0f, 0.6f], PenPositions(MakeFont("plain", 0f), "ab"));
    }

    [Fact]
    public void SpacingOffset_IsThatOfTheFontTheGlyphIsFrom()
    {
        var tight = MakeFont("tight", -0.1f);
        var fallback = new Font
        {
            FamilyName = "fallback",
            Metrics = new FontMetrics { Ascender = 0.8f, Descender = -0.2f, LineHeight = 1f },
            GlyphMap = new Dictionary<char, Glyph> { ['c'] = new() { AdvanceWidth = 0.6f, ShapeEntryIndex = 2 } }
        };

        // 'a' is from the tight font and moves the pen by 0.5, 'c' from the fallback and by 0.6
        Assert.Equal([0f, 0.5f, 1.1f], PenPositions(tight, "acb", fallback));
    }

    [Fact]
    public void SpacingOffset_SurvivesTheFile()
    {
        var obj = TmpxWriter.Write(MakeFont("tight", -0.1f));
        using var stream = new MemoryStream();
        SsbfDocument.Save(stream, obj, true, true);
        stream.Position = 0;

        var font = TmpxReader.Read((SsbfObject)SsbfDocument.Load(stream, true));

        Assert.Equal(-0.1f, font.Metrics.SpacingOffset);
    }

    [Fact]
    public void SpacingOffset_FilesWithoutOneReadAsNone()
    {
        var obj = TmpxWriter.Write(MakeFont("plain", 0f));
        ((SsbfObject)obj["metrics"]).Remove("spacingOffset"); // what a file from before it was added looks like

        Assert.Equal(0f, TmpxReader.Read(obj).Metrics.SpacingOffset);
    }
}
