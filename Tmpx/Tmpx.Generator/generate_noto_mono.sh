#!/usr/bin/env bash
# Regenerates the Noto Mono fonts (Regular, Italic, BoldItalic) the way the TextMeshPro font asset that SWAG follows sets them up,
# from noto-mono-latin-400-normal.ttf.
#
#   generate_noto_mono.sh <Tmpx.Generator> <noto-mono ttf> <output dir>...
#
# What that Noto Mono font asset does, and what is passed for it:
#   - spacing offset -10 (hundredths of an em): every character is 0.1 em tighter        --spacing-offset -0.1
#   - italic style 35: glyphs lean by 0.35, about their quad, whose padding is 8 / 108 em --italic-shear 0.35 --italic-padding 0.0740741
#   - bold has its own font (Noto Sans Bold, see FontService), so a bold italic is the font made bold on the spot,
#     which TextMeshPro spaces 7 hundredths wider                                            --spacing-offset -0.03
set -euo pipefail

generator=$1
ttf=$2
shift 2

range=U+0020-U+007E
for out in "$@"; do
    mkdir -p "$out"
    raw=()
    [[ $out == *Raw* ]] && raw=(--raw)  # the WASM build reads its fonts uncompressed
    "$generator" -i "$ttf" -o "$out/NotoMono-Regular.tmpx" -c "$range" -sn Regular --spacing-offset -0.1 "${raw[@]}"
    "$generator" -i "$ttf" -o "$out/NotoMono-Italic.tmpx" -c "$range" -sn Italic --spacing-offset -0.1 --italic-shear 0.35 --italic-padding 0.0740741 "${raw[@]}"
    "$generator" -i "$ttf" -o "$out/NotoMono-BoldItalic.tmpx" -c "$range" -sn BoldItalic -fb --spacing-offset -0.03 --italic-shear 0.35 --italic-padding 0.0740741 "${raw[@]}"
done
