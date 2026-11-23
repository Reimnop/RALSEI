# Tmpx

> TextMeshPro Extended

Emulates TextMeshPro, using Eric Lengyel's [Slug Algorithm](https://terathon.com/blog/decade-slug.html) as primary rendering method.

## Sprites

`<sprite>` puts a vector picture in the text, drawn like a glyph and as sharp at any size:

| Tag | Picks |
|---|---|
| `<sprite=3>` | the sprite with index 3 of the font's default sprite asset |
| `<sprite name="heart">` | a sprite of the default asset, by name |
| `<sprite="xbox" name="west">` | a sprite of another asset |
| `<sprite="xbox" index=3>` | the same, by index |

A sprite keeps its own colours. `tint=1` multiplies them with the text's colour, `color=#RRGGBB` with a colour of its own, and it follows the text's alpha. Like TextMeshPro, it is sized by the ascender of the font the text is set in, and it counts towards the height of its line. A tag that names no sprite is shown as text.

Sprites live in a font's `SpriteMap` (a `.tmpx` file with sprites and no glyphs is a sprite font), and are found through the fonts of the text's fallback chain, as glyphs are. A sprite is a stack of shapes, each in one colour, the first at the bottom. `Tmpx.Common.SpriteKeys` has the keys they are stored under.

### The bundled sprites

`Sprites/Icons` holds the sprite assets of a game made with TextMeshPro (controller buttons, keys and some icons) traced into SVG, and `Sprites-Regular.tmpx` in the resources is made from them. Neither is a thing to edit by hand; to make them again:

```bash
pip install UnityPy TypeTreeGeneratorAPI pillow numpy scipy potracer
python Tmpx.Generator/extract_tmp_sprites.py --game "<the game's folder>" --out Sprites/Icons
dotnet run --project Tmpx.Generator -- sprites -i Sprites/Icons/manifest.json -fn Sprites -da default     -o ../Ralsei.Resources.Compressed/Resources/Fonts/Sprites-Regular.tmpx
dotnet run --project Tmpx.Generator -- sprites -i Sprites/Icons/manifest.json -fn Sprites -da default --raw     -o ../Ralsei.Resources.Raw/Resources/Fonts/Sprites-Regular.tmpx
```

The extractor leaves out TextMeshPro's own stock assets (the emojis, the Unity logo and the boxed digits). `sprites` reads any manifest of the same shape, so other SVG icon sets can be made into sprite fonts the same way (paths of absolute `M`, `L`, `C` and `Z`).

## Fonts

A font's `Metrics.SpacingOffset` (the generator's `--spacing-offset`, in ems) is added to the advance of each of its glyphs, as TextMeshPro's "normal spacing offset" of a font asset is (that one is in hundredths of an em, so `-10` is `-0.1`). `--italic-shear` sets how far glyphs lean when made italic (`--fake-italic` leans 0.21; TextMeshPro 0.35), and `--italic-padding` leans them about their quad as TextMeshPro does.

The default font, which SWAG's `NotoMono` is made to match, is Noto Mono with a spacing offset of -0.1, bold from Noto Sans Bold and italic by shearing, as in the TextMeshPro font asset it follows. `generate_noto_mono.sh` makes the three Noto Mono files from `noto-mono-latin-400-normal.ttf` with the settings of that font asset.
