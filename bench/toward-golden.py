#!/usr/bin/env python3
"""Writes tests/Soksolv.Tests/golden/toward_meet_<N>.txt from the patched Go reference (bench/toward-ref/build.sh): one line per testdata level,
`level<TAB>solved<TAB>expanded<TAB>pushes<TAB>fingerprint` where the fingerprint has the C# `hf` format (pull_stored.. back_confirmed..).
usage: bench/toward-golden.py <nodes> level [level...]"""
import json, os, subprocess, sys
root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
S = os.environ.get("SCRATCH", "/tmp")
go = os.environ.get("GO_TW", f"{S}/soksolv-tw")
nodes = sys.argv[1]
env = dict(os.environ, SOKSOLV_HF_NODRAIN="1")
out = []
for lvl in sys.argv[2:]:
    r = subprocess.run([go, "-strategy", "hf", "-procs", "1", "-nodes", nodes, "-t", "120", f"{root}/testdata/{lvl}.xsb", "1"], capture_output=True, text=True, env=env, timeout=900)
    j = json.loads(r.stdout)
    st = [l for l in r.stderr.splitlines() if l.startswith("HFSTORED")][-1].split()[1:]
    mt = [l for l in r.stderr.splitlines() if l.startswith("HFMEET")][-1].split()[1:]
    s = dict(x.split("=") for x in st); m = dict(x.split("=") for x in mt)
    fp = f"pull_stored={s['pull']} toward_stored={s['toward']} target_on_start={s['on_start']} target_tail={s['tail']} pull_refs={m['pull_refs']} pull_refsum={m['pull_refsum']} tow_refs={m['tow_refs']} tow_refsum={m['tow_refsum']} " \
         f"tow_meet_posted={m['tow_meet_posted']} pull_meet_posted={m['pull_meet_posted']} back_posted={m['back_posted']} back_confirmed={m['back_confirmed']} back_dropped={m['back_dropped']} fwd_posted={m['fwd_posted']} fwd_confirmed={m['fwd_confirmed']}"
    out.append(f"{lvl}\t{j['solved']}\t{j['nodes_expanded']}\t{j['pushes']}\t{fp}")
path = f"{root}/tests/Soksolv.Tests/golden/toward_meet_{nodes}.txt"
open(path, "w").write("\n".join(out) + "\n")
print(path)
