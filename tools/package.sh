#!/usr/bin/env bash
# Release zip: Release build (no dev driver), then dist/KSPShipyard-<version>.zip holding GameData/KSPShipyard
# plus README, CHANGELOG and LICENSE at the top. Local only: publishes nothing.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
if ! command -v dotnet >/dev/null 2>&1 && [ -x "$HOME/.dotnet/dotnet" ]; then
  export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
fi
dotnet build "$REPO/src/KSPShipyard/KSPShipyard.csproj" -c Release
VER=$(python3 -c "import json,sys;v=json.load(open(sys.argv[1]))['VERSION'];print('%d.%d.%d'%(v['MAJOR'],v['MINOR'],v['PATCH']))" "$REPO/GameData/KSPShipyard/KSPShipyard.version")
STAGE=$(mktemp -d)
trap 'rm -rf "$STAGE"' EXIT
mkdir -p "$STAGE/GameData"
cp -r "$REPO/GameData/KSPShipyard" "$STAGE/GameData/"
find "$STAGE" -name '*.pdb' -delete
cp "$REPO/README.md" "$REPO/CHANGELOG.md" "$REPO/LICENSE" "$STAGE/"
for f in KSPShipyard.dll KSPShipyard.Geometry.dll; do
  [ -f "$STAGE/GameData/KSPShipyard/Plugins/$f" ] || { echo "package.sh: missing Plugins/$f" >&2; exit 1; }
done
for f in scaffold_bottom scaffold_middle scaffold_top scaffold_top_bottom; do
  [ -f "$STAGE/GameData/KSPShipyard/Scaffold/$f.obj" ] || { echo "package.sh: missing Scaffold/$f.obj" >&2; exit 1; }
done
if find "$STAGE" -iname '*Dev*' | grep -q .; then echo "package.sh: dev files in the package" >&2; exit 1; fi
mkdir -p "$REPO/dist"
OUT="$REPO/dist/KSPShipyard-$VER.zip"
rm -f "$OUT"
(cd "$STAGE" && python3 -c "import shutil,sys;shutil.make_archive(sys.argv[1][:-4],'zip','.')" "$OUT")
echo "Packaged $OUT"
python3 -c "import zipfile,sys;[print('  '+n) for n in zipfile.ZipFile(sys.argv[1]).namelist()]" "$OUT"
