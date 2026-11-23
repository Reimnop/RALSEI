using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Tmpx.Common;
using Tmpx.Parsing;

namespace Tmpx.Shaping;

public delegate void ShapeEmitter(Matrix3x2 transform, Color color, IFont? font, int shapeEntryIndex);

public partial class Shaper(IFontResolver resolver, FontFallbackChainRegistry fallbackChainRegistry, float unitsPerEm = 16f)
{
    private enum Unit
    {
        None, 
        Px, 
        Em, 
        Percent
    }
    
    private static readonly Dictionary<string, Color> KnownColors = new()
    {
        ["black"] = Color.ParseHex("000000"),
        ["blue"] = Color.ParseHex("0000FF"),
        ["green"] = Color.ParseHex("00FF00"),
        ["orange"] = Color.ParseHex("FFA500"),
        ["purple"] = Color.ParseHex("800080"),
        ["red"] = Color.ParseHex("FF0000"),
        ["white"] = Color.ParseHex("FFFFFF"),
        ["yellow"] = Color.ParseHex("FFFF00"),
    };
    
    private class PendingGlyph
    {
        public required Vector2 Position { get; set; }
        public required Color Color { get; set; }
        public required IFont Font { get; set; }
        public required IGlyph Glyph { get; set; }
        public required float Size { get; set; }
        public required GlyphTransform Transform { get; set; }
        public required Color? MarkColor { get; set; }

        /// <summary>How far the glyph's mark rectangle reaches above and below the baseline; for a sprite, as far as the text's font would.</summary>
        public required float Ascent { get; set; }
        public required float Descent { get; set; }

        /// <summary>Set for a sprite, which is drawn from several shapes, <see cref="Glyph"/> then being only its advance.</summary>
        public ISprite? Sprite { get; set; }
    }

    private sealed class SpriteGlyph(ISprite sprite) : IGlyph
    {
        public float AdvanceWidth => sprite.AdvanceWidth;
        public int ShapeEntryIndex => -1;
    }

    private class Line
    {
        public List<PendingGlyph> Glyphs { get; } = [];
        public float BaselineY { get; set; }
        public float MaxAscender { get; set; } = float.NegativeInfinity;
        public float MinDescender { get; set; } = float.PositiveInfinity;
        public float CursorX { get; set; }
        public TextHorizontalAlignment LastAlignment { get; set; }
        public float DominantLineHeight { get; set; }
    }
    
    public void Shape(
        IEnumerable<Token> tokens, 
        TextHorizontalAlignment horizontalAlignment,
        TextVerticalAlignment verticalAlignment,
        string defaultFontName,
        ShapeEmitter emit)
    {
        var tokenList = tokens.ToList();
        if (tokenList.Count > 0 && tokenList[^1] is LineBreakToken)
            tokenList.RemoveAt(tokenList.Count - 1);
        
        var stack = new StyleStateStack(
            resolver,
            fallbackChainRegistry,
            defaultFontName,
            horizontalAlignment);
        var cursorY = 0f;
        
        var collectedLines = new List<Line>();
        
        var line = new Line();
        foreach (var token in tokenList)
        {
            switch (token)
            {
                case TextToken text:
                    ShapeText(text.Text, stack, line);
                    break;

                case TagToken tag:
                    if (!ApplyTag(tag.Parsed, stack, line))
                        ShapeText(tag.Raw, stack, line);
                    break;

                case LineBreakToken:
                    FinishLine(stack, line, ref cursorY);
                    collectedLines.Add(line);
                    line = new Line();
                    break;
            }
        }
        
        FinishLine(stack, line, ref cursorY);
        collectedLines.Add(line);
        
        var firstLine = collectedLines.FirstOrDefault();
        var lastLine  = collectedLines.LastOrDefault();
        
        var firstLineAscender = firstLine != null ? firstLine.MaxAscender + firstLine.BaselineY : 0f;
        var lastLineDescender = lastLine != null ? lastLine.MinDescender + lastLine.BaselineY : 0f;
        var textHeight = firstLineAscender - lastLineDescender;
        
        var offsetY = float.Lerp(textHeight, 0f, (int)verticalAlignment * 0.5f); // in case we need fractional alignment later...
        
        foreach (var l in collectedLines)
        {
            foreach (var g in l.Glyphs)
                g.Position += new Vector2(0f, offsetY);
        }

        FlushMarkRects(collectedLines, emit);
        FlushAllLines(collectedLines, emit);
    }
    
    private void FlushMarkRects(List<Line> collectedLines, ShapeEmitter emit)
    {
        foreach (var line in collectedLines)
        {
            Color? currentMarkColor = null;
            var runStartX = 0f;
            var runEndX = 0f;
            var runMinY = float.PositiveInfinity;
            var runMaxY = float.NegativeInfinity;

            void EmitCurrentRun()
            {
                if (currentMarkColor is not { } markColor) 
                    return;
                var width  = runEndX - runStartX;
                var height = runMaxY - runMinY;
                if (width <= 0 || height <= 0) 
                    return;
                var transform = Matrix3x2.CreateScale(width, height) * Matrix3x2.CreateTranslation(runStartX, runMinY);
                emit(transform, markColor, null, -1);
            }

            foreach (var g in line.Glyphs)
            {
                if (!Nullable.Equals(g.MarkColor, currentMarkColor))
                {
                    EmitCurrentRun();

                    if (g.MarkColor is { } newColor)
                    {
                        currentMarkColor = newColor;
                        runStartX = g.Position.X;
                        runEndX = g.Position.X + g.Glyph.AdvanceWidth * g.Size * g.Transform.ScaleX;
                        runMinY = g.Position.Y + Math.Min(g.Descent, g.Ascent - line.DominantLineHeight);
                        runMaxY = g.Position.Y + g.Ascent;
                    }
                    else
                    {
                        currentMarkColor = null;
                    }
                }
                else if (g.MarkColor != null)
                {
                    runEndX = g.Position.X + g.Glyph.AdvanceWidth * g.Size * g.Transform.ScaleX;
                    runMinY = MathF.Min(runMinY, g.Position.Y + g.Descent);
                    runMaxY = MathF.Max(runMaxY, g.Position.Y + g.Ascent);
                }
            }

            EmitCurrentRun(); // flush final run
        }
    }

    private void FlushAllLines(List<Line> collectedLines, ShapeEmitter emit)
    {
        foreach (var line in collectedLines)
        {
            foreach (var g in line.Glyphs)
            {
                if (g.Sprite is { } sprite)
                {
                    EmitSprite(g, sprite, emit);
                    continue;
                }

                if (g.Glyph.ShapeEntryIndex < 0)
                    continue;
                
                var centerX = g.Glyph.AdvanceWidth * 0.5f;
                var centerY = (g.Font.Metrics.Ascender + g.Font.Metrics.Descender) * 0.5f;
                
                var transform = 
                    Matrix3x2.CreateTranslation(-centerX, -centerY)
                    * Matrix3x2.CreateRotation(g.Transform.Rotation)
                    * Matrix3x2.CreateTranslation(centerX, centerY)
                    * Matrix3x2.CreateScale(g.Size * g.Transform.ScaleX, g.Size) 
                    * Matrix3x2.CreateTranslation(g.Position);
                emit(transform, g.Color, g.Font, g.Glyph.ShapeEntryIndex);
            }
        }
    }

    private void ShapeText(string text, StyleStateStack stack, Line line)
    {
        var fontChain = stack.CurrentFontChain;
        var size = stack.CurrentSize;
        var color = stack.CurrentColor;

        foreach (var c in text)
        {
            var transform = stack.CurrentTextTransform;
            var lookupChar = transform switch
            {
                TextTransform.UpperCase => char.ToUpper(c),
                TextTransform.LowerCase => char.ToLower(c),
                TextTransform.SmallCaps => char.ToUpper(c),
                _ => c
            };

            var smallCapsMultiplier = transform == TextTransform.SmallCaps && char.IsLower(c) ? 0.8f : 1f;

            IFont? font = null;
            IGlyph? glyph = null;
            foreach (var candidate in fontChain)
            {
                if (candidate.TryGetGlyph(lookupChar, out var candidateGlyph))
                {
                    font = candidate;
                    glyph = candidateGlyph;
                    break;
                }
            }

            if (font is null || glyph is null)
                continue;

            var renderSize = size * smallCapsMultiplier;

            PlaceGlyph(
                line, stack,
                new PendingGlyph
                {
                    Position = new Vector2(line.CursorX, stack.CurrentVOffset),
                    Color = color,
                    Font = font,
                    Glyph = glyph,
                    Size = renderSize,
                    Transform = stack.CurrentTransform,
                    MarkColor = stack.CurrentMarkColor,
                    Ascent = font.Metrics.Ascender * renderSize,
                    Descent = font.Metrics.Descender * renderSize
                },
                font.Metrics.Ascender * size,
                font.Metrics.Descender * size,
                font.Metrics.LineHeight - (font.Metrics.Ascender - font.Metrics.Descender),
                font.Metrics.SpacingOffset,
                size);
        }
    }

    /// <summary>Adds a sprite at the pen. TextMeshPro sizes it by the ascender of the text's own font, and it takes part in the line's
    /// height like a glyph of that size.</summary>
    private static void ShapeSprite(IFont spriteFont, ISprite sprite, Color color, StyleStateStack stack, Line line)
    {
        var textFont = stack.CurrentFont;
        var size = stack.CurrentSize;
        var spriteSize = size * textFont.Metrics.Ascender;

        PlaceGlyph(
            line, stack,
            new PendingGlyph
            {
                Position = new Vector2(line.CursorX, stack.CurrentVOffset),
                Color = color,
                Font = spriteFont,
                Glyph = new SpriteGlyph(sprite),
                Size = spriteSize,
                Transform = stack.CurrentTransform,
                MarkColor = stack.CurrentMarkColor,
                Ascent = textFont.Metrics.Ascender * size,
                Descent = textFont.Metrics.Descender * size,
                Sprite = sprite
            },
            sprite.Ascender * spriteSize,
            sprite.Descender * spriteSize,
            textFont.Metrics.LineHeight - (textFont.Metrics.Ascender - textFont.Metrics.Descender),
            textFont.Metrics.SpacingOffset, // a sprite is spaced like the text it is in
            size);
    }

    /// <summary>Puts a glyph at the pen and moves the pen on. <paramref name="top"/> and <paramref name="bottom"/> are how far it reaches above and
    /// below the baseline, for the line's height; <paramref name="lineGap"/> is the font's gap between lines, in ems of <paramref name="size"/>;
    /// <paramref name="spacingOffset"/> is the font's spacing, in ems, which TextMeshPro scales by the font size rather than the glyph's.</summary>
    private static void PlaceGlyph(Line line, StyleStateStack stack, PendingGlyph pending, float top, float bottom, float lineGap, float spacingOffset, float size)
    {
        var glyph = pending.Glyph;

        line.Glyphs.Add(pending);
        line.MaxAscender = Math.Max(line.MaxAscender, top + stack.CurrentVOffset);
        line.MinDescender = Math.Min(line.MinDescender, bottom + stack.CurrentVOffset);
        line.LastAlignment = stack.CurrentAlignment;

        spacingOffset *= size;

        float advance;
        if (stack.CurrentMSpace is { } mspace)
        {
            var monoAdvance = mspace / 2f - glyph.AdvanceWidth / 2f * pending.Size; // center glyph in slot
            pending.Position += new Vector2(monoAdvance, 0f);  // shift glyph position
            advance = mspace + spacingOffset + stack.CurrentCSpace;
        }
        else
        {
            advance = glyph.AdvanceWidth * pending.Size * stack.CurrentTransform.ScaleX + spacingOffset + stack.CurrentCSpace;
        }
        line.CursorX += advance;

        if (stack.CurrentLineHeight is { } currentLineHeight)
        {
            line.DominantLineHeight = currentLineHeight;
        }
        else
        {
            line.DominantLineHeight = line.MaxAscender - line.MinDescender + lineGap * size;
        }
    }

    private static void EmitSprite(PendingGlyph g, ISprite sprite, ShapeEmitter emit)
    {
        var centerX = sprite.AdvanceWidth * 0.5f;
        var centerY = (sprite.Ascender + sprite.Descender) * 0.5f;

        var transform =
            Matrix3x2.CreateTranslation(-centerX, -centerY)
            * Matrix3x2.CreateRotation(g.Transform.Rotation)
            * Matrix3x2.CreateTranslation(centerX, centerY)
            * Matrix3x2.CreateScale(g.Size * g.Transform.ScaleX, g.Size)
            * Matrix3x2.CreateTranslation(g.Position);

        foreach (var shapeEntryIndex in sprite.ShapeEntryIndices)
            emit(transform, g.Color, g.Font, shapeEntryIndex);
    }

    /// <summary>Finds the sprite that a <c>sprite</c> tag names: <c>&lt;sprite=3&gt;</c> by index, <c>&lt;sprite name="x"&gt;</c> by name, both in the
    /// font's default sprite asset, or in another one with <c>&lt;sprite="asset" name="x"&gt;</c> / <c>&lt;sprite="asset" index=3&gt;</c>.</summary>
    private static bool TryFindSprite(ParsedTag tag, IReadOnlyList<IFont> fontChain, [MaybeNullWhen(false)] out IFont font, [MaybeNullWhen(false)] out ISprite sprite)
    {
        font = null;
        sprite = null;

        // A quoted value names the asset, a bare one is the index
        string? asset = null;
        string? indexText = null;
        if (tag.Value is not null)
        {
            if (SpriteAssetRegex().IsMatch(tag.Raw))
                asset = tag.Value;
            else
                indexText = tag.Value;
        }

        string key;
        if (tag.Attributes.TryGetValue("name", out var name) && !string.IsNullOrWhiteSpace(name))
        {
            key = SpriteKeys.ByName(asset, name);
        }
        else if ((tag.Attributes.TryGetValue("index", out var attributeIndex) ? attributeIndex : indexText) is { } text)
        {
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
                return false;
            key = SpriteKeys.ByIndex(asset, index);
        }
        else
        {
            return false;
        }

        foreach (var candidate in fontChain)
        {
            if (candidate.TryGetSprite(key, out sprite))
            {
                font = candidate;
                return true;
            }
        }

        return false;
    }

    [GeneratedRegex("""^<\s*sprite\s*=\s*["']""", RegexOptions.IgnoreCase)]
    private static partial Regex SpriteAssetRegex();

    private bool ApplyTag(ParsedTag tag, StyleStateStack stack, Line line)
    {
        switch (tag.Name.ToLowerInvariant())
        {
            case "b":
                if (tag.IsClosing) 
                    stack.PopBold();
                else 
                    stack.PushBold();
                return true;
            case "i":
                if (tag.IsClosing) 
                    stack.PopItalic();
                else 
                    stack.PushItalic();
                return true;
            case "u":
                // Underline is recognized but not rendered; consumed so the fallback path in Shape() doesn't echo it as text.
                return true;
            case "color":
                if (tag.IsClosing)
                {
                    stack.PopColor();
                    return true; 
                }
                if (!TryParseColor(tag.Value, out var color)) 
                    return false;
                stack.PushColor(color);
                return true;
            case "alpha":
                if (tag.IsClosing) 
                    return true; // </alpha> silently consumed
                if (string.IsNullOrWhiteSpace(tag.Value))
                    return false;
                
                var hexValue = tag.Value;
                if (hexValue.StartsWith('#'))
                    hexValue = hexValue[1..];
                
                if (!byte.TryParse(hexValue, NumberStyles.HexNumber, null, out var a)) 
                    return false;
                
                stack.SetAlpha(a);
                return true;
            case "mark":
                if (tag.IsClosing)
                {
                    stack.PopMark(); 
                    return true;
                }

                if (string.IsNullOrWhiteSpace(tag.Value))
                    return true;
                
                if (!TryParseColor(tag.Value, out var markColor)) 
                    return false;
                
                stack.PushMark(markColor);
                return true;
            case "size":
                if (tag.IsClosing) 
                { 
                    stack.PopSize(); 
                    return true; 
                }
                if (!TryParseSize(tag.Value, stack.CurrentSize, out var size)) 
                    return false;
                stack.PushSize(size);
                return true;
            case "font":
                if (tag.IsClosing)
                {
                    stack.PopFontName();
                    return true;
                }
                if (string.IsNullOrWhiteSpace(tag.Value)) 
                    return false;
                stack.PushFontName(tag.Value);
                return true;
            case "sprite":
            {
                if (tag.IsClosing)
                    return true; // consumed, does nothing

                if (!TryFindSprite(tag, stack.CurrentFontChain, out var spriteFont, out var sprite))
                    return false;

                ShapeSprite(spriteFont, sprite, GetSpriteColor(tag, stack), stack, line);
                return true;
            }
            case "material":
                // bad material tag: consume and ignore
                return true;
            case "align":
                if (tag.IsClosing)
                {
                    stack.PopAlignment();
                    return true;
                }
                if (!Enum.TryParse<TextHorizontalAlignment>(tag.Value, true, out var alignment)) 
                    return false;
                stack.PushAlignment(alignment);
                return true;
            case "pos":
            {
                if (tag.IsClosing)
                    return true; // </pos> does nothing, consumed
                
                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Percent:
                        return true; // consumed but ignored
                    case Unit.Em:
                        line.CursorX = value * stack.CurrentSize;
                        return true;
                    default:
                        line.CursorX = ToEmSize(value);
                        return true;
                }
            }
            case "space":
            {
                if (tag.IsClosing)
                    return true; // consumed, does nothing
                
                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Percent:
                        return true; // consumed but ignored
                    case Unit.Em:
                        line.CursorX += value * stack.CurrentSize; 
                        return true;
                    default:
                        line.CursorX += ToEmSize(value); 
                        return true;
                }
            }
            case "rotate":
            {
                if (tag.IsClosing)
                {
                    stack.ClearTransform();
                    return true;
                }

                if (!TryParseUnitFloat(tag.Value, out var value, out _))
                    return false;
                
                var radians = MathF.PI * value / 180f;
                stack.SetTransform(new GlyphTransform(1f, radians));
                return true;
            }
            case "cspace":
            {
                if (tag.IsClosing)
                {
                    line.CursorX -= stack.CurrentCSpace;
                    stack.PopCSpace();
                    return true;
                }
                
                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Em:
                        stack.PushCSpace(value * stack.CurrentSize);
                        return true;
                    default:
                        stack.PushCSpace(ToEmSize(value));
                        return true;
                }
            }
            case "mspace":
            {
                if (tag.IsClosing)
                {
                    stack.PopMSpace();
                    return true;
                }

                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Em:
                        stack.PushMSpace(value * stack.CurrentSize);
                        return true;
                    default:
                        stack.PushMSpace(ToEmSize(value));
                        return true;
                }
            }
            case "voffset":
            {
                if (tag.IsClosing)
                {
                    stack.PopVOffset();
                    return true;
                }

                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Em:
                        stack.PushVOffset(value * stack.CurrentSize);
                        return true;
                    default:
                        stack.PushVOffset(ToEmSize(value));
                        return true;
                }
            }
            case "line-height":
            {
                if (tag.IsClosing)
                {
                    stack.ClearLineHeight(); 
                    return true; 
                }
                
                if (!TryParseUnitFloat(tag.Value, out var value, out var unit))
                    return false;

                switch (unit)
                {
                    case Unit.Percent:
                        stack.SetLineHeight(stack.CurrentFont.Metrics.LineHeight * stack.CurrentSize * (value / 100f)); 
                        return true;
                    case Unit.Em:
                        stack.SetLineHeight(value * stack.CurrentSize); 
                        return true;
                    default:
                        stack.SetLineHeight(ToEmSize(value)); 
                        return true;
                }
            }
            case "uppercase":
            case "allcaps":
                if (tag.IsClosing)
                {
                    stack.PopTextTransform(); 
                    return true; 
                }
                stack.PushTextTransform(TextTransform.UpperCase);
                return true;
            case "lowercase":
                if (tag.IsClosing)
                {
                    stack.PopTextTransform(); 
                    return true; 
                }
                stack.PushTextTransform(TextTransform.LowerCase);
                return true;
            case "smallcaps":
                if (tag.IsClosing) 
                { 
                    stack.PopTextTransform(); 
                    return true; 
                }
                stack.PushTextTransform(TextTransform.SmallCaps);
                return true;
            case "scale":
                if (tag.IsClosing)
                {
                    stack.ClearTransform();
                    return true;
                }
                if (!float.TryParse(tag.Value, out var scale)) 
                    return false;
                stack.SetTransform(new GlyphTransform(scale, 0f));
                return true;
            default:
                return false;
        }
    }
    
    /// <summary>A sprite keeps its own colours, as in TextMeshPro, unless the tag says <c>tint=1</c> (then the text's colour multiplies them) or
    /// gives a <c>color</c>. It follows the text's alpha.</summary>
    private static Color GetSpriteColor(ParsedTag tag, StyleStateStack stack)
    {
        var current = stack.CurrentColor;

        if (tag.Attributes.TryGetValue("color", out var colorText) && TryParseColor(colorText, out var color))
            return new Color(color.R, color.G, color.B, Math.Min(color.A, current.A));

        if (tag.Attributes.TryGetValue("tint", out var tint) && (tint == "1" || tint.Equals("true", StringComparison.OrdinalIgnoreCase)))
            return current;

        return new Color(255, 255, 255, current.A);
    }

    private bool TryParseSize(string? value, float currentSize, out float size)
    {
        size = currentSize;
        
        if (string.IsNullOrWhiteSpace(value))
            return false;

        if (value.EndsWith('%') && float.TryParse(value[..^1], out var pct))
        {
            size = pct / 100f;
            return true;
        }

        if (value.EndsWith("em") && float.TryParse(value[..^2], out var em))
        {
            size = em;
            return true;
        }
        
        if (value.EndsWith("px") && float.TryParse(value[..^2], out var px))
        {
            size = ToEmSize(px);
            return true;
        }

        if (value.StartsWith('+') && float.TryParse(value[1..], out var add))
        {
            size = ToEmSize(unitsPerEm + add);
            return true;
        }

        if (value.StartsWith('-') && float.TryParse(value[1..], out var sub))
        {
            size = ToEmSize(unitsPerEm - sub);
            return true;
        }

        if (float.TryParse(value, out var abs))
        {
            size = ToEmSize(abs);
            return true;
        }

        return false;
    }

    private float ToEmSize(float pxSize)
        => pxSize / unitsPerEm;
    
    private static void FinishLine(StyleStateStack stack, Line line, ref float cursorY)
    {
        float lineHeight;
        
        if (line.Glyphs.Count == 0)
        {
            lineHeight = stack.CurrentFont.Metrics.LineHeight * stack.CurrentSize;
            line.MaxAscender = stack.CurrentFont.Metrics.Ascender * stack.CurrentSize;
            line.MinDescender = stack.CurrentFont.Metrics.Descender * stack.CurrentSize;
            line.BaselineY = cursorY - line.MaxAscender;
            cursorY -= lineHeight;
            return;
        }
        
        lineHeight = line.DominantLineHeight > 0f ? line.DominantLineHeight : (line.MaxAscender - line.MinDescender);
        var lineWidth = line.CursorX - stack.CurrentCSpace;

        var offsetX = float.Lerp(0f, -lineWidth, (int)line.LastAlignment * 0.5f); // in case we need fractional alignment later...

        var baseline = cursorY - line.MaxAscender;
        line.BaselineY = baseline;

        foreach (var g in line.Glyphs)
            g.Position += new Vector2(offsetX, baseline);
        
        cursorY -= lineHeight;
    }

    private static bool TryParseColor(string hex, out Color color)
    {
        color = default;
        
        if (string.IsNullOrWhiteSpace(hex))
            return false;
        
        if (KnownColors.TryGetValue(hex, out color))
            return true;
        
        if (hex.StartsWith('#'))
            hex = hex[1..];
        
        if (hex.Length != 3 && hex.Length != 4 && hex.Length != 6 && hex.Length != 8)
            return false;
        
        if (hex.Length == 3 || hex.Length == 4)
            hex = string.Concat(hex.Select(c => new string(c, 2)));
        
        if (!Color.TryParseHex(hex[..6], out color))
            return false;

        if (hex.Length == 8)
        {
            if (!byte.TryParse(hex[6..8], NumberStyles.HexNumber, null, out var a))
                return false;
            color.A = a;
        }
        
        return true;
    }
    
    private static bool TryParseUnitFloat(string? str, out float value, out Unit unit)
    {
        value = 0f;
        unit = Unit.None;
    
        if (string.IsNullOrWhiteSpace(str))
            return false;
    
        var i = 0;
        if (i < str.Length && (str[i] == '+' || str[i] == '-')) i++;
        while (i < str.Length && (char.IsDigit(str[i]) || str[i] == '.')) i++;

        if (i == 0 || (i == 1 && (str[0] == '+' || str[0] == '-')))
            value = str[0] == '-' ? -1f : 1f;
        else if (!float.TryParse(str[..i], NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return false;
    
        // detect unit suffix
        // TMP stops at first char of suffix, so 'e' alone = em, 'p' alone = px
        if (i >= str.Length || str[i] == ' ')
        {
            unit = Unit.None;
            return true;
        } // default

        if (str[i] == '%')
        {
            unit = Unit.Percent;
            return true;
        }

        if (str[i] == 'e')
        {
            unit = Unit.Em;      
            return true;
        } // em or "en" or whatever

        if (str[i] == 'p')
        {
            unit = Unit.Px;      
            return true;
        } // px or "pt" or...
    
        // unrecognized suffix: keep the number with the default unit, as TMP ignores garbage
        unit = Unit.None;
        return true;
    }
}