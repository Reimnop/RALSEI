"""Extracts the TextMeshPro sprite assets of a Unity game and traces them into SVG.

Reads the sprite assets (a TMP_SpriteAsset's atlas and sprite tables) out of the game's Unity data, cuts each sprite out of
its atlas, and traces it into stacked, single-colour layers of cubic curves. Writes, per sprite, an SVG in the sprite's own
cell, and one manifest.json with the metrics TextMeshPro places the sprite with. The `sprites` command of Tmpx.Generator
turns the output into a .tmpx sprite font. The asset that the game's TMP Settings has as its default sprite asset is named
"default", which is what `sprites --default-asset` is given.

    pip install UnityPy TypeTreeGeneratorAPI pillow numpy scipy potracer
    python extract_tmp_sprites.py --game "<the game's folder>" --out ../Sprites/Icons

Left out on purpose: "Default Sprite Asset" (emojis, Unity logo) and "DropCap Numbers" (boxed digits), which are TextMeshPro's
own stock assets.
"""

import argparse
import glob
import json
import os
import re

import numpy as np
import potrace
import UnityPy
from PIL import Image
from scipy import ndimage
from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator

SKIPPED_ASSETS = {"Default Sprite Asset", "DropCap Numbers"}
UPSCALE = 8  # sprites are cut out at this multiple of the atlas resolution before tracing
MIN_COLOR_SHARE = 0.01  # a colour needs this share of a sprite's opaque pixels to get a layer of its own
MIN_COLOR_DISTANCE = 70.0  # colours closer than this (RGB) are one layer
SPECKLE_AREA = 48  # traced regions smaller than this many upscaled pixels are dropped


def load_sprite_assets(game_dir):
    data_dirs = glob.glob(os.path.join(game_dir, "*_Data"))
    if not data_dirs:
        raise SystemExit(f"{game_dir} has no *_Data folder")
    env = UnityPy.load(os.path.join(data_dirs[0], "resources.assets"))
    generator = TypeTreeGenerator(env.objects[0].assets_file.unity_version)
    generator.load_local_game(game_dir)
    env.typetree_generator = generator

    assets = []
    default_path_id = None
    for obj in env.objects:
        if obj.type.name != "MonoBehaviour":
            continue
        try:
            tree = obj.read_typetree()
        except Exception:
            continue
        if not isinstance(tree, dict):
            continue
        if "m_defaultSpriteAsset" in tree:
            default_path_id = tree["m_defaultSpriteAsset"]["m_PathID"]
        elif "m_SpriteCharacterTable" in tree and tree["m_Name"] not in SKIPPED_ASSETS:
            assets.append((obj, tree))

    for obj, tree in assets:
        sheet = obj.assets_file.files[tree["spriteSheet"]["m_PathID"]].read()
        name = "default" if obj.path_id == default_path_id else tree["m_Name"]
        yield name, tree, sheet.image.convert("RGBA")


def cut_sprite(atlas, rect):
    """The sprite's cell, upscaled, as (rgb float array, boolean opaque mask)."""
    height = atlas.size[1]
    x, y, w, h = rect["m_X"], rect["m_Y"], rect["m_Width"], rect["m_Height"]
    cell = atlas.crop((x, height - (y + h), x + w, height - y))  # Unity's atlas rows count from the bottom

    # Upscale premultiplied, so the colour of transparent pixels does not bleed into the edges
    pixels = np.asarray(cell).astype(np.float32) / 255.0
    pixels[..., :3] *= pixels[..., 3:]
    big = Image.fromarray((pixels * 255).round().astype(np.uint8), "RGBA").resize((w * UPSCALE, h * UPSCALE), Image.LANCZOS)
    big = np.asarray(big).astype(np.float32) / 255.0
    alpha = ndimage.gaussian_filter(big[..., 3], sigma=UPSCALE * 0.4)  # the contour is the smooth 50% line of the coverage
    rgb = np.where(alpha[..., None] > 1e-3, big[..., :3] / np.maximum(alpha[..., None], 1e-3), 0.0)
    return np.clip(rgb, 0.0, 1.0).astype(np.float64) * 255.0, alpha > 0.5


def quantize(rgb, opaque):
    """Splits the opaque pixels into a few flat colours: (palette, label map with -1 where transparent)."""
    count = int(opaque.sum())
    labels = np.full(opaque.shape, -1, dtype=np.int32)
    if count == 0:
        return [], labels

    pixels = rgb[opaque]
    keys = (pixels // 8).astype(np.int32)
    packed = keys[:, 0] * 1024 + keys[:, 1] * 32 + keys[:, 2]
    bins, inverse, counts = np.unique(packed, return_inverse=True, return_counts=True)
    means = np.stack([np.bincount(inverse, weights=pixels[:, c]) / counts for c in range(3)], axis=1)

    palette = []
    for i in np.argsort(-counts):
        if counts[i] < MIN_COLOR_SHARE * count:
            break
        if all(np.linalg.norm(means[i] - p) > MIN_COLOR_DISTANCE for p in palette):
            palette.append(means[i])
    if not palette:
        palette.append(means[np.argmax(counts)])
    palette = np.array(palette)

    distance = np.linalg.norm(pixels[:, None, :] - palette[None, :, :], axis=2)
    nearest = distance.argmin(axis=1)
    for c in range(len(palette)):  # settle each colour on the mean of what it got
        if (nearest == c).any():
            palette[c] = pixels[nearest == c].mean(axis=0)

    labels[opaque] = nearest

    # Antialiased edges between two colours land on a third: vote the label map smooth
    votes = np.stack([ndimage.uniform_filter((labels == c).astype(np.float32), size=5) for c in range(len(palette))])
    smoothed = votes.argmax(axis=0).astype(np.int32)
    smoothed[~opaque] = -1
    return [tuple(int(round(v)) for v in p) for p in palette], smoothed


def trace_mask(mask):
    """Traces a boolean mask: a list of closed paths, each a start point and segments of ('L', end) or ('C', c1, c2, end)."""
    paths = []

    # potracer fills the pixels that are false. Its curves come as one flat list, holes included, turning the other way
    plist = potrace.Bitmap(~mask).trace(
        turdsize=SPECKLE_AREA,
        turnpolicy=potrace.POTRACE_TURNPOLICY_MINORITY,
        alphamax=1.0,
        opticurve=True,
        opttolerance=0.6,
    )
    for curve in plist:
        segments = []
        for segment in curve.segments:
            if segment.is_corner:
                segments.append(("L", segment.c))
                segments.append(("L", segment.end_point))
            else:
                segments.append(("C", segment.c1, segment.c2, segment.end_point))
        paths.append((curve.start_point, segments))
    return paths


def fmt(value):
    text = f"{value / UPSCALE:.3f}".rstrip("0").rstrip(".")
    return text if text not in ("", "-0") else "0"


def point(p):
    return f"{fmt(p.x)} {fmt(p.y)}"


def path_data(paths):
    parts = []
    for start, segments in paths:
        parts.append(f"M{point(start)}")
        for segment in segments:
            if segment[0] == "L":
                parts.append(f"L{point(segment[1])}")
            else:
                parts.append(f"C{point(segment[1])} {point(segment[2])} {point(segment[3])}")
        parts.append("Z")
    return "".join(parts)


def trace_sprite(rgb, opaque):
    """Stacked layers, bottom first: each layer holds its own pixels and everything above it, so layers need no holes to fit."""
    palette, labels = quantize(rgb, opaque)
    if not palette:
        return []

    areas = [int((labels == c).sum()) for c in range(len(palette))]
    order = sorted(range(len(palette)), key=lambda c: -areas[c])  # the biggest colour lies at the bottom
    layers = []
    for rank, c in enumerate(order):
        above = [o for o in order[rank + 1:]]
        mask = np.isin(labels, [c] + above)
        paths = trace_mask(mask)
        if paths:
            layers.append((palette[c], paths))
    return layers


def write_svg(path, size, layers):
    body = "".join(
        f'<path fill="#{r:02X}{g:02X}{b:02X}" d="{path_data(paths)}"/>' for (r, g, b), paths in layers
    )
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {size[0]} {size[1]}">{body}</svg>\n')


def file_name(text):
    return re.sub(r"[^A-Za-z0-9_.-]+", "_", text)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--game", required=True, help="the game's install folder")
    parser.add_argument("--out", required=True, help="where the SVGs and manifest.json go")
    args = parser.parse_args()

    manifest = {"assets": []}
    for asset, tree, atlas in load_sprite_assets(args.game):
        folder = os.path.join(args.out, file_name(asset))
        os.makedirs(folder, exist_ok=True)
        sprites = []
        for index, character in enumerate(tree["m_SpriteCharacterTable"]):
            glyph = tree["m_SpriteGlyphTable"][character["m_GlyphIndex"]]
            rect, metrics = glyph["m_GlyphRect"], glyph["m_Metrics"]
            rgb, opaque = cut_sprite(atlas, rect)
            layers = trace_sprite(rgb, opaque)
            name = character["m_Name"]
            file = f"{file_name(asset)}/{file_name(name)}.svg"
            write_svg(os.path.join(args.out, file), (rect["m_Width"], rect["m_Height"]), layers)
            sprites.append({
                "name": name,
                "index": index,
                "file": file,
                "cellWidth": rect["m_Width"],
                "cellHeight": rect["m_Height"],
                "width": metrics["m_Width"],
                "height": metrics["m_Height"],
                "bearingX": metrics["m_HorizontalBearingX"],
                "bearingY": metrics["m_HorizontalBearingY"],
                "advance": metrics["m_HorizontalAdvance"],
                "scale": float(glyph["m_Scale"]) * float(character["m_Scale"]),
            })
            print(f"{asset}/{name}: {len(layers)} layers")
        manifest["assets"].append({"name": asset, "sprites": sprites})

    with open(os.path.join(args.out, "manifest.json"), "w", encoding="utf-8", newline="\n") as f:
        json.dump(manifest, f, indent=2)
        f.write("\n")


if __name__ == "__main__":
    main()
