#!/usr/bin/env bash
# The offline gates for a refactoring: the same behaviour before and after. One process at a time, at low priority.
#   gates.sh baseline                   record the baseline into $ARCH_BASE (default docs/internal/arch/baseline, a local
#                                       folder that is not versioned: record your own before the first comparison); first
#                                       put the trajectories DeathShots reads into <baseline>/traj (RagdollReplay
#                                       --export-trajectories)
#   gates.sh build|arch|tests|replay    run one group and compare it with the baseline
#   gates.sh all                        all groups
# Options after the group: --il (pure moves: the IL of both builds must be identical), --max N (violations allowed),
# and for tests a list of project names instead of all.
# Nothing is written to CombatSimulator/bin/Release. Results: $ARCH_OUT (default %TEMP%/ArchGates).
here="$(cd "$(dirname "$0")" && pwd)"; repo="$(cd "$here/../.." && pwd)"
tmp="$(cygpath -m "$TEMP")"
BASE="${ARCH_BASE:-$(cygpath -m "$repo")/docs/internal/arch/baseline}"; OUT="${ARCH_OUT:-$tmp/ArchGates}"
REC="$(cygpath -m "$APPDATA")/XIVLauncher/pluginConfigs/CombatSimulator/ragdoll-rec"
group="$1"; shift; il=0; max=; names=()
while [ $# -gt 0 ]; do case "$1" in --il) il=1;; --max) max="$2"; shift;; *) names+=("$1");; esac; shift; done
fail=0; looks=0; bad() { echo "FAIL  $*"; fail=1; }; look() { echo "look  $*"; looks=$((looks+1)); }; ok() { echo "ok    $*"; }
cd "$repo"; mkdir -p "$OUT/tests" "$OUT/replay"
check="$here/bin/out/ArchCheck.dll"
tool() { dotnet build "$here/ArchCheck.csproj" -c Release -o "$here/bin/out" -v q --nologo >/dev/null </dev/null; }
same() { if cmp -s "$BASE/$1" "$OUT/$1"; then ok "$1 identical"; else bad "$1 differs: $(diff "$BASE/$1" "$OUT/$1" | grep -c '^[<>]') lines (diff $BASE/$1 $OUT/$1)"; fi; }

# The IL of a build against the baseline. The only difference let through is the order of field initialisers within one
# constructor (they run in the path order of a partial class's files); "look" when a person must judge that order.
sameil() {
  local word rest n=0; cmp -s "$BASE/il-$1.txt" "$OUT/il-$1.txt" && { ok "il-$1.txt identical"; return; }
  while read -r word rest; do
    n=1; case "$word" in ok|look|bad) $word "il-$1.txt $rest";; *) bad "il-$1.txt $word $rest";; esac
  done < <(dotnet "$check" --il-compare "$BASE/$1/CombatSimulator.dll" "$OUT/$1/CombatSimulator.dll" 2>&1 </dev/null | tr -d "\r")
  [ $n = 1 ] || bad "il-$1.txt: no answer from ArchCheck"
}
# A test's output without what differs from run to run of the same code. Only the number is blanked, the line stays.
# An id 0 means "nothing found" and stays visible.
steady() { # <project> <file>
  local f=(-e "/\.cs\([0-9]+,[0-9]+\): warning [A-Z]+[0-9]+: /d") # compiler output: its order varies, a cached build has none
  case "$1" in
    CombatMathIdentity) f+=(-e "s/^(.{42} *[0-9]+ +[0-9]+) +[0-9]+$/\1 #/");; # the last column: NaN payloads
    Navigation) f+=(-e "s/\b(poly) [1-9][0-9]*/\1 #/g; s/(island piece|on the island) [1-9][0-9]*/\1 #/; s/^(built [0-9]+ triangles in) [0-9]+ ms/\1 #/"
      -e "s/^( *updates over 3 ms after the first second:) [0-9]+ of ([0-9]+), [0-9]+ of them during a GC; [0-9]+ gen-0 GCs/\1 # of \2, # #/"
      -e "/^ *crowd update: mean /s/[0-9.]+ ms/#/g");;
    RagdollHullFit) f+=(-e "s/read [0-9]+ ms, fit [0-9]+ ms/read #, fit #/; /^Cost per physics step /s/[0-9.]+ us/#/g");;
    NpcWeaponBlocks) f+=(-e "/^Cache build /s/[0-9]+ ms/#/");;
    DeathShots) f+=(-e "/^metric run: /s/[0-9.]+ s\r?$/#/");;
  esac
  sed -E "${f[@]}" "$2"
}

build() { # G1 G2 G5, G13 with --il
  local kind def
  for kind in pub full; do
    def=(); [ $kind = pub ] && def=(-p:DefineConstants=PUBLIC_BUILD)
    nice -n 10 dotnet build CombatSimulator/CombatSimulator.csproj -c Release "${def[@]}" -o "$OUT/$kind" --no-incremental --nologo >"$OUT/build-$kind.log" 2>&1 </dev/null \
      || { bad "build $kind: $(grep -m3 -E 'error ' "$OUT/build-$kind.log")"; continue; }
    grep -oE 'warning [A-Z]+[0-9]+' "$OUT/build-$kind.log" | sort | uniq -c >"$OUT/warnings-$kind.txt"
    tool || bad "ArchCheck does not build"; dotnet "$check" --resources "$OUT/$kind/CombatSimulator.dll" >"$OUT/resources-$kind.txt" </dev/null
    dotnet "$check" --il "$OUT/$kind/CombatSimulator.dll" >"$OUT/il-$kind.txt" </dev/null
    ok "build $kind"
    [ "$group" = baseline ] && continue
    same "warnings-$kind.txt"; same "resources-$kind.txt"
    if [ $il = 1 ]; then sameil $kind; else echo "info  il-$kind.txt: $(diff "$BASE/il-$kind.txt" "$OUT/il-$kind.txt" | grep -c '^[<>]') lines differ from the baseline"; fi
  done
  sha1sum "$OUT/pub/AdvancedRagdoll.dll" | cut -d' ' -f1 >"$OUT/library.txt"; [ "$group" = baseline ] || same library.txt
}
arch() { # G3 G4 G10 G11
  bash "$here/run.sh" --report "$OUT/violations.txt" --signatures "$OUT/signatures-pub.txt" ${max:+--max $max} || bad "architecture check"
  bash "$here/run.sh" --private --signatures "$OUT/signatures-full.txt" || bad "signatures with the private module"
  find CombatSimulator -name '*.cs' -not -path '*/bin/*' -not -path '*/obj/*' -not -path '*/Dev/Experimental/*' -print0 | xargs -0 sha1sum | cut -c1-40 | sort >"$OUT/hashes.txt"
  { git -C CombatSimulator/Dev/Experimental rev-parse HEAD; git -C CombatSimulator/Dev/Experimental status --short; } >"$OUT/private.txt"
  [ "$group" = baseline ] && return
  same private.txt
  if [ $il = 1 ]; then same hashes.txt; same signatures-pub.txt; same signatures-full.txt
  else for s in pub full; do local gone; gone="$(LC_ALL=C comm -23 "$BASE/signatures-$s.txt" "$OUT/signatures-$s.txt")"
    echo "info  signatures-$s: removed $(grep -c . <<<"$gone"), added $(LC_ALL=C comm -13 "$BASE/signatures-$s.txt" "$OUT/signatures-$s.txt" | wc -l)"
    [ -z "$gone" ] || { look "signatures-$s: these lines are gone or changed, each needs a reason"; sed "s/^/        /" <<<"$gone"; }; done; fi
}
tests() { # G6 G7 G12: reads the builds of "build"
  [ ${#names[@]} = 0 ] && for p in Tests/*/*.csproj; do p="$(basename "$p" .csproj)"; case "$p" in ArchCheck|RagdollReplay|GearDropProbe|PartialCut) ;; *) names+=("$p");; esac; done
  export COMBATSIM_PLUGIN_DIR="$OUT/full"
  local p a code
  for p in "${names[@]}"; do
    a=(); [ "$p" = DeathShots ] && a=(-- --traj "$BASE/traj"); [ "$p" = PluginOrder ] && a=(-- "$(cat "$BASE/commit.txt" 2>/dev/null || git rev-parse HEAD)")
    SECONDS=0; (cd "Tests/$p" && nice -n 10 timeout 900 dotnet run -c Release "${a[@]}") >"$OUT/tests/$p.txt" 2>&1 </dev/null; code=$?
    echo "$code" >"$OUT/tests/$p.exit"
    [ "$group" = baseline ] && { echo "$p exit $code ${SECONDS}s | $(tail -1 "$OUT/tests/$p.txt" | cut -c1-110)"; continue; }
    if [ "$code" != "$(cat "$BASE/tests/$p.exit")" ]; then bad "$p exit $code, baseline $(cat "$BASE/tests/$p.exit")"
    elif diff <(steady "$p" "$BASE/tests/$p.txt") <(steady "$p" "$OUT/tests/$p.txt") >"$OUT/tests/$p.diff"; then ok "$p"
    else bad "$p: same exit code, output differs in $(grep -c '^[<>]' "$OUT/tests/$p.diff") lines ($OUT/tests/$p.diff)"; fi
  done
}
replay() { # G8: the public build of "build"
  local exe="$OUT/replaytool"
  nice -n 10 dotnet build Tests/RagdollReplay/RagdollReplay.csproj -c Release -p:PluginDir="$(cygpath -w "$OUT/pub")" -o "$exe" -v q --nologo >"$OUT/replay/build.log" 2>&1 </dev/null || { bad "replay build"; return; }
  local rt="$(cygpath "$APPDATA")/XIVLauncher/runtime/dotnet.exe"
  # Recordings replayed against what the game wrote: most are from older library versions and differ, the same way each time.
  nice -n 10 "$rt" "$exe/RagdollReplay.dll" "$REC" >"$OUT/replay/all.txt" 2>&1 </dev/null
  echo "exit $?" >"$OUT/replay/exit.txt"; sed -E 's/\([0-9.]+ s\)//; /^runtime /d' "$OUT/replay/all.txt" >"$OUT/replay/summary.txt"
  # Every recording's death simulated again; the written trajectories are reproducible byte for byte.
  rm -rf "$OUT/whatif"; mkdir -p "$OUT/whatif"
  nice -n 10 "$rt" "$exe/RagdollReplay.dll" "$REC" --what-if auto --out "$OUT/whatif" >"$OUT/replay/whatif.txt" 2>&1 </dev/null
  (cd "$OUT/whatif" && find . -type f -print0 | sort -z | xargs -0 sha1sum) >"$OUT/replay/whatif-hashes.txt"; rm -rf "$OUT/whatif"
  [ "$group" = baseline ] && { echo "replay $(cat "$OUT/replay/exit.txt"), $(grep -c IDENTICAL "$OUT/replay/all.txt") identical; what-if $(wc -l <"$OUT/replay/whatif-hashes.txt") files"; return; }
  same replay/exit.txt; same replay/summary.txt; same replay/whatif-hashes.txt
}
case "$group" in
  baseline) BASEDIR="$BASE"; OUT="$BASEDIR"; mkdir -p "$OUT/tests" "$OUT/replay"; git rev-parse HEAD >"$OUT/commit.txt"; build; arch; tests; replay;;
  build) build;; arch) arch;; tests) tests;; replay) replay;;
  all) build; arch; tests; replay;;
  *) sed -n 2,11p "$0"; exit 2;;
esac
[ $fail = 0 ] && echo "GATES PASSED ($group)$([ $looks = 0 ] || echo ", $looks to be judged by a person (look)")" || echo "GATES FAILED ($group)"; exit $fail
