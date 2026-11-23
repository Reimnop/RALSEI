using System.Numerics;
using DotMake.CommandLine;
using SharpFont;
using SimpleStructuredBinaryFormat;
using Tmpx.Common;
using Glyph = Tmpx.Common.Glyph;

namespace Tmpx.Generator;

[CliCommand(
    Description = "Generates a TMPX font file from a FreeType-compatible font file. Use the 'sprites' command for a sprite font.",
    ShortFormAutoGenerate = CliNameAutoGenerate.None)]
public class GenerateCommand
{
    [CliOption(
        Description = "The path to the input font file. (e.g. .ttf or .otf)",
        Name = "input",
        Alias = "i",
        Required = true)]
    public required string InputPath { get; set; }
    
    [CliOption(
        Description = "The path to the output TMPX font file.",
        Name = "output",
        Alias = "o",
        Required = true)]
    public required string OutputPath { get; set; }
    
    [CliOption(
        Description = "Character range(s) to include in the output font. " +
                      "Each value can be a single codepoint ('U+0021'), an inclusive range ('U+0020-U+007E'), " +
                      "or a comma-separated list of either ('U+0021,U+00A4-U+00FF,U+25A0-U+25E0'). " +
                      "Can be specified multiple times.",
        Name = "character-range",
        Alias = "c",
        Required = true)]
    public List<string> CharacterRanges { get; set; } = [];
    
    [CliOption(
        Description = "Whether to apply a fake italic transformation to the glyphs.",
        Name = "fake-italic",
        Alias = "fi",
        Required = false)]
    public bool FakeItalic { get; set; }

    [CliOption(
        Description = "How far the glyphs lean when made italic, as sideways distance per unit of height. " +
                      "Makes the glyphs italic by itself; defaults to 0.21 with fake-italic. TextMeshPro's is 0.35.",
        Name = "italic-shear",
        Alias = "is",
        Required = false)]
    public float? ItalicShear { get; set; }

    [CliOption(
        Description = "Set to the padding of the TextMeshPro font asset (in ems; 8 / 108 for a 108 point font with a padding of 8) to lean glyphs as " +
                      "TextMeshPro does: about the middle of each glyph's quad, which is shifted sideways by half its height times the shear, " +
                      "rather than about the baseline.",
        Name = "italic-padding",
        Alias = "ip",
        Required = false)]
    public float ItalicPadding { get; set; }

    [CliOption(
        Description = "Added to the advance of every glyph, in ems (negative to tighten). TextMeshPro's normal spacing offset, in hundredths of an em.",
        Name = "spacing-offset",
        Alias = "so",
        Required = false)]
    public float SpacingOffset { get; set; }

    [CliOption(
        Description = "Write the file without compression (for platforms without Brotli).",
        Name = "raw",
        Required = false)]
    public bool Raw { get; set; }
    
    [CliOption(
        Description = "Whether to embolden the glyphs.",
        Name = "fake-bold",
        Alias = "fb",
        Required = false)]
    public bool FakeBold { get; set; }
    
    [CliOption(
        Description = "Family name of the generated font, set to override the name in the input font file.",
        Name = "family-name",
        Alias = "fn",
        Required = false)]
    public string? FamilyName { get; set; }
    
    [CliOption(
        Description = "Style name of the generated font, set to override the style name in the input font file.",
        Name = "style-name",
        Alias = "sn",
        Required = false)]
    public string? StyleName { get; set; }
    
    [CliOption(
        Description = "Amount of horizontal and vertical bands to split each glyph into. " +
                      "Higher values result in better runtime performance but uses more memory.",
        Name = "bands",
        Alias = "b",
        Required = false)]
    public int Bands { get; set; } = 16;

    public void Run()
    {
        var characterRanges = CharacterRanges.SelectMany(CharacterRange.ParseList).ToList();
        
        var library = new Library();
        var face = new Face(library, InputPath);

        var unitsPerEm = (float)face.UnitsPerEM;
        
        var glyphPacker = new GlyphPacker();
        var glyphMap = new Dictionary<char, Glyph>();

        foreach (var codepoint in characterRanges.SelectMany(x => x.Enumerate()))
        {
            var glyphIndex = face.GetCharIndex(codepoint);
            if (glyphIndex == 0)
            {
                Console.WriteLine($"Warning: codepoint U+{(int)codepoint:X4} ('{codepoint}') not found in font");
                continue;
            }
            
            face.LoadGlyph(glyphIndex, LoadFlags.NoScale | LoadFlags.NoHinting, LoadTarget.Normal);
            
            var glyph = face.Glyph;
            
            var outline = glyph.Outline;
            
            var shear = ItalicShear ?? (FakeItalic ? 0.21f : 0f);
            if (shear != 0f)
            {
                outline.Transform(new FTMatrix
                {
                    XX = Fixed16Dot16.FromSingle(1f),
                    XY = Fixed16Dot16.FromSingle(shear),
                    YX = Fixed16Dot16.FromSingle(0f),
                    YY = Fixed16Dot16.FromSingle(1f)
                });
            }
            
            if (FakeBold && outline.ContoursCount > 0) // FreeType refuses to embolden an empty outline, such as a space
            {
                outline.Embolden(Fixed26Dot6.FromRawValue((int)(unitsPerEm * 0.03f)));
            }
            
            var glyphMetrics = glyph.Metrics;

            var bbox = outline.GetBBox();
            
            var min = new Vector2(
                bbox.Left / unitsPerEm,
                bbox.Bottom / unitsPerEm);
            var max = new Vector2(
                bbox.Right / unitsPerEm,
                bbox.Top / unitsPerEm);
            
            var advanceWidth = glyphMetrics.HorizontalAdvance.Value / unitsPerEm;
            
            if (outline.ContoursCount == 0)
            {
                glyphMap[codepoint] = new Glyph
                {
                    AdvanceWidth = advanceWidth,
                    ShapeEntryIndex = -1
                };
                continue;
            }
            
            var glyphCurves = CurveExtractor.FromOutline(outline, unitsPerEm);

            // Leans about the middle of the glyph's quad, as TextMeshPro does, rather than about the baseline: the quad, which includes the
            // padding of the font asset, is shifted sideways by half its height times the shear. After emboldening, which makes it bigger.
            if (shear != 0f && ItalicPadding > 0f)
            {
                var shift = -shear * ((max.Y - min.Y) + 2f * ItalicPadding) * 0.5f;
                for (var i = 0; i < glyphCurves.Count; i++)
                {
                    var curve = glyphCurves[i];
                    curve.P0.X += shift;
                    curve.P1.X += shift;
                    curve.P2.X += shift;
                    glyphCurves[i] = curve;
                }

                min.X += shift;
                max.X += shift;
            }
            BandAccelerator.Process(
                glyphCurves, 
                min, max, 
                Bands,
                out var glyphCurveIndices,
                out var glyphHorizontalBandEntries,
                out var glyphVerticalBandEntries);
            
            glyphMap[codepoint] = glyphPacker.AddGlyph(
                glyphCurves, 
                glyphCurveIndices, 
                glyphHorizontalBandEntries, 
                glyphVerticalBandEntries, 
                advanceWidth,
                min, max,
                Color.White);
        }
        
        var font = new Font
        {
            FamilyName = FamilyName ?? face.FamilyName,
            StyleName = StyleName ?? face.StyleName,
            Metrics = new FontMetrics
            {
                Ascender = face.Ascender / unitsPerEm,
                Descender = face.Descender / unitsPerEm,
                LineHeight = face.Height / unitsPerEm,
                SpacingOffset = SpacingOffset
            },
            GlyphMap = glyphMap,
            Curves = glyphPacker.Curves.ToArray(),
            CurveIndices = glyphPacker.CurveIndices.ToArray(),
            BandEntries = glyphPacker.BandEntries.ToArray(),
            ShapeEntries = glyphPacker.ShapeEntries.ToArray()
        };
        
        var obj = TmpxWriter.Write(font);

        using var stream = File.Create(OutputPath);
        SsbfDocument.Save(stream, obj, !Raw, true);
    }
}