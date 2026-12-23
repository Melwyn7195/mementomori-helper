#!/usr/bin/env bash
# Standalone Reroll builds (embedded WebUI, no .NET install needed) -> release/MementoMori-Reroll-<rid>.exe
# Usage: [VERSION=v1.2.3] ./build-reroll-release.sh [win-x64 ...]
set -euo pipefail
cd "$(dirname "$0")"
DOTNET=${DOTNET:-$( [ -x ~/.dotnet/dotnet ] && echo ~/.dotnet/dotnet || echo dotnet )}
RIDS=${*:-win-x64}

mkdir -p release
for rid in $RIDS; do
  out="release/reroll-$rid"
  rm -rf "$out"
  "$DOTNET" publish MementoMori.Reroll -c Release -r "$rid" --self-contained \
    -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none ${VERSION:+-p:Version=${VERSION#v}} -o "$out"

  if [[ $rid == win-* ]]; then
    cp "$out/MementoMori.Reroll.exe" "release/MementoMori-Reroll-$rid.exe"
  else
    cp "$out/MementoMori.Reroll" "release/MementoMori-Reroll-$rid"
    chmod +x "release/MementoMori-Reroll-$rid"
  fi
done
ls -lh release/MementoMori-Reroll-*
