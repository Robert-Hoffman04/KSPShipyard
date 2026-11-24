#!/usr/bin/env bash
# Build Release and copy GameData/KSPShipyard to DEST (default: repo-local deploy/ folder,
# mapped into GameData by the shipyard-dev launcher instance). Refuses while KSP is running.
set -euo pipefail
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
DEST="${DEST:-$REPO/deploy/GameData/KSPShipyard}"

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

# Re-check: KSP might have started during the build.
if ksp_running; then
  echo "deploy.sh: KSP started during the build; refusing to copy." >&2
  exit 1
fi

mkdir -p "$DEST"
rm -rf "${DEST:?}"/*
cp -r "$REPO/GameData/KSPShipyard/." "$DEST/"
echo "Deployed to $DEST"
