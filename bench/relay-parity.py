#!/usr/bin/env python3
"""Relay post parity: Go `-strategy LANE -nodes N -procs 1 -relay-dump` vs C# `-strategy LANE -parity -nodes N -relay-dump`.

Compares, post by post and in order, the dumped residual rows (.xsb), the moves from the start (.path) and the lane/on/frozen/prefix
fields of .info (at_s and exp are timing/counter noise).  Posts happen at 100k lane expansions, then doubling (200k, 400k, ...),
so N should be >= 100000 for the stock Go binary.

  bench/relay-parity.py GO_BINARY CS_BINARY LANE NODES file.xsb [idx]    (CS_BINARY: artifacts/aot/Soksolv.Cli)
"""
import filecmp, os, re, shutil, subprocess, sys, tempfile

go, cs, lane, nodes, xsb = sys.argv[1:6]
idx = sys.argv[6] if len(sys.argv) > 6 else "1"
d = tempfile.mkdtemp(prefix="relay-parity-")
dirs = {}
for name, cmd in (("go", [go, "-strategy", lane, "-nodes", nodes, "-procs", "1"]), ("cs", [cs, "-strategy", lane, "-parity", "-nodes", nodes])):
    out = os.path.join(d, name)
    subprocess.run(cmd + ["-relay-dump", out, xsb, idx], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    dirs[name] = out
def info(f):
    t = open(f).read().split()
    return [t[1], t[3], t[5], t[7]]  # from on frozen prefix
ok = True
g = sorted(os.listdir(dirs["go"])) if os.path.isdir(dirs["go"]) else []
c = sorted(os.listdir(dirs["cs"])) if os.path.isdir(dirs["cs"]) else []
if [x for x in g] != [x for x in c]:
    ok = False; print("file lists differ:", g, c)
for f in g:
    if f not in c: continue
    a, b = os.path.join(dirs["go"], f), os.path.join(dirs["cs"], f)
    same = info(a) == info(b) if f.endswith(".info") else filecmp.cmp(a, b, shallow=False)
    if not same: ok = False; print("DIFF", f)
posts = len([f for f in g if f.endswith(".path")])
print(f"{os.path.basename(xsb)} {lane} nodes={nodes}: {posts} Go posts, {'IDENTICAL' if ok else 'DIFFERENT'}")
shutil.rmtree(d)
sys.exit(0 if ok else 1)
