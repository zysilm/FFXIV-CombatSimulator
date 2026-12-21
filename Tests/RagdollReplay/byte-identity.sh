#!/bin/bash
# Byte identity of a library change that must not touch the physics (README.md, "Biomechanics acceptance"): runs every
# death guidance choice, Biomechanics included, and the grip cases with two builds of the replay tool on a few
# recordings and compares the .wi and .dstraj files byte for byte.
#
#   byte-identity.sh <baseline tool folder> <new tool folder> <out folder> [--recordings folder] [--only a,b,c]
#                    [--starts "s0 s100"] [--seconds 4] [--jobs 2] [--profiles "..."]
#                    [--grips "wrist ankle wrists drag lift pull-apart"] [--grip-profiles "auto biomechanics"]
#                    [--grip-starts "s100"] [--keep-base]
#
# Both tool folders should hold the same RagdollReplay.dll (build once, copy the folder, swap AdvancedRagdoll.dll), so
# only the library differs. The grip runs hold from 1 s to 3 s of physics (--grip-at 1 --release-at 3) within the same
# --seconds; --grips "" leaves them out. --keep-base reuses <out>/identity/base from an earlier run with the same
# options (the baseline only needs running once). Writes <out>/identity/{base,new}/... and <out>/identity.txt, whose
# last line is "RESULT: IDENTICAL ..." or "RESULT: DIFFERENT ..." (the summary reads it). Exit code 0 when identical.
set -u
base=${1:?baseline tool folder}; new=${2:?new tool folder}; out=${3:?out folder}; shift 3
recordings="${APPDATA:-}/XIVLauncher/pluginConfigs/CombatSimulator/ragdoll-rec"
only="20261114-124754-001,20261206-105501-001,20261221-104904-001"
starts="s0 s100"; seconds=4; jobs=2
profiles="limp knee-buckle hold-legs hold-pose slow-slump auto biomechanics"
grips="wrist ankle wrists drag lift pull-apart"; grip_profiles="auto biomechanics"; grip_starts="s100"
keep_base=0
while [ $# -gt 0 ]; do
  case "$1" in
    --recordings) recordings=$2; shift ;;
    --only) only=$2; shift ;;
    --starts) starts=$2; shift ;;
    --seconds) seconds=$2; shift ;;
    --jobs) jobs=$2; shift ;;
    --profiles) profiles=$2; shift ;;
    --grips) grips=$2; shift ;;
    --grip-profiles) grip_profiles=$2; shift ;;
    --grip-starts) grip_starts=$2; shift ;;
    --keep-base) keep_base=1 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
  shift
done
mkdir -p "$out/identity"
sides="base new"
if [ $keep_base = 1 ] && [ -d "$out/identity/base" ]; then sides="new"; fi
rm -rf "$out/identity/new"
[ "$sides" = "new" ] || rm -rf "$out/identity/base"
list="$out/identity/jobs.txt"; : > "$list"
for side in $sides; do
  for p in $profiles; do for s in $starts; do echo "$side $p $s none" >> "$list"; done; done
  for p in $grip_profiles; do for g in $grips; do for s in $grip_starts; do echo "$side $p $s $g" >> "$list"; done; done; done
done
began=$(date +%s)
export base new out recordings only seconds
xargs -P "$jobs" -L 1 bash -c '
  side=$0; p=$1; s=$2; g=$3
  [ $side = base ] && t="$base" || t="$new"
  case $s in s*) a="--start-at ${s#s}" ;; t*) a="--start-seconds ${s#t}" ;; esac
  [ $g = none ] && ga="" || ga="--grip $g --grip-at 1 --release-at 3"
  nice -n 10 dotnet "$t/RagdollReplay.dll" "$recordings" --only "$only" --what-if $p $a $ga --seconds $seconds \
    --render-scale --allow-private --out "$out/identity/$side" </dev/null > "$out/identity/log-$side-$p-$s-$g.txt" 2>&1
  echo "  $side: $(tail -n 1 "$out/identity/log-$side-$p-$s-$g.txt")"' < "$list"

report="$out/identity.txt"; : > "$report"
total=0; differ=0
cd "$out/identity/base" || exit 1
for f in $(find . -name '*.wi' -o -name '*.dstraj' | sort); do
  total=$((total + 1))
  if cmp -s "$f" "../new/$f"; then echo "same      $f" >> "$report"; else differ=$((differ + 1)); echo "DIFFERENT $f" >> "$report"; fi
done
missing=$(cd ../new && find . -name '*.wi' -o -name '*.dstraj' | wc -l)
[ "$missing" -ne "$total" ] && { echo "file count differs: base $total, new $missing" >> "$report"; differ=$((differ + 1)); }
if [ $total -gt 0 ] && [ $differ -eq 0 ]; then
  echo "RESULT: IDENTICAL $total files ($profiles at $starts; grips ${grips:-none} for ${grip_profiles} at $grip_starts; $seconds s)" >> "$report"
else
  echo "RESULT: DIFFERENT $differ of $total files" >> "$report"
fi
echo "took $(( $(date +%s) - began )) s; $(tail -n 1 "$report") -> $report"
[ $differ -eq 0 ] && [ $total -gt 0 ]
