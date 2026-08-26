#!/usr/bin/env bash
# Cross-compile UFlow from the dev machine (macOS/Linux) into a SINGLE exe.
# Keeps the .NET SDK + NuGet cache inside the workspace (.tools/, .nuget/).
# Usage: scripts/make-handoff.sh [version-tag]   (default v0.3.0-phase2)
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh
TAG="${1:-v0.3.0-phase2}"

echo "== tests =="
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj -v q

echo "== publish single-file win-x64 =="
STAGE="$(mktemp -d)"
dotnet publish src/UFlow/UFlow.csproj -c Release -r win-x64 \
  --self-contained true -p:DebugType=None -p:DebugSymbols=false -o "$STAGE"

echo "== package =="
mkdir -p handoff
rm -f handoff/UFlow-win-x64-*.zip handoff/UFlow-*-win-x64.exe
cp "$STAGE/UFlow.exe" "handoff/UFlow-${TAG#v}-win-x64.exe"
rm -rf "$STAGE"

ls -lh "handoff/UFlow-${TAG#v}-win-x64.exe"
echo "Done: handoff/UFlow-${TAG#v}-win-x64.exe  (single file, ready to run)"
