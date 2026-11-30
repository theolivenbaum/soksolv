# soksolv-net

A .NET 11 / modern C# port of the **soksolv** Sokoban solver. The original Go implementation is kept,
untouched, in [`.reference/`](.reference/) (read-only) and is the correctness and performance baseline.

The solver is a portfolio of search lanes that run in parallel on one level: `full`, `reverse`, `macro`,
`novelty`, `pull`, `fa2`, `dive`, `factor`, `toward`, `hub-gen`, `hub-pull` and a forward/backward
`meet` network. The `relay` lane (weight 0 in Go: child-process trials on boards posted by macro/novelty/hub-pull) is ported (`-no-relay`, docs/lanes.md).

## Build and run

```sh
export PATH=$PATH:/root/.dotnet
bench/publish-aot.sh                       # Native AOT build -> artifacts/aot/Soksolv.Cli (use this for benchmarks)
artifacts/aot/Soksolv.Cli -header -t 10 testdata/some.xsb 3     # whole portfolio, 10 s, level index 3
artifacts/aot/Soksolv.Cli -strategy reverse -nodes 5000 -parity file.xsb
dotnet test                                # 282 tests, incl. differential tests against Go
```

Common flags: `-t <s>` time limit, `-mem <MiB>`, `-nodes <N>` (deterministic node cap, used for parity runs),
`-parity` (reproduce Go's cluster-check search exactly), `-strategy full|reverse|all`, `-header`
(print CPU / cores / RAM / OS / runtime and a calibration score first). JSON output matches the Go CLI where
sensible and adds `alloc_mb`, `gc_gen0`, `gc_gen2`.

Every solution is replayed with `Soksolv.Core.Verifier` (ported from the Go `cmd/verify`).

## Layout

| Path | Contents |
|---|---|
| `src/Soksolv.Core` | level model, parser, verifier, all solver lanes |
| `src/Soksolv.Cli` | the `soksolv` executable |
| `tests/Soksolv.Tests` | xunit tests (ports of the Go tests and golden/differential checks) |
| `bench/` | Go-vs-C# harness (`compare.py`, `fullrun.py`, `ladder.sh`, `lane-cpu.py`, parity scripts), micro-benchmarks |
| `docs/` | `data-model.md`, `lanes.md`, `macro.md`, `reverse.md`, `perf.md` (measurements, what worked, what did not) |
| `todo.md` | port plan and status |

## Key changes vs the Go original

The search algorithms and their tie-breaking are kept identical to Go (node counts match under `-nodes`/`-parity`).
What changed is the data layout and the kernels underneath:

- **State**: bitset over compacted floor cells plus a normalised player (minimum reachable cell), with an
  incremental Zobrist key (a push is two bit flips, so the key and hash are updated, never recomputed).
- **Memory**: search data lives in unmanaged, chunked arenas (no LOH copies when tables grow). The state
  table holds packed 64-bit slots (32-bit fingerprint + id). No allocation per expanded node in any lane.
- **Bitboard-style flood fill**: for boards up to 64 columns the grid is one `ulong` per row and
  reachability, regions and articulation checks run on row words (carry-propagation run fill, dirty-row
  worklists, `tzcnt`), instead of cell-by-cell queues.
- **Cluster deadlock checker**: capped exhaustive proof search per cluster, made faster with A*
  (admissible distance heuristic, same minimal cost), skipping capped box sets, incremental child-region
  normalisation, and bitset matching for feasibility. `-parity` mode reproduces Go's search exactly.
- **Memoisation by box-set hash**: candidate evaluations that depend only on the box set (region/room counts,
  hotspots, plan status, freeze deadlocks) are cached by Zobrist hash; 35-60% of generated candidates are
  transpositions.
- **Novelty lane**: pair tests use a transposed bit-row book (one bit test per box instead of a hash probe).
- **Native AOT** is the benchmark build: no JIT warm-up. Hot paths use `Span<T>`, `stackalloc`,
  `BitOperations` and `Vector128` with scalar fallbacks; no LINQ, delegates or boxing.
- **Portfolio**: one thread per lane with a shared cancel flag, shared cluster tables and the meet network.
  Unlike Go's default portfolio, the C# default also runs the `full` lane.

## Measurements

Every benchmark run prints a machine header (CPU, cores, RAM, OS, runtimes, calibration score) first. Numbers
below are from one 4-core Xeon 2.1 GHz VM, Go 1.24 vs the AOT build, same levels and limits.

### Per lane, equal work (22 testdata levels, 5000 nodes, `-parity`, identical node counts)

| Lane | C# CPU / Go CPU |
|---|---|
| full | 0.25 |
| reverse | 0.40 |
| hf | 0.44 |
| dive | 0.45 |
| novelty | 0.45 |
| macro | 0.51 |
| pull | 0.51 |
| fa2 | 0.56 |

### Whole portfolio, 10 s per board, full set (9771 distinct boards)

Every distinct board of the LTS and OTS collections, each solver run on one board at a time (Go's default
portfolio vs the C# portfolio, 4-core VM), every solution verified. Full output in
[`docs/full-benchmark.md`](docs/full-benchmark.md).

| | Go | C# |
|---|---|---|
| Solved (of 9771) | 7049 | 8735 |
| Solved by only this solver | 8 | 1694 |
| Solved by neither | 1028 | 1028 |
| Time on the 7041 boards both solved | 4592 s | 1475 s (0.32x) |
| Mean peak memory on those boards | 30.8 MB | 44.8 MB |

LTS (3259 boards): Go 2648, C# 3043. OTS (6512 boards): Go 4401, C# 5692.

Caveats: the C# portfolio includes the `full` lane, which Go's default does not run (a `-no-full` comparison is
still to do); a handful of boards are much slower than Go (worst: Small chessboards#22 10.3x, A.K.K.
Informatika#17 9.2x, Grigr2001_100#40 5.7x); C# uses about 14 MB more memory because the `macros`/`nodeMacros`
dictionaries are still on the GC heap. Single run per board at 10 s, so near-limit boards can flip either way.

## Status

See [`todo.md`](todo.md). Not yet done: some toward-lane scheduling details, an arena for
`macros`/`nodeMacros`. Details and negative results are in [`docs/perf.md`](docs/perf.md).
