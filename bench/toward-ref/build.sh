#!/bin/bash
# Patched Go copy for hf-with-meetings parity (the toward lane's perimeter / candidate-reference protocol, deterministic):
#  SOKSOLV_HF_NODRAIN=1 turns off hf's concurrent pull-mailbox drain goroutine (it races the toward search) and instead drains once, synchronously,
#  after the toward phase; prints "HFMEET ..." (candidate reference tables of both trees, meetings posted/confirmed/dropped) and "HFSTORED ..." to stderr.
# Output: $SCRATCH/soksolv-tw
set -e
export PATH=$PATH:/usr/local/go/bin
cd "$(dirname "$0")/../.."
S=${SCRATCH:-/tmp}; D=$S/go-tw
rm -rf "$D"; mkdir -p "$D"
tar --exclude=levels -C .reference -cf - . | tar -xf - -C "$D"
python3 - "$D/main.go" <<'PY'
import sys
p=sys.argv[1]; s=open(p).read()
old='sol, r := fessTowardReal(rows, lv, tgt, deadline, memLimit, recs["toward"], &Budget3, &Tracked3, 2, forwardNodes)'
assert old in s
s=s.replace(old,'sol, r, tws := fessTowardRealWithPrev(rows, lv, tgt, deadline, memLimit, recs["toward"], &Budget3, &Tracked3, 2, forwardNodes, nil)\n\t\t\tfmt.Fprintf(os.Stderr, "HFSTORED pull=%d toward=%d on_start=%d tail=%d\\n", len(ps.player), len(tws.player), onStart, len(tgt.Tail))')
old='\t\t\t\tdefer close(drained)\n\t\t\t\tfor {'
assert s.count(old)==1
s=s.replace(old,'\t\t\t\tdefer close(drained)\n\t\t\t\tif os.Getenv("SOKSOLV_HF_NODRAIN") == "1" {\n\t\t\t\t\t<-drainDone\n\t\t\t\t\treturn\n\t\t\t\t}\n\t\t\t\tfor {')
old='\t\t\tclose(drainDone)\n\t\t\t<-drained\n'
assert s.count(old)==1
s=s.replace(old,old+'''\t\t\tif os.Getenv("SOKSOLV_HF_NODRAIN") == "1" {
\t\t\t\tif s2, ok := ps.pullCheckMail(); ok && verify.Check(rows, s2) == nil {
\t\t\t\t\tjoined = s2
\t\t\t\t}
\t\t\t\tpn, px := refSumDump(ps)
\t\t\t\ttn, tx := refSumDump(tws)
\t\t\t\tbk, fw := meet.Back.Load(), meet.Fwd.Load()
\t\t\t\tfmt.Fprintf(os.Stderr, "HFMEET pull_refs=%d pull_refsum=%d tow_refs=%d tow_refsum=%d tow_meet_posted=%d pull_meet_posted=%d back_posted=%d back_confirmed=%d back_dropped=%d fwd_posted=%d fwd_confirmed=%d joined=%t\\n", pn, px, tn, tx, tws.meetPosted, ps.meetPosted, bk.Posted.Load(), bk.Confirmed.Load(), bk.Dropped.Load(), fw.Posted.Load(), fw.Confirmed.Load(), joined != "")
\t\t\t}
''')
s+='''
func refSumDump(s *solver) (int, uint64) {
\tn := 0
\tvar x uint64
\tfor j := 0; j+1 < len(s.refs); j += 2 {
\t\tif s.refs[j] != 0 {
\t\t\tn++
\t\t\tx += s.refs[j]*0x9E3779B97F4A7C15 + s.refs[j+1]
\t\t}
\t}
\treturn n, x
}
'''
open(p,'w').write(s)
PY
(cd "$D" && go build -o "$S/soksolv-tw" .)
echo "built $S/soksolv-tw"
