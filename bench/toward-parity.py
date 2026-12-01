#!/usr/bin/env python3
"""Node-capped parity of the toward machinery WITH meetings (perimeter + candidate references, exp-179/288/659): C# `-strategy hf -hf-no-drain` vs the patched Go
(`bench/toward-ref/build.sh` -> $SCRATCH/soksolv-tw, env SOKSOLV_HF_NODRAIN=1: no concurrent drain, one final drain after the toward phase).
Compared per level: solved, expanded, pushes, pull/toward stored, both trees' candidate-reference tables (count + order-independent checksum of every key/ref pair),
meetings posted by the toward tree / confirmed and dropped on the pull side.
usage: bench/toward-parity.py "<go flags>" "<cs flags>" <nodes> [list.tsv|testdata]"""
import json, os, subprocess, sys, glob
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
S = os.environ.get("SCRATCH", "/tmp")
cs = os.environ.get("CS_BIN") or f"dotnet {root}/src/Soksolv.Cli/bin/Release/net11.0/Soksolv.Cli.dll"
gflags, cflags, nodes = sys.argv[1], sys.argv[2], sys.argv[3]
src = sys.argv[4] if len(sys.argv) > 4 else "testdata"
if src == "testdata": specs = [(f, 1) for f in sorted(glob.glob(f"{root}/testdata/*.xsb"))]
else: specs = [(l.split("\t")[0], int(l.split("\t")[1])) for l in open(src) if l.strip()]
env = dict(os.environ, PATH=os.environ["PATH"] + ":/root/.dotnet", DOTNET_ROOT="/root/.dotnet", SOKSOLV_HF_NODRAIN="1")
go = os.environ.get("GO_TW", f"{S}/soksolv-tw")
KEYS = ["pull_refs", "pull_refsum", "tow_refs", "tow_refsum", "tow_meet_posted", "pull_meet_posted", "back_posted", "back_confirmed", "back_dropped", "fwd_posted", "fwd_confirmed"]
def rungo(f, i):
    r = subprocess.run(f"nice -n 10 {go} -strategy hf -procs 1 -nodes {nodes} -t 120 {gflags} '{f}' {i}", shell=True, capture_output=True, text=True, env=env, timeout=600)
    try:
        j = json.loads(r.stdout)
        st = [l for l in r.stderr.splitlines() if l.startswith("HFSTORED")]
        mt = [l for l in r.stderr.splitlines() if l.startswith("HFMEET")]
        if not st or not mt: return (j["solved"], j["nodes_expanded"], j["pushes"])   # solved by the pull phase: no toward phase
        kv = dict(x.split("=") for x in st[-1].split()[1:]); mv = dict(x.split("=") for x in mt[-1].split()[1:])
        return (j["solved"], j["nodes_expanded"], j["pushes"], int(kv["pull"]), int(kv["toward"])) + tuple(int(mv[k]) for k in KEYS)
    except Exception: return ("ERR", r.stderr[-100:].replace("\n", " "))
def runcs(f, i):
    r = subprocess.run(f"nice -n 10 {cs} -strategy hf -parity -hf-no-drain -nodes {nodes} -t 120 {cflags} '{f}' {i}", shell=True, capture_output=True, text=True, env=env, timeout=900)
    try:
        j = json.loads(r.stdout); fp = dict(kv.split("=") for kv in j.get("fingerprint", "").split()) if j.get("fingerprint") else {}
        if "pull_stored" not in fp: return (j["solved"], j["nodes_expanded"], j["pushes"])
        return (j["solved"], j["nodes_expanded"], j["pushes"], int(fp["pull_stored"]), int(fp["toward_stored"])) + tuple(int(fp[k]) for k in KEYS)
    except Exception: return ("ERR", r.stderr[-100:].replace("\n", " "))
bad = n = skip = 0
for f, i in specs:
    g = rungo(f, i); g2 = rungo(f, i)
    if g != g2: skip += 1; print(f"NONDET {os.path.basename(f)}#{i}", flush=True); continue
    c = runcs(f, i); n += 1
    ok = g == c
    if not ok: bad += 1; print(f"DIFF {os.path.basename(f)}#{i}: go {g} cs {c}", flush=True)
print(f"toward+meet [{gflags}] nodes={nodes}: {n - bad}/{n} identical ({skip} nondeterministic skipped)")
