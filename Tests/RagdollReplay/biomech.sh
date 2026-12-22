#!/bin/bash
# Biomechanics acceptance run (README.md, "Biomechanics acceptance"): every start point and grip case of one recording
# set for two death guidance choices, two processes at a time, then the summary.
#
#   biomech.sh <tool folder> <out folder> [--held-out] [--profiles "auto biomechanics"] [--extra profile] [--jobs 2]
#              [--grips "wrist ankle wrists drag lift pull-apart"] [--grip-starts "s0 s100"] [--quick]
#              [--recordings folder] [--summary-only]
#
# <tool folder>: a built RagdollReplay (RagdollReplay.dll and the plugin and library DLLs beside it).
# The tuning set is run unless --held-out is given (the held-out set is for the acceptance run only).
# The first profile is the reference of every comparison (Auto: the library's profile behind the choice Fast, the former Auto; the plugin's default guidance is Biomechanics), the second the
# candidate; --extra runs a third one (another profile or a --label variant) shown beside them in the tables only.
# --quick: the grips at 100 % only and no 60 % start. Each process runs one choice at one start point over the whole
# set (about a minute and a half for the tuning set). The summary goes to <out>/summary-<set>.md.
set -u
tool=${1:?tool folder}; out=${2:?out folder}; shift 2
set_name=tuning; profiles="auto biomechanics"; extra=""; jobs=2
grips="wrist ankle wrists drag lift pull-apart"; grip_starts="s0 s100"; starts="s0 s50 s60 s100 t0.2 t0.6"
recordings="${APPDATA:-}/XIVLauncher/pluginConfigs/CombatSimulator/ragdoll-rec"; summary_only=0
while [ $# -gt 0 ]; do
  case "$1" in
    --held-out) set_name=held-out ;;
    --profiles) profiles=$2; shift ;;
    --extra) extra=$2; shift ;;
    --jobs) jobs=$2; shift ;;
    --grips) grips=$2; shift ;;
    --grip-starts) grip_starts=$2; shift ;;
    --quick) grip_starts="s100"; starts="s0 s50 s100 t0.2 t0.6" ;;
    --recordings) recordings=$2; shift ;;
    --summary-only) summary_only=1 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
  shift
done
# The sets (Summary.cs has the same lists).
if [ "$set_name" = held-out ]; then
  only="20261114-124754-012,20261114-124754-034,20261114-125323-010,20261114-154951-010,20261209-210448-001,20261220-095132-002"
else
  only="20261114-124754-001,20261114-124754-009,20261114-124754-015,20261114-124754-042,20261114-154951-002,20261128-095930-003,20261129-085533-002,20261206-105501-001,20261209-202649-001,20261220-095132-001,20261221-104904-001"
fi
mkdir -p "$out"
start_args() { case "$1" in s*) echo "--start-at ${1#s}" ;; t*) echo "--start-seconds ${1#t}" ;; esac; }

if [ $summary_only = 0 ]; then
  list="$out/jobs-$set_name.txt"; : > "$list"
  for p in $profiles $extra; do
    # Grip runs hold from 2 s to 4 s and run 7 s; the others run 8 s (time to rest).
    for g in $grips; do for s in $grip_starts; do
      echo "$p|$(start_args $s) --grip $g --seconds 7" >> "$list"
    done; done
    for s in $starts; do echo "$p|$(start_args $s) --seconds 8" >> "$list"; done
  done
  echo "$(wc -l < "$list") jobs of $(echo "$only" | tr ',' '\n' | wc -l) recordings, $jobs at a time -> $out"
  began=$(date +%s)
  export tool out recordings only
  tr -d '\r' < "$list" | xargs -P "$jobs" -I{} bash -c '
    job="{}"; p=${job%%|*}; rest=${job#*|}
    log="$out/log-$p-$(echo $rest | tr " ." "_-").txt"
    nice -n 10 dotnet "$tool/RagdollReplay.dll" "$recordings" --only "$only" --what-if $p $rest \
      --render-scale --allow-private --out "$out" </dev/null > "$log" 2>&1
    echo "  $(tail -n 1 "$log")"'
  echo "runs took $(( $(date +%s) - began )) s"
  grep -h "WHAT-IF ERROR" "$out"/log-*.txt | head -5
fi

flag=""; [ "$set_name" = held-out ] && flag="--held-out"
first=${profiles%% *}; second=${profiles##* }
extra_flag=""; [ -n "$extra" ] && extra_flag="--extra $extra"
dotnet "$tool/RagdollReplay.dll" --summarize "$out" --a "$first" --b "$second" $extra_flag $flag --report "$out/summary-$set_name.md" > /dev/null
code=$?
echo "summary: $out/summary-$set_name.md (exit $code)"
grep -E "^\| .*\| (PASS|FAIL|n/a) \|" "$out/summary-$set_name.md" | cut -d'|' -f2,3
exit $code
