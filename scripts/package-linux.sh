#!/usr/bin/env bash
# Builds dist/UFlow-linux-x64.tar.gz: the self-contained single-file binary,
# its icon and the one-time permission script. Used by CI and for local tests.
set -euo pipefail
cd "$(dirname "$0")/.."
OUT="${1:-dist}"
rm -rf "$OUT/UFlow" && mkdir -p "$OUT/UFlow"
dotnet publish src/UFlow/UFlow.csproj -c Release -r linux-x64 --self-contained true \
  -p:DebugType=None -p:DebugSymbols=false -o "$OUT/UFlow"
cp scripts/linux-setup.sh "$OUT/UFlow/"
cp Assets/icons/UFlow-256.png "$OUT/UFlow/uflow.png"
cp LICENSE "$OUT/UFlow/"
tar -czf "$OUT/UFlow-linux-x64.tar.gz" -C "$OUT" UFlow
echo "$OUT/UFlow-linux-x64.tar.gz"
