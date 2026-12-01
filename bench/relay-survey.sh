#!/bin/bash
# Relay survey: run a solver binary (Go build of .reference, or artifacts/aot/Soksolv.Cli) on a list of boards and keep each JSON.
#   bench/relay-survey.sh BIN OUTDIR SECONDS LISTFILE [extra solver flags...]
# LISTFILE rows (tab separated): suite(LTS|OTS) file level [ignored...]; levels are read from .reference/levels/.
# Summarise with bench/relay-survey-summary.py OUTDIR (solved, winning lane, relay posts/trials; Go keeps them in stats.portfolio, C# in "relay").
BIN=$1; OUT=$2; T=$3; LIST=$4; shift 4
R=$(cd "$(dirname "$0")/.." && pwd)/.reference/levels
mkdir -p "$OUT"
while IFS=$'\t' read -u 3 suite file lvl rest; do
  d="Open Test Suite"; [ "$suite" = LTS ] && d="Large Test Suite"
  out="$OUT/${file// /_}-$lvl.json"
  [ -s "$out" ] && continue
  timeout $((T+30)) "$BIN" "$@" -t "$T" "$R/$d/$file" "$lvl" > "$out" 2>/dev/null
done 3< "$LIST"
