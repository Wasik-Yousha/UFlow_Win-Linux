#!/usr/bin/env bash
# Builds dist/UFlow-linux-x64.tar.gz: the self-contained single-file binary,
# its icon and the one-time permission script. Used by CI and for local tests.
set -euo pipefail
cd "$(dirname "$0")/.."
OUT="${1:-dist}"
echo "dotnet SDK $(dotnet --version)"   # global.json pins 8.0.x
rm -rf "$OUT/UFlow" && mkdir -p "$OUT/UFlow"
dotnet publish src/UFlow/UFlow.csproj -c Release -r linux-x64 --self-contained true \
  -p:DebugType=None -p:DebugSymbols=false -o "$OUT/UFlow"
cp scripts/linux-setup.sh "$OUT/UFlow/"
cp Assets/icons/UFlow-256.png "$OUT/UFlow/uflow.png"
cp LICENSE "$OUT/UFlow/"
# The installer and the updater copy only these files, so every native must be
# bundled inside the binary. A newer SDK has left them loose under runtimes/.
extra="$(cd "$OUT/UFlow" && ls -A | grep -vxE 'UFlow|linux-setup\.sh|uflow\.png|LICENSE' || true)"
[ -z "$extra" ] || { echo "package has files outside the single binary:" >&2; echo "$extra" >&2; exit 1; }
tar -czf "$OUT/UFlow-linux-x64.tar.gz" -C "$OUT" UFlow
echo "$OUT/UFlow-linux-x64.tar.gz"
