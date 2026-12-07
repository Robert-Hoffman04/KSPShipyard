#!/usr/bin/env bash
# Build Release and copy GameData/KSPShipyard to DEST (default: repo-local deploy/ folder,
# mapped into GameData by the shipyard-dev launcher instance). Refuses while KSP is running.
# Also deploys the test-only dev driver to DEVDEST (default deploy/GameData/KSPShipyardDev, mapped
# separately by shipyard-dev; never part of the shipped GameData/KSPShipyard). NODEV=1 skips it.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="${DEST:-$REPO/deploy/GameData/KSPShipyard}"
DEVDEST="${DEVDEST:-$REPO/deploy/GameData/KSPShipyardDev}"

# Match KSP_x64 only as the executable (argv[0]), not as text in other command lines.
KSP_PATTERN='^([^ ]*/)?KSP_x64[^ /]*( |$)'

ksp_running() {
  if command -v flatpak-spawn >/dev/null 2>&1 && flatpak-spawn --host true >/dev/null 2>&1; then
    flatpak-spawn --host pgrep -f "$KSP_PATTERN" >/dev/null 2>&1
  else
    pgrep -f "$KSP_PATTERN" >/dev/null 2>&1
  fi
}

if ksp_running; then
  echo "deploy.sh: KSP is running; refusing to overwrite DLLs. Quit KSP first." >&2
  exit 1
fi

if ! command -v dotnet >/dev/null 2>&1 && [ -x "$HOME/.dotnet/dotnet" ]; then
  export PATH="$HOME/.dotnet:$PATH" DOTNET_ROOT="$HOME/.dotnet"
fi

dotnet build "$REPO/src/KSPShipyard/KSPShipyard.csproj" -c Release
[ "${NODEV:-0}" = 1 ] || dotnet build "$REPO/devdriver/KSPShipyardDev.csproj" -c Release

# Re-check: KSP might have started during the build.
if ksp_running; then
  echo "deploy.sh: KSP started during the build; refusing to copy." >&2
  exit 1
fi

# Dev-only: keep `alwaysImmersive = true` across deploys if the deployed cfg had it (or ALWAYS_IMMERSIVE=1).
# The repo's GameData ships it off.
AI="${ALWAYS_IMMERSIVE:-0}"
grep -qE '^\s*alwaysImmersive\s*=\s*true' "$DEST/KSPShipyard.cfg" 2>/dev/null && AI=1
mkdir -p "$DEST"
rm -rf "${DEST:?}"/*
cp -r "$REPO/GameData/KSPShipyard/." "$DEST/"
if [ "$AI" = 1 ]; then
  awk 'done!=1 && /^KSPSHIPYARD_SETTINGS/ {s=1} {print} s==1 && /^\{/ {print "\talwaysImmersive = true"; s=0; done=1}' \
    "$DEST/KSPShipyard.cfg" > "$DEST/KSPShipyard.cfg.tmp" && mv "$DEST/KSPShipyard.cfg.tmp" "$DEST/KSPShipyard.cfg"
  echo "alwaysImmersive = true kept in the deployed cfg"
fi
echo "Deployed to $DEST"
rm -rf "${DEVDEST:?}"
mkdir -p "$DEVDEST"   # the instance maps this folder, so keep it even when empty
if [ "${NODEV:-0}" != 1 ]; then
  mkdir -p "$DEVDEST/Plugins"
  cp "$REPO/devdriver/bin/Release/KSPShipyardDev.dll" "$DEVDEST/Plugins/"
  cp "$REPO/devdriver/GameData/"*.cfg "$DEVDEST/"   # test-only part configs (M4c B9 test tank)
  echo "Deployed dev driver to $DEVDEST"
fi
