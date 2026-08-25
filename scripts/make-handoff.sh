#!/usr/bin/env bash
# Cross-compile the Windows build from the dev machine (macOS/Linux).
# Keeps the .NET SDK + NuGet cache inside the workspace (.tools/, .nuget/).
set -euo pipefail
cd "$(dirname "$0")/.."
source scripts/env.sh

echo "== tests =="
dotnet test tests/UFlow.Tests/UFlow.Tests.csproj -v q

echo "== publish win-x64 =="
dotnet publish src/UFlow/UFlow.csproj -c Release -r win-x64 \
  --self-contained true -o handoff/app

echo "== package =="
mkdir -p handoff
( cd handoff && rm -f UFlow-win-x64-phase1.zip && zip -qr UFlow-win-x64-phase1.zip app README.md )

echo "Done: handoff/UFlow-win-x64-phase1.zip"
