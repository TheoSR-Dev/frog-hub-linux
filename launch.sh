#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_PATH="$SCRIPT_DIR/publish/linux-x64/FROG"

FORCE_REBUILD=0
PASS_ARGS=()
for arg in "$@"; do
  if [[ "$arg" == "--rebuild" ]]; then
    FORCE_REBUILD=1
  else
    PASS_ARGS+=("$arg")
  fi
done

NEEDS_BUILD=0
if [[ "$FORCE_REBUILD" -eq 1 || ! -x "$BIN_PATH" ]]; then
  NEEDS_BUILD=1
elif [[ -n "$(find "$SCRIPT_DIR" -maxdepth 3 \( -name '*.cs' -o -name '*.axaml' -o -name '*.csproj' \) -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*/tests/*' -newer "$BIN_PATH" -print -quit 2>/dev/null)" ]]; then
  NEEDS_BUILD=1
fi

if [[ "$NEEDS_BUILD" -eq 1 ]]; then
  echo "Publication de FROG (linux-x64)..."
  dotnet publish "$SCRIPT_DIR/FrogHub.csproj" \
    -c Release \
    -r linux-x64 \
    --no-self-contained \
    -p:PublishSingleFile=true \
    -p:IncludeNativeLibrariesForSelfExtract=true \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -o "$SCRIPT_DIR/publish/linux-x64"
fi

exec "$BIN_PATH" "${PASS_ARGS[@]}"
