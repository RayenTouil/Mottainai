#!/usr/bin/env bash
# gfx v3 phase 5: download the CC0 evening HDRI (Poly Haven "hilly_terrain_01_puresky", category sunrise-sunset, 2K max).
# The raw .hdr stays out of git and out of the Unity import: Builds/hdri/ (ignored). SkyBaker derives the committed assets:
#   Resources/Textures/Sky/sky_hdri.exr (sky dome + fog colour), Resources/Generated/SkyReflection.asset (cube),
#   Resources/Generated/sky_profile.json (sun, SH ambient + ground bounce). Rebake: Unity -executeMethod Mottainai.EditorTools.SkyBaker.Bake
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
ID=hilly_terrain_01_puresky; OUT="$ROOT/Builds/hdri"; mkdir -p "$OUT"
F="$OUT/${ID}_2k.hdr"
[ -s "$F" ] || curl -sSfL -m 600 -A "mottainai-asset-fetch/1.0" -o "$F" "https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/2k/${ID}_2k.hdr"
ls -la "$F"
