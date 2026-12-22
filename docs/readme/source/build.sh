#!/usr/bin/env bash
# Regenerates the README hero and screenshots (docs/readme/*.webp) from the design boards.
# Needs google-chrome and ImageMagick 7. Run from anywhere:
#   bash docs/readme/source/build.sh              everything
#   bash docs/readme/source/build.sh themes main  only these images (names as in "pairs", plus themes and hero)
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
repo=$(cd "$here/../../.." && pwd)
out="$repo/docs/readme"
work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
only=" $* "
wanted() { [[ $only == "  " || $only == *" $1 "* ]]; }

shot() { # <html> <png> <width,height>
  google-chrome --headless=new --disable-gpu --hide-scrollbars --allow-file-access-from-files \
    --force-device-scale-factor=2 --window-size="$3" --screenshot="$2" "file://$1" >/dev/null 2>&1
}

mkdir -p "$work/boards" "$work/render" "$work/win"
python3 -I "$here/prepare-boards.py" "$repo/docs/design-files/avadm-boards-html-and-themes/html" \
  "$work/boards" "$repo/src/AvaDM.UI/Assets/Fonts"

# name in README : dark board : light board
pairs="main:Main:Frost add-download:AddDownload:AddDownloadLight import:ImportDownloads:ImportDownloadsLight
drop:Drop:DropLight scheduler:Scheduler:SchedulerLight speed-limit:SpeedLimit:SpeedLimitLight
when-finished:Countdown:CountdownLight appearance:SettingsAppearance:SettingsAppearanceLight
theme-designer:ThemeDesigner:ThemeDesignerLight"
for p in $pairs; do
  IFS=: read -r name dark light <<<"$p"
  wanted "$name" || continue
  for b in "$dark" "$light"; do shot "$work/boards/$b.dc.html" "$work/render/$b.png" 1240,820; done
  magick "$work/render/$dark.png" -resize 1600x -quality 88 "$out/$name-dark.webp"
  magick "$work/render/$light.png" -resize 1600x -quality 88 "$out/$name-light.webp"
done

# The same window in the four built-in themes, two by two.
if wanted themes; then
  for b in Main Frost MainCherry MainGrape; do
    shot "$work/boards/$b.dc.html" "$work/render/$b.png" 1240,820
    magick "$work/render/$b.png" -resize 1000x -alpha set \
      \( +clone -alpha transparent -fill white -draw "roundrectangle 0,0 999,660 24,24" \) \
      -compose DstIn -composite "PNG32:$work/win/theme-$b.png"
  done
  magick montage "$work/win/theme-"{Main,Frost,MainCherry,MainGrape}.png -background none -tile 2x2 -geometry +10+10 "PNG32:$work/win/themes.png"
  magick "$work/win/themes.png" -quality 88 "$out/themes.webp"
fi

wanted hero || { echo "Wrote $out"; exit 0; }

# Hero: the two Main windows cut out of their wallpaper (1120x740 window at 60,40 in a 1240x820 board).
for b in Main Frost; do
  shot "$work/boards/$b.dc.html" "$work/render/$b.png" 1240,820
  magick "$work/render/$b.png" -crop 2240x1480+120+80 +repage -alpha set \
    \( -size 2240x1480 xc:none -fill white -draw "roundrectangle 0,0 2239,1479 28,28" \) \
    -compose DstIn -composite "PNG32:$work/win/$b.png"
done
sed "s#ASSETS/#file://$repo/src/AvaDM.UI/Assets/#g" "$here/hero.html" > "$work/hero.html"
shot "$work/hero.html" "$work/hero.png" 1280,640
magick "$work/hero.png" -quality 90 "$out/hero.webp"
magick "$work/hero.png" -quality 92 "$out/social-preview.jpg"
echo "Wrote $out"
