#!/bin/bash
# Builds the dual-version mod folder: one SpireAdvisor.dll (loader/) that starts impl/v111 on the stable branch
# (game v0.111.1) or impl/v115 on the beta branch (game v0.115.0).
# Needs refs111/ (v0.111.1) and refs115/ (v0.115.0) filled as described in refs/README.md.
# VERSIONS="111 114 115" also builds impl/v114 from refs/ (v0.114.0).
# usage: ./build-dual.sh <output-dir>      -> <output-dir>/SpireAdvisor/{SpireAdvisor.dll,SpireAdvisor.json,impl/...}
set -euo pipefail
cd "$(dirname "$0")"
out="${1:?output directory}"
dst="$out/SpireAdvisor"
tmp="$out/.build"
w() { if command -v cygpath >/dev/null; then cygpath -w "$1"; else echo "$1"; fi; }
b() { dotnet build "$1" -c Release -nodeReuse:false -p:UseSharedCompilation=false "${@:2}" | grep -E ' error |오류 [0-9]|Error\(s\)' || true; }
versions="${VERSIONS:-111 115}"
for v in $versions; do mkdir -p "$dst/impl/v$v"; done
mkdir -p "$tmp"
for v in $versions; do
  b SpireAdvisor.csproj -p:Sts2Target=$v -p:DualImpl=true -o "$(w "$tmp/out$v")" -p:IntermediateOutputPath="$(w "$tmp/obj$v")\\"
  cp "$tmp/out$v/SpireAdvisor.Impl.dll" "$dst/impl/v$v/"
done
b loader/SpireAdvisor.Loader.csproj -o "$(w "$tmp/outloader")" -p:IntermediateOutputPath="$(w "$tmp/objloader")\\"
cp "$tmp/outloader/SpireAdvisor.dll" "$dst/"
sed -e 's/"min_game_version": "0.114.0"/"min_game_version": "0.111.1"/' -e 's/(v0.114.0)/(v0.111.1 \/ v0.115.0)/' SpireAdvisor.json > "$dst/SpireAdvisor.json"
rm -rf loader/obj loader/bin
ls -la "$dst" "$dst"/impl/*
