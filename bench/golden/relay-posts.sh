#!/bin/bash
# Golden relay posts (tests/Soksolv.Tests/golden/relay/): what Go's macro and novelty lanes post to the relay bank, as dumped by Go's own
# `-relay-dump` (relaysupply.go relayDump). The reference is built from a scratch copy of .reference/ with the first-post milestone lowered
# (relayTrialFirst 100000 -> 3000) so that short -nodes runs post; nothing in .reference/ is touched.
#   usage: bench/golden/relay-posts.sh [scratch-dir]
set -euo pipefail
export PATH=$PATH:/usr/local/go/bin
ROOT=$(cd "$(dirname "$0")/../.." && pwd)
SCR=${1:-$(mktemp -d)}
OUT=$ROOT/tests/Soksolv.Tests/golden/relay
mkdir -p "$SCR/goref" "$OUT"
rm -rf "$SCR/goref"; mkdir -p "$SCR/goref"; (cd "$ROOT/.reference" && tar cf - --exclude=./levels --exclude=./benchmark .) | tar xf - -C "$SCR/goref"
sed -i 's/relayTrialFirst int64   = 100000/relayTrialFirst int64   = 3000/' "$SCR/goref/relaytrial.go"
grep -q 'relayTrialFirst int64   = 3000' "$SCR/goref/relaytrial.go"
(cd "$SCR/goref" && go build -o "$SCR/soksolv-relay" .)
for lvl in SokHard_163_36 Holland_81_27 Sasquatch_IV_50_42 Sasquatch_VI_50_24 Grigr2002_40_24 Holland_81_57; do
  for lane in macro novelty; do
    d=$OUT/$lvl.$lane; rm -rf "$d"; mkdir -p "$d"
    "$SCR/soksolv-relay" -strategy $lane -nodes 20000 -procs 1 -relay-dump "$SCR/dump-$lvl-$lane" "$ROOT/testdata/$lvl.xsb" 1 > /dev/null || true
    if [ -d "$SCR/dump-$lvl-$lane" ]; then cp "$SCR/dump-$lvl-$lane"/*.path "$SCR/dump-$lvl-$lane"/*.xsb "$d"/; fi
    echo "$lvl $lane: $(ls "$d" | grep -c path) posts"
  done
done
