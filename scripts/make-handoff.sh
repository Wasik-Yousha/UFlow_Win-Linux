#!/usr/bin/env bash
# Cross-compile UFlow from the dev machine (macOS/Linux) into a single file
# per platform: UFlow.exe (win-x64) and UFlow (linux-x64).
# Keeps the .NET SDK + NuGet cache inside the workspace (.tools/, .nuget/).
# Usage: scripts/make-handoff.sh [version-tag]   (default v0.3.0-phase2)
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh
TAG="${1:-v0.3.0-phase2}"

echo "== tests =="
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj -v q

mkdir -p handoff
rm -f handoff/UFlow-win-x64-*.zip handoff/UFlow-*-win-x64.exe handoff/UFlow-*-linux-x64
for RID in win-x64 linux-x64; do
  echo "== publish single-file $RID =="
  STAGE="$(mktemp -d)"
  dotnet publish src/UFlow/UFlow.csproj -c Release -r "$RID" \
    --self-contained true -p:DebugType=None -p:DebugSymbols=false -o "$STAGE"
  if [ "$RID" = win-x64 ]; then OUT="handoff/UFlow-${TAG#v}-win-x64.exe"; cp "$STAGE/UFlow.exe" "$OUT"
  else OUT="handoff/UFlow-${TAG#v}-linux-x64"; cp "$STAGE/UFlow" "$OUT"; fi
  rm -rf "$STAGE"
  ls -lh "$OUT"
done
echo "Done: handoff/UFlow-${TAG#v}-{win-x64.exe,linux-x64}  (single files, ready to run)"
