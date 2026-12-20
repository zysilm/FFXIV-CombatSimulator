#!/usr/bin/env bash
# Runs the architecture check on the plugin source. Extra arguments are passed on (--max N, --report file, ...).
set -e
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../.." && pwd)"
rt="$(dirname "$(dotnet --list-runtimes | grep '^Microsoft.NETCore.App 10' | tail -1 | sed -E 's/.*\[(.*)\]/\1/')")"
ver="$(dotnet --list-runtimes | grep '^Microsoft.NETCore.App 10' | tail -1 | awk '{print $2}')"
lib="$(ls -d "$HOME/.nuget/packages/advancedragdoll/"*/lib/*/ 2>/dev/null | tail -1)"
[ -d "$repo/CombatSimulator/bin/Release" ] && lib="$repo/CombatSimulator/bin/Release"
dotnet build "$here/ArchCheck.csproj" -c Release -o "$here/bin/out" -v q --nologo >/dev/null
dotnet "$here/bin/out/ArchCheck.dll" "$repo/CombatSimulator" "$here/arch-rules.json" \
  --refs "$rt/Microsoft.NETCore.App/$ver" --refs "$rt/Microsoft.WindowsDesktop.App/$ver" \
  --refs "$APPDATA/XIVLauncher/addon/Hooks/dev" --refs "$lib" "$@" </dev/null
