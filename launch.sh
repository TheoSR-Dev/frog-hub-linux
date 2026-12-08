#!/usr/bin/env bash
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
BIN_PATH="$SCRIPT_DIR/publish/linux-x64/FROG"

if [[ ! -x "$BIN_PATH" ]]; then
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

exec "$BIN_PATH" "$@"
