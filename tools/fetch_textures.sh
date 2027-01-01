#!/usr/bin/env bash
# gfx v3 phase 3: download CC0 PBR sets from ambientCG, pack them, delete the zips and raw maps.
# Needs curl, python (zip extraction) and ffmpeg on PATH. Output (committed, Git LFS):
#   Mottainai/Assets/_Mottainai/Resources/Textures/PBR/terrain_{albedo,normal,mask}.jpg  (4 layers stacked: grass, earth, sand, rock)
#   Mottainai/Assets/_Mottainai/Resources/Textures/PBR/kit_{albedo,normal,mask}.jpg      (6 layers: bark, wood, metal, paint, plastic, rubber)
#   .../PBR/library.json  (mean colour per set, used to tint textures by the design palette)
# mask = R ambient occlusion, G roughness, B height (terrain) or metalness (metals). Sizes: terrain 2K per layer
# (Low gets 1K through the "World" mipmap limit group), masks 1K, kit 1K. No 4K anywhere.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
SRC="$ROOT/Builds/texsrc"; OUT="$ROOT/Mottainai/Assets/_Mottainai/Resources/Textures/PBR"
mkdir -p "$SRC" "$OUT"
TERRAIN=(Grass004 Ground110 Ground097 Rock020)
PROPS=("bark:Bark012" "wood:Wood097" "metal:Metal009" "paint:PaintedMetal004" "plastic:Plastic010" "rubber:Rubber004")

fetch() { # id res -> $SRC/id/{Color,NormalGL,Roughness,AmbientOcclusion,Displacement,Metalness}.jpg
  local id=$1 res=$2 zip="$SRC/$1_$2.zip"
  [ -f "$SRC/$id/Color.jpg" ] && return 0
  echo "download $id $res"
  curl -sSfL -m 600 -o "$zip" "https://ambientcg.com/get?file=${id}_${res}-JPG.zip"
  python -I - "$zip" "$SRC/$id" <<'EOF'
import sys, zipfile, os
z = zipfile.ZipFile(sys.argv[1]); os.makedirs(sys.argv[2], exist_ok=True)
for n in z.namelist():
    for k in ("Color", "NormalGL", "Roughness", "AmbientOcclusion", "Displacement", "Metalness"):
        if n.endswith("_" + k + ".jpg"):
            open(os.path.join(sys.argv[2], k + ".jpg"), "wb").write(z.read(n))
EOF
  rm -f "$zip"
}

img() { local f="$1" s=$2; [ -f "$f" ] && echo "-i $f" || echo "-f lavfi -i color=c=$3:s=${s}x${s}"; }
FF="ffmpeg -loglevel error -y"

# ---- terrain: 4 layers stacked vertically (texture array slices) ----
for id in "${TERRAIN[@]}"; do fetch "$id" 2K; done
alb=(); nrm=(); msk=()
for id in "${TERRAIN[@]}"; do d="$SRC/$id"
  $FF -i "$d/Color.jpg" -vf scale=2048:2048 "$d/a.png"
  $FF -i "$d/NormalGL.jpg" -vf scale=2048:2048 "$d/n.png"
  $FF $(img "$d/AmbientOcclusion.jpg" 1024 white) $(img "$d/Roughness.jpg" 1024 gray) $(img "$d/Displacement.jpg" 1024 gray) \
    -filter_complex "[0]scale=1024:1024,format=gray[r];[1]scale=1024:1024,format=gray[g];[2]scale=1024:1024,format=gray[b];[g][b][r]mergeplanes=0x001020:gbrp" "$d/m.png"
  alb+=(-i "$d/a.png"); nrm+=(-i "$d/n.png"); msk+=(-i "$d/m.png")
done
$FF "${alb[@]}" -filter_complex vstack=inputs=4 -q:v 2 -pix_fmt yuvj444p "$OUT/terrain_albedo.jpg"
$FF "${nrm[@]}" -filter_complex vstack=inputs=4 -q:v 2 -pix_fmt yuvj444p "$OUT/terrain_normal.jpg"
$FF "${msk[@]}" -filter_complex vstack=inputs=4 -q:v 2 -pix_fmt yuvj444p "$OUT/terrain_mask.jpg"

# ---- props: 6 layers stacked vertically at 1K (kit texture array) ----
alb=(); nrm=(); msk=()
for p in "${PROPS[@]}"; do id=${p##*:}; fetch "$id" 1K; d="$SRC/$id"
  blue=$([ -f "$d/Metalness.jpg" ] && echo "$d/Metalness.jpg" || echo "$d/Displacement.jpg")
  $FF -i "$d/Color.jpg" -vf scale=1024:1024 "$d/a.png"
  $FF -i "$d/NormalGL.jpg" -vf scale=1024:1024 "$d/n.png"
  $FF $(img "$d/AmbientOcclusion.jpg" 1024 white) $(img "$d/Roughness.jpg" 1024 gray) $(img "$blue" 1024 black) \
    -filter_complex "[0]scale=1024:1024,format=gray[r];[1]scale=1024:1024,format=gray[g];[2]scale=1024:1024,format=gray[b];[g][b][r]mergeplanes=0x001020:gbrp" "$d/m.png"
  alb+=(-i "$d/a.png"); nrm+=(-i "$d/n.png"); msk+=(-i "$d/m.png")
done
$FF "${alb[@]}" -filter_complex vstack=inputs=${#PROPS[@]} -q:v 2 -pix_fmt yuvj444p "$OUT/kit_albedo.jpg"
$FF "${nrm[@]}" -filter_complex vstack=inputs=${#PROPS[@]} -q:v 2 -pix_fmt yuvj444p "$OUT/kit_normal.jpg"
$FF "${msk[@]}" -filter_complex vstack=inputs=${#PROPS[@]} -q:v 2 -pix_fmt yuvj444p "$OUT/kit_mask.jpg"

# ---- mean colour per layer (palette tinting), sRGB 0..1 ----
mean() { $FF -i "$1" -vf scale=1:1:flags=area -f rawvideo -pix_fmt rgb24 - | od -An -tu1 | awk '{printf "[%.4f,%.4f,%.4f]", $1/255, $2/255, $3/255}'; }
{
  echo "{"
  i=0; for id in "${TERRAIN[@]}"; do echo "  \"terrain$i\": $(mean "$SRC/$id/a.png"),"; i=$((i+1)); done
  n=${#PROPS[@]}; k=0
  for p in "${PROPS[@]}"; do sep=$([ $((k+1)) -lt $n ] && echo "," || echo ""); echo "  \"kit$k\": $(mean "$SRC/${p##*:}/a.png")$sep"; k=$((k+1)); done
  echo "}"
} > "$OUT/library.json"

# ---- credits + cleanup (zips are already gone; raw maps removed too) ----
{
  echo "# PBR texture sets (CC0, ambientCG.com)"
  for id in "${TERRAIN[@]}"; do echo "- terrain: $id (2K) https://ambientcg.com/view?id=$id"; done
  for p in "${PROPS[@]}"; do echo "- kit ${p%%:*}: ${p##*:} (1K) https://ambientcg.com/view?id=${p##*:}"; done
} > "$OUT/CREDITS.md"
rm -rf "$SRC"
du -ch "$OUT"/*.jpg | tail -1
