using System.Diagnostics.CodeAnalysis;
using Ralsei.Core.Text;
using Ralsei.Rendering;
using Ralsei.Rendering.Handle;
using SimpleStructuredBinaryFormat;
using Tmpx.Common;
using Tmpx.Shaping;

namespace Ralsei.Core.Service;

public class FontService : IDisposable, IFontResolver
{
    // Map from Tmpx IFont → FontInfo (holds the vector the font's glyphs are shapes of)
    private readonly Dictionary<IFont, FontInfo> infoByFont = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<int, FontInfo> infoByVector = new();
    private readonly Lock gate = new();
    private readonly Dictionary<(string Name, FontStyle Style), IFont> fontByNameAndStyle = new();
    private readonly FontFallbackChainRegistry fallbackChainRegistry = new("NotoMono"); // what text with no font set is drawn with

    private readonly ResourceLoader resourceLoader;
    private readonly IRenderingFactory renderingFactory;

    public Shaper Shaper { get; }

    /// <summary>The box around the ink of a glyph, in em units: the glyph's <see cref="ShapedTextGlyph.Vector"/> and <see cref="ShapedTextGlyph.ShapeIndex"/>.</summary>
    public bool TryGetGlyphBounds(VectorHandle vector, int shapeIndex, out System.Numerics.Vector2 min, out System.Numerics.Vector2 max)
    {
        FontInfo? info;
        lock (gate)
            infoByVector.TryGetValue(vector.Id, out info);

        if (info is not null && shapeIndex >= 0 && shapeIndex < info.Font.ShapeEntries.Length)
        {
            min = info.Font.ShapeEntries[shapeIndex].Min;
            max = info.Font.ShapeEntries[shapeIndex].Max;
            return true;
        }

        min = max = default;
        return false;
    }

    public FontService(ResourceLoader resourceLoader, IRenderingFactory renderingFactory)
    {
        this.resourceLoader = resourceLoader;
        this.renderingFactory = renderingFactory;

        var inconsolata = LoadFont("Fonts/Inconsolata-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/Inconsolata-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/Inconsolata-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/Inconsolata-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var liberationSans = LoadFont("Fonts/LiberationSans-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/LiberationSans-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/LiberationSans-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/LiberationSans-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var majorMonoDisplay = LoadFont("Fonts/MajorMonoDisplay-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/MajorMonoDisplay-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/MajorMonoDisplay-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/MajorMonoDisplay-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var poorStory = LoadFont("Fonts/PoorStory-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/PoorStory-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/PoorStory-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/PoorStory-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var hellovetica = LoadFont("Fonts/Hellovetica-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/Hellovetica-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/Hellovetica-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/Hellovetica-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var notoMono = LoadFont("Fonts/NotoMono-Regular.tmpx", FontStyle.Regular);
        LoadFont("Fonts/NotoMono-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/NotoMono-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        var notoSans = LoadFont("Fonts/NotoSans-Regular.tmpx", FontStyle.Regular);
        var notoSansBold = LoadFont("Fonts/NotoSans-Bold.tmpx", FontStyle.Bold);
        LoadFont("Fonts/NotoSans-Italic.tmpx", FontStyle.Italic);
        LoadFont("Fonts/NotoSans-BoldItalic.tmpx", FontStyle.Bold | FontStyle.Italic);
        
        // The Noto Mono font asset that this follows has no bold of its own, and points bold at Noto Sans Bold
        AliasFont(notoMono, FontStyle.Bold, notoSansBold);

        var arialuni = LoadFont("Fonts/Arialuni-Regular.tmpx", FontStyle.Regular);
        var seguisym = LoadFont("Fonts/Seguisym-Regular.tmpx", FontStyle.Regular);
        var code2000 = LoadFont("Fonts/Code2000-Regular.tmpx", FontStyle.Regular);

        // Holds the sprites of the sprite tag and no glyphs; last so that it never gets in the way of a character
        var sprites = LoadFont("Fonts/Sprites-Regular.tmpx", FontStyle.Regular);

        RegisterFontChain("NotoSans", [notoSans, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("NotoMono", [notoMono, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("LiberationSans", [liberationSans, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("MajorMonoDisplay", [majorMonoDisplay, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("PoorStory", [poorStory, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("Hellovetica", [hellovetica, arialuni, seguisym, code2000, sprites]);
        RegisterFontChain("Inconsolata", [inconsolata, arialuni, seguisym, code2000, sprites]);

        Shaper = new Shaper(this, fallbackChainRegistry);
    }
    
    /// <summary>Adds a font from a <c>.tmpx</c> file in a resource source: its glyphs are a vector of their own, and the fonts there were are not touched.</summary>
    public FontInfo AddFont(string path, FontStyle style) => LoadFont(path, style);

    /// <summary>Makes <paramref name="name"/> a font family that is drawn with the first of the families <paramref name="familyNames"/> that has the glyph.</summary>
    public void AddFallbackChain(string name, IEnumerable<string> familyNames)
        => fallbackChainRegistry.RegisterFallbackChain(name, familyNames);

    /// <summary>The names of the fonts a family is made of, in the order their glyphs are looked for.</summary>
    public IReadOnlyList<string> GetFallbackNames(string family)
        => fallbackChainRegistry.GetFontNames(family).ToList();

    /// <summary>The fonts a family is made of, in the order their glyphs are looked for, each with the vector its glyphs are shapes of.</summary>
    public IReadOnlyList<(IFont Font, VectorHandle Vector)> GetFontChain(string family, FontStyle style)
    {
        var chain = new List<(IFont, VectorHandle)>();
        foreach (var name in fallbackChainRegistry.GetFontNames(family))
        {
            if (((IFontResolver)this).TryResolve(name, style, out var font) || ((IFontResolver)this).TryResolve(name, FontStyle.Regular, out font))
                chain.Add((font, GetVector(font)));
        }

        return chain;
    }

    /// <summary>The vector a font's glyphs are shapes of.</summary>
    public VectorHandle GetVector(IFont font)
    {
        lock (gate)
        {
            if (!infoByFont.TryGetValue(font, out var info))
                throw new ArgumentException("Unknown font, not registered with FontService", nameof(font));
            return info.Vector;
        }
    }

    bool IFontResolver.TryResolve(string name, FontStyle style, [MaybeNullWhen(false)] out IFont font)
    {
        font = null;

        name = name.ToLowerInvariant().Trim();
        if (name.EndsWith("sdf"))
            name = name[..^3].Trim();

        lock (gate)
        {
            if (fontByNameAndStyle.TryGetValue((name, style), out var font_))
            {
                font = font_;
                return true;
            }
        }
        
        return false;
    }

    private FontInfo LoadFont(string path, FontStyle style)
    {
        using var stream = resourceLoader.OpenResource(path)
            ?? throw new InvalidOperationException($"Could not open font asset '{path}'");

        if (SsbfDocument.Load(stream, true) is not SsbfObject root)
            throw new InvalidOperationException($"Font asset '{path}' is not a valid SSBF object");

        var font = TmpxReader.Read(root);
        
        // Its glyphs are made into a vector at once, but a renderer only places it in its buffers when it draws text in it
        var vector = renderingFactory.CreateVector(font.Curves, font.CurveIndices, font.BandEntries, font.ShapeEntries);
        var info = new FontInfo(font.FamilyName, style, font, vector);
        lock (gate)
        {
            infoByFont[font] = info;
            infoByVector[vector.Id] = info;
            fontByNameAndStyle[(font.FamilyName.ToLowerInvariant().Trim(), style)] = font;
        }

        return info;
    }

    /// <summary>Makes <paramref name="target"/> the font of <paramref name="family"/> for <paramref name="style"/>.</summary>
    private void AliasFont(FontInfo family, FontStyle style, FontInfo target)
    {
        lock (gate)
            fontByNameAndStyle[(family.Name.ToLowerInvariant().Trim(), style)] = target.Font;
    }

    private void RegisterFontChain(string name, IReadOnlyList<FontInfo> fonts)
    {
        fallbackChainRegistry.RegisterFallbackChain(name, fonts.Select(x => x.Name).ToArray());
    }

    public void Dispose()
    {
        lock (gate)
        {
            foreach (var info in infoByFont.Values)
                renderingFactory.DestroyVector(info.Vector);
            infoByFont.Clear();
            infoByVector.Clear();
        }
    }
}
