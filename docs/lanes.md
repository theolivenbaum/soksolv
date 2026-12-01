
# Hub lane family (`hub-gen`, `hub-pull`, `hub`) — scope and status

Measured with a coverage-instrumented Go build (`go build -cover`, `GOCOVERDIR`), running `-strategy hub-gen|hub-pull|hub
-procs 1 -nodes 20000 -t 20` on Holland_81_27, SokEvo_107_55, Sven_1623_100, Microban_155_65 (same method as
`bench/macro-scope.sh`). `-nodes` runs are deterministic in Go (identical nodes/pushes twice), so fingerprint/node-count
parity is a valid method for these lanes once the pull solver exists. `-strategy hub` ≡ `hub-gen` (hubOn = true by default:
the festb slot runs the hub lane).

## What a hub lane is at default flags
* `hub-gen` / `hub`: `festbRun(useHub=true)` → `reviveLoop` → `festbRun1` builds a **pull solver** (`newPullSolver`, laneID 7,
  `pfOn = true` = Festival-order pull search, owner/bestSlot FestBLane) and calls `hubLane(...)` (hub.go) = a backward pull tree
  plus **hub generators** (hubgen.go) that nominate hubs checked by exact single-box reach (hubreach.go, `-hub-gen-reach`
  default on) and met by a **forward toward-search** (fess_toward.go, HF scheduling hfsched.go), in doubling commitment windows
  with U = hubUnit(T) (7.5 s at T=90, 30 s at T=600, 10 s unlimited). Idle rounds alternate with strategy B (`festbAlternate`).
* `hub-pull`: `festbRun`-style `reviveLoop` with `newPullSolver` (laneID 9, `pfSty = festXStyle()`, strategy D) and, because
  `HubRace` and `HubIdleRing` are default on, `raceAlternate` (hubrace.go): backward pull search racing forward toward searches,
  hub strata (hubstrata.go), pullzone (corral proofs for pull mode).

## Executed Go lines (unique lines run, of total) — only the hub-specific files
| file | hub-gen | hub-pull | role |
|---|---|---|---|
| hub.go | 539/722 | – | hubLane: windows, commitment, hub nomination |
| hubgen.go | 538/695 | – | hub generators (pull-walks c→x), class counts |
| hubreach.go | 159/169 | 118/169 | **ported** (`Search/Hub/HubReach.cs`, exact) |
| hubrace.go | 36/277 | 221/277 | raceAlternate |
| hubstrata.go | – | 71/171 | strata |
| pullfest.go | 146/252 | 181/252 | Festival-order pull search (pfOn) |
| fess_pull.go | 63/320 | 149/320 | pull solver construction, pullTail/solution, perimeter refs |
| pullzone.go | – | 129/137 | pull-mode corral/zone proofs |
| fess_toward.go | 64/273 | 36/273 | forward toward-search |
| festineff.go, hfsched.go, corral_fest.go | 79, 31, 231 | 77, 31, 231 | shared FESS pieces |
| meet/meet.go | 45/121 | 38/121 | perimeter tables, Complete(), meetings |
The rest of the executed lines (≈ 6k) is the macro solver (solver.go 940–970, rooms, fess_moves, deadzone, hotspots, …) which is
already ported — **but only in push direction**.

## Why this is blocked on a pull-direction macro solver
The hub lanes drive `solver` in **pull mode** (`newSolverDir(pv, deadline, pull=true)`: boxes start on the goals, the start squares
are the goals). `s.pull` changes ~35 sites in the shared engine (solver.go 479/875/927/1333/1368/1478/1843/1891/2446–2546,
fess_moves.go 49/74/95/248/264/332/944/1040, fess_search.go 366/465/512/533/587/723/828, advisors.go 341 …: `front`/`playerAfter`/
`supportCell` pull macros, no packing plan, no PI-corral pruning, pull-specific feasibility and dead-state tests), plus
`pfOn` (pullfest.go) and the perimeter machinery (`meet`: `Table`, `Meeting`, `Complete`, `StoreBest`, candidate refs) that hubLane
uses to hand pull-tree states to the forward toward-search. The C# macro engine (`Search/Macro`, `FullSolver.*`) hard-wires push
direction (`mark[b-d]`, push legality, dead squares from goal distances, plan4…), so the pull mode has to be added to it first
(or a parallel pull engine written), validated against Go with pfOn off (`-strategy pull`), before any hub code can run.

## Status
* [x] `HubReach` (exact reach classes, class counts, `Ok`, exact matching `Feasible`): **exact vs Go on all 19 testdata levels**
  (nCls, need[], inU, checksum of every per-box reach set and class mask, matching probes, class counts, Ok() acceptance) —
  `tests/Soksolv.Tests/HubTests.cs`, goldens in `tests/Soksolv.Tests/golden/hubreach.json` (dumped by a Go test in a scratch copy:
  `hubdump_test.go` calling `newHubReach(newPullSolver(lv, …))`).
* [ ] pull-direction mode of the macro engine + `-strategy pull` parity (prerequisite; est. ~1.5k Go lines of deltas:
  fess_pull.go 498, pullzone.go 191, pullreach.go 41 + the ~35 `s.pull` sites)
* [ ] pullfest.go (pfOn Festival order, 400 lines), meet/meet.go (273), festineff.go (131)
* [ ] hub-pull: hubrace.go (393), hubstrata.go (255) → `-strategy hub-pull`
* [ ] hub-gen/hub: hubgen.go (1037), hub.go (1112), fess_toward.go (388) + hfsched.go (58) → `-strategy hub-gen|hub`
* [ ] Portfolio lanes (hub-gen, hub-pull) once the above run; timed behaviour: `hubUnit(T)`, doubling windows, StallScale.

---

# Pull, novelty (and toward) — status (seventh fork)

Machine for all numbers: Intel Xeon @ 2.10GHz, 4 vCPU shared with other forks' runs (niced), .NET 11 RC3 Native AOT build vs Go 1.2x
(`bench/lane-parity.py`, `bench/lane-timing.py` print/compare; both print the machine header via `-header`).

## `pull` — DONE, exact parity
`-strategy pull` = `FullSolver.SolvePull` (`Search/Pull/FullSolver.Pull.cs`): the macro engine in **pull direction**. A pull view of the level
(boxes on the real goals, start squares as goals, one root per player zone of the solved position) runs through the existing macro
solver with `pull = true`; `front()/playerAfter()/supportCell()` generalise the push geometry at the ~12 sites that matter at default
flags (distance BFS, box search, hotspot rows, move access, apply). Pull-specific: spread feature (`packed = Σ spreadDist / 4`,
incremental per child), `pullFreezeDead` (64-visit frozen-group proof, replaces the push deadlock family), no cluster / side-dead /
deadzone / PI-corral / displacement / basin / packing plan, best-state feasibility (`PullBestFeasible`), multi-root start, solved when all
boxes reach start squares with the real player in the region → `pullTail` (pulls reversed) + `meet.Complete` walking → forward LURD.
Not ported (not on the standalone path): perimeter tables / meetings (`publishCandidate`, `pullPostMeetings`, mailboxes), pfOn
(Festival-order pull used by the hub lanes), revive-diversify restarts.

| check (Go `-strategy pull -procs 1 -nodes N` vs C# `-parity`) | result |
|---|---|
| 19 testdata levels, N=5000 (solved, pushes, expanded, stored, generated, duplicates) | 19/19 identical |
| + 40 sampled LTS levels, N=20000 | 59/59 identical |
| equal-work time, N=20000, 17 testdata levels | Go 7.2 s, C# 6.7 s (**0.93x**); wide levels (Sasquatch) 1.2–1.4x slower (word-parallel box search not ported) |
| mean peak memory | Go 14.9 MB, C# 8.8 MB |

## `novelty` — DONE, exact parity
`-strategy novelty` = `FullSolver.SolveNovelty`: the macro lane as Go's laneID 5 (v1 sink plan, **no plan4, no alt engine**) with
`novelty = 100`: per FESS cell memory of box squares (width 1), box-square pairs (width 2, `Novelty2`) and access capability facts
(`AccessNovelty`: push sides, passage, displacement; recorded by `MMoveAccess`), novel moves cost nothing, tiers 0–3 order them
(StableWindows: recorded per node for reopened windows). Code: `Macro/FullSolver.MacroOpen.cs` (`MNoveltyBlock`, tier keys),
`Macro/FullSolver.MacroHot.cs` (fact recording), `Novelty/FullSolver.Novelty.cs`.

| check (Go `-strategy novelty -procs 1 -nodes N` vs C# `-parity`) | result |
|---|---|
| 19 testdata levels, N=3000 (incl. 5 solved, same pushes) | 19/19 identical |
| + 40 sampled LTS levels, N=20000 | 59/59 identical |
| equal-work time, N=5000, 17 testdata levels | Go 7.4 s, C# 7.1 s (**0.96x**) |
| mean peak memory | Go 13.1 MB, C# 8.6 MB |

Both lanes are in `Portfolio` (`novelty` on by default, `pull` opt-in with `-pull`: without the backward perimeter it rarely finishes a
level alone and would only burn a core).

## `toward` / `tfwd` / `hf` — NOT ported (scoped)
Go's `toward` lane cannot run alone: it waits for the pull lane's best state (`meet.Best[PullLane]`) and then runs the FESS
"toward" search (`fessTowardRealWithPrev`, fess_toward.go) against that board, meeting the live perimeter. The deterministic
stand-alone form is `-strategy hf` (pull for 1/3 of the nodes, then toward). Coverage of `hf -nodes 20000` on testdata (executed
lines): solver.go 1030/1586 (target ranking `tgt*`, `hfRank` features), deadzone 808, corral_fest.go 231, diagdead 124, meet.go 111
(perimeter tables / `Complete`), pullfest 0 (pfOn off), fess_toward 49, festineff 61, incremental_match 45, hfsched 31, plus the
already ported macro/pull code. Needs: target-board machinery (`setTarget`, `tgtDist/tgtPocket`, `hfRank` scoring in open/advisors,
`hfMatchParent` incremental matching), `festCorral`, `diagdead`, `festIneff`, and the in-process `meet` tables with mailboxes (shared with
the hub family). Estimate ~1.5k Go lines; it is the first thing to port once the perimeter exists, together with the hub lanes.


---

# Meeting network (meet) and what is blocked behind `toward` (tenth fork)

## Done: bidirectional meetings (`Search/Meet/`, port of Go package `meet` + the lane-side hooks)
* `MeetNet`/`Table`/`Meeting`/`Target`/`MPush` (`Meet/Meet.cs`): Go's lossy 4-way perimeter (Zobrist key per cell, splitmix constants identical,
  grow x8 up to 2^24 slots, lock-free CAS inserts), per-owner bounded mailboxes (64, a full box drops the post), `Complete` (walk
  between pushes by BFS, "" if unreachable), `EndCell`. The `Back` table holds the backward searches' states (owners: 0 reverse,
  3 pull), `Fwd` the forward searches' (0 full, 1 macro, 3 novelty).
* Hooks, each following the Go code path for stored nodes: `full` lane (`Meet/FullSolver.Meet.cs`: add -> `Fwd.Add`, new node that
  `Back.Has` -> pending; after the expansion post prefix + player to `Back`; every 256 expansions resolve mail from `Fwd`),
  `macro`/`novelty` lanes (same code through `MReconstruct`), `reverse` lane (`Reverse/ReverseSolver.Meet.cs`: add -> `Back.Add`,
  probe `Fwd`, post tails to `Fwd`, resolve mail from `Back` owner 0) and the `pull` lane (`Meet/FullSolver.PullMeet.cs`, owner 3,
  tail = `PullTail`). Every joined solution is re-verified by the portfolio (`Portfolio.Lane`).
* `Portfolio`: the network is created when a backward lane (reverse, or pull with `-pull`) and a forward lane run; `-no-meet`
  disables it; `SOKSOLV_MEET_DEBUG=1` prints post/confirm counts. Meetings observed: reverse posts 20-70 hits per level on the SokHard
  levels, 1-3 confirmed (a confirmed meeting finished the level), e.g. `SokHard_163#36` solved by `full` through a reverse post.
* Tests: `MeetTests.cs` (key order independence, add/has/growth, mailbox cap/drop, `Complete`, portfolio with meetings solves+verifies).
* **Not exact Go parity:** meetings are timing dependent in Go as well (threads), so no node-count parity exists; the check is that
  every meeting yields a verified solution and that the lane parities (`-nodes` mode, no net) are unchanged (they are: tests green).
* Not ported at the time (done since, see 'toward lane: meetings via candidate references' at the end): candidate references for lazily generated children (`pendCands`/`refGet`/`reconstructRef`,
  exp-659), `RetainFwdMail` previous-tree mail, `Best` target publishing (`publishPullBest`/`StoreBest`; the table slot exists in `MeetNet.Best`).

## Done: diagonal-chain deadlocks (`Search/DiagDead.cs`)
Exact port of `diagdead.Checker.Dead` (the Go default `-diag-dead=target` applies it to toward-family searches only). Not wired to a lane
yet (needs `toward`) and not unit-tested against Go goldens yet.

## Not done: `toward` / `tfwd` / `hf`, `hub-pull`, `hub-gen`, `hub`
Scope measured for `toward`/`hf` (default flags; `TowardHF = true` -> `fessTowardReal`):
* Target mode in the macro engine (`setTarget`: target squares replace the goals for ranking only, `tgtDist` per target square, `packed` =
  boxes on target squares, `hotRel` = hotspot count against the target, `hfMatchParent/Child` = min-cost matching distance to the target
  (exact Hungarian, `assignmentInf = 1<<20`; the incremental dual update in incremental_match.go returns the same value), no plan
  (`noPlan`), no displacement landmarks, `cell = {packed, hotRel, oop: reg}` at node creation, `diagdead` on for `hfRank`, solved test
  `onTarget(child)` -> `completeTarget` = prefix + `Complete(target boxes, tail)` verified, `nodeLimit`) — about 15 sites in
  `FullSolver.Macro*.cs` (MAdd cell, MOpen parent/child features, MPacked, deadlock chain, search loop) plus ~300 new lines (Hungarian,
  target setup, hotRel). `hf` = `SolvePull` for `N/3` expansions, `bestTarget()` (frontier best + `PullTail`), then toward for the rest
  while a drain loop empties the pull mailbox (`pullCheckMail`, now available as `PullMeetCheckMail`).
* Prerequisites now in place: meet network, pull lane with perimeter + tails, `DiagDead`. Remaining: the macro-engine target mode and
  the Hungarian matcher, validated by `bench/lane-parity.py hf "" N` (solved, pushes, expanded, stored, generated, duplicates) against Go's
  deterministic `-strategy hf -nodes N`.
* Hub lanes additionally need `pullfest.go` (`pfOn` Festival-order pull, 400 lines), `hubrace.go`/`hubstrata.go`/`hubgen.go`/`hub.go`
  (~2.8k lines), `fess_toward.go` retarget machinery (`RetargetReuse`, previous trees), see the scope table above. Not started.

## fa2 lane (`-strategy fa2`) — Go fa2.go, fa2rooms.go (semantics), hall.go, oopfest.go, rooms_fx.go, hotsides.go, packing_plan2.go (planner v2)

Plan-guided forward FESS engine: children are scored once into 16-byte edges (windowed to the next 16), duplicates are
skipped by one hash probe, the first expansion owns a state. Built on the macro move generator (box search, push-dead tests,
corral restriction, dead-zone/cluster late checks) and the Festival-prefix plan. Code: `src/Soksolv.Core/Search/Fa2/`
(`Fa2.cs` engine, `Fa2Run.cs` setup/loop, `Fa2Oop.cs` out-of-plan zones, `Fa2Rooms.cs` room-pair score, `Fa2Hall.cs` Hall credit
gate, `Fa2HotSides.cs` player-side hotspot relation) plus a V2 mode in `Planner4` (`ExpandV2`/`RunV2`, planner2's best-first loop).
Coverage of what `-strategy fa2` executes (Go, default flags, `bench/lane-scope.sh`): fa2.go 707 lines, fa2rooms 416 (incremental
form of rooms_fx), hall.go 407, packing_plan2.go 539, oopfest 124, rooms_fx 134, hotsides 99 + the macro machinery already ported.

### Parity (vs unpatched Go, `bench/lane-parity.py`, `-nodes 20000`, `-parity` cluster mode) — identical solved / nodes_expanded / pushes

| configuration (Go flags) | testdata (19) | LTS sample (40) |
|---|---|---|
| core: `-fa2-plan old -fa2-rooms=false -fa2-hall=false -hot-sides=false` | 19/19 | 40/40 |
| + rooms (`-fa2-plan old -fa2-hall=false -hot-sides=false`) | 19/19 | 40/40 |
| + hot-sides + Hall (`-fa2-plan old`) | 19/19 | 40/40 |
| **default** (planner v2) | **19/19** | **40/40** |

xunit: `tests/Soksolv.Tests/Fa2Tests.cs` (Go golden counts for default and `old` configs, solve + verify).

### Speed / memory vs Go (AOT build, single lane, 19 testdata levels, `bench/compare.py`, same machine, nodes identical)

* parity cluster mode: time ratio 1.19 (Go 37.8 s, C# 44.9 s); default fast cluster proofs: **1.11** (36.5 s vs 40.4 s);
  per level 0.58x–1.36x; memory 1.5–3.2x lower than Go (e.g. 29.7 vs 96–101 MB on Sasquatch_IV_50 #42).
* where the time goes (`SOKSOLV_PROF=1`): box search + push-dead tests ~55%, advisor verification (late cluster/dead-zone checks) ~22%,
  room-pair score ~17% on wide levels. Go computes the room score incrementally per child (fa2rooms.go, ~600 lines, verified equal to the
  full recompute in Go itself); the C# port recomputes `festRoomsFull` per candidate — exact but the main remaining gap (todo).

### The anytime lane (Go fa2lane.go, fa2stream.go; `Fa2/Fa2Lane.cs`) — the portfolio's fa2 lane, `-strategy fa2 -fa2-lane-solo`

Go's portfolio does not run the plain engine: `fa2LaneRun` runs several fa2 engines on one core, alternating 1024-expansion slices on a
`baton` (the C# `Baton`, `Macro/MacroAlt.cs`, now carries Go's slots 0..2 + stream slots, `add`/`spawn`/`maxTurns` and the memory ring):

| slot | engine | plan |
|---|---|---|
| 0 | `v2` | fa2's own v2 plan, from t=0 |
| 1 | `v2` on a preset | the macro lane's complete plan4 event list (`Fa2PlanBoard`, published by `Fa2PublishPlan` in `RunMacro` under Go's `fa2PublishPlan` conditions: not the alt engine, complete, packed, non-empty); started by engine 0's yield once published. `-fa2-lane-solo`: kind `p4own`, plans the default plan4 itself in baton slices (`Fa2OwnPlan4`) |
| 2 | `fest` | Festival-style plan4 (festsink + roomsep), planned in its own slices (8192 planner expansions per slice); dropped when its list equals engine 1's (`-fa2-festplan-dedup`) |
| 3.. | `stream:b`, `stream:bf`, `stream:fsbf` | exp-690 plan stream: sources planned in slices (b = plan4 levers BestPast/NewCell/NoNull/RevPlay/PullDead, retry plain best-first; bf = plain best-first; fsbf = Festival-style best-first), deduped by event list, then searched under the stream schedule (2,048-expansion trial, doubling rounds ordered by Hall credit; the old engines keep half the slices) |

All lane engines use the wide key layout (`fa2Wide`: 12-bit packed field). Memory: one shared pool (`Baton.RingOver`: while the engines' bytes
exceed the lane share the engine longest without improving is retired, so the last one gets everything); after a lane memory death with time
left the lane revives once as a single plan4 engine (`Fa2P4Only`). `-fa2-lane-solo` (with `-nodes N`) bounds the lane by `N/1024` baton
turns, which makes it deterministic and node-comparable with Go. Planner additions in `Planner4`: `Bf`, `P4Levers` (BestPast, NewCell,
NoNull, `PopReject` = RevPlay corral filter + PullDead frozen-group filter).

Parity (`bench/lane-parity.py fa2 "-fa2-lane-solo" 400000 bench/fa2lane-boards.tsv`, unpatched Go vs C#; `-nodes 400000` = 390 turns):

| board | winner (Go) | nodes_expanded Go = C# | pushes |
|---|---|---|---|
| Sonic -3- #26 | engine 1 (p4own) | 3733 | 775 |
| Sonic -3- #43 | stream b | 3724 | 755 |
| Sonic -3- #18 | stream b | 4186 | 474 |
| Frantisek Pokorny #3 | engine 1 (p4own) | 3714 | 388 |

and the 24 other testdata levels at `-nodes 30000`: 24/24 identical solved / nodes_expanded / pushes (unsolved ones stop on the same turn count).
The plain engine does not solve Sonic #18 within the lane's 4186 expansions (xunit); Go's plain `-strategy fa2` times out on all four. Portfolio (`-t 60`, loaded 4-core box): the fa2 lane wins
Sonic #26 in 15 s, #43 in 39 s, #18 in 42 s, Pokorny #3 in 17 s (the lane gets the macro lane's plan, so it uses fewer expansions than solo: 1685 / 5772 / 5210 / 1666).
xunit: `tests/Soksolv.Tests/Fa2LaneTests.cs`.

### Not ported / differences
* Lane flags: `-fa2-plan-stream`, `-fa2-stream-sources`, `-fa2-festplan(-dedup/-slice)`, `-fa2-ring`, `-fa2-ring-revive`, `-fa2-lane-any`, `-fa2-lane-solo` exist; `-fa2-ring=false`
  uses a simple per-engine split of the lane share (Go: same), the elastic pool (`-elastic-*`: borrowing above the lane share, exp-710) does not exist in the port,
  so the ring retires an engine where Go would first borrow, and Go's *further* revives (each needs a 25% larger share) never happen with a fixed budget.
* Go's relay / `-revive-root` (re-rooting a revived lane on a posted board) is not ported (the revived lane always starts from the original root).
* Plan4 levers `ConnAdv` and `Explorer` (exp-689) act only with the Festival-style plan and none of the default lane sources enables them: not ported.
* `-fa2-dz` modes other than `share`, `Plan4Scope`/`-plan4-scope macro|fa2` (exp-742) not ported.
* Experiment flags off by default: planner `v2ng`, `-fa2-hall-sup`, `-fa2-mobility=false` (last key = goal distance), plan files, replay modes.
* Time-dependent behaviour: planner budget = min(1 s, t/10) (as Go); the lane's engines share one wall clock; nothing else in the engines reads the clock.

## factor lane (`-strategy factor`) — Go factor.go (exp-645)

Boards whose live squares (pull flood from the goals) split into >= 2 non-trivial static box components (a component with boxes != goals).
Each component is solved as its own level (the other components' boxes absent, trivial components as walls then absent) by a ladder of
engines — fa2, macro, reverse (private, `MaxNodes = cap*16`), novelty — under escalating node caps (steps 1k..8k, 16k..32k, 64k..128k,
round robin); the plans are scheduled on the real board by a depth-first search over (plan index per group, box set of each small
group, player region); stuck groups are re-planned with the other boxes frozen as walls, planned by another engine (`altEngine`), or
merged with the group that blocks the player. Gate (`FactorLane.Gate`): 224 of the 13,315 levels (`bench` scan of LTS+OTS).
Code: `Search/Factor/FactorLane.cs` (lane, scheduler), `Search/Factor/FullSolver.Sub.cs` (sub-engine entry points).

* **Resumable sub-engines**: Go keeps each sub-level's macro/novelty solver alive between caps (`s.resume`) and the fa2 engine paused on a
  baton (it yields every 1024 expansions). C#: `MacroSearch` is now resumable (`mStarted`/`SubRunMacro`, node limit raised per call, deadline
  relative to the call, `MExpired` follows Go's `expired()` — a node limit no longer disables the clock in timed mode); the fa2 engine runs on a
  thread with the lane's `Baton` (yield added at the 1024-expansion mark, `Fa2Runner.RunTo`).
* **Parity** (`bench/lane-parity.py factor "" 20000`, unpatched Go, `-parity` cluster mode): **12/12 gated levels identical** (solved, nodes,
  pushes), incl. Sasquatch_50 #29 (596 nodes) and unsolved 20000-node pools; goldens in `tests/Soksolv.Tests/FactorTests.cs`.
* **Speed** (AOT, equal work, `-nodes 20000`, 8 gated levels): **1.26x Go's total time** (C# 114.9 s vs Go 91.1 s); per level 0.74x–1.34x
  (Microban_155 #80 0.74x, Sasquatch_50 #29 1.13x, Sasquatch_50 #46 1.17x, Sasquatch_IV_50 #47 1.34x: 73.1 s vs 54.6 s). The time is the
  sub-engines (macro/fa2 box search on wide boards), whose speed work is tracked in `docs/macro.md`. Go's peak memory on these levels is
  37-950 MB; the C# column printed 0 MB at measurement time (PeakBytes was not filled; fixed afterwards, not re-measured).
* Portfolio: lane `factor` (not solo) joins gated boards (`PortfolioOptions.Factor`). Not ported: `-factor-alt` (off by default).

## dive lane (`-strategy dive`) — Go dive.go (exp-691/693)

Landmark-phased greedy *backward* search on the pull view: landmarks are real goals that are not start squares; while one holds a box
(E > 0) the search is one zero-weight greedy queue on (fewer E, fewer U, larger matching distance D), then nodes join two FESS-style
return axes (R1: boxes on start squares / least matching distance to the start squares; R2: chain prefix / largest D), every fourth
pop from the dive queue. The default lane runs two engines — base and the "A" dive (strategy A's crowding/box-gap-box terms) — alternating on a baton
(1024-expansion slices, each with half the node budget). Gate: solved-board peel depth of a start-empty goal >= 10 (315 of 13,315
levels); on gated boards the dive replaces the reverse lane (`DiveReplace=reverse`).
Code: `Search/Dive/` — `FullSolver.Dive.cs` (loop, queues, features, pair runner), `DiveAssign.cs` (Hungarian matcher with dual reuse:
`matchPrime`/`matchChild`), `PullFest.cs` (Festival push distances with player access, exact single-box reach via `HubReach`, `pullZoneDead`
root filter). The box search is the macro engine's pull mode (`MBoxSearch` with a dive visitor).

* **Parity** (`bench/lane-parity.py dive "" 20000`, solved/nodes/pushes identical): testdata 22/22, LTS sample 40/40, dive-gated sample 38/40 —
  the two exceptions (Galadriel #29 with 119 boxes, Sokodeal #52 with 212 boxes) never finish their setup within Go's 120 s either
  (Go reports 0 expansions at the deadline); C# needs ~30 s / ~130 s. One quirk mirrored on purpose: Go evaluates strategy A's term for
  the *roots* after clearing the box map (so it is 0 there).
* **Speed/memory** (AOT, equal work `-nodes 20000`, testdata): **0.89x Go's time** (10.1 s vs 11.3 s), mean peak memory 4.9 MB vs 19.2 MB.
* Portfolio: lane `dive` on gated boards (reverse dropped). Not ported: perimeter posts/meetings of the dive's states, the revive ring on
  memory deaths, `-dive-ineff`, `-dive-share`.

# `hf` / toward (thirteenth fork) — `-strategy hf`

Go's `-strategy hf` (exp-188): FESS on the real level ranked against a *target board* — pull for N/3 expansions, take the pull search's best
state (boxes, player, backward tail), then run the macro engine in **target mode** for the remaining 2N/3 (`fess_toward.go`,
`fessTowardReal`), completing with `meet.Complete(target boxes, prefix end, tail)` when the target board is reached.

## What was ported (`Search/Toward/`, hooks in `Search/Macro/*`)
* `FullSolver.Toward.cs`: `SetTarget` (`tgtDist` per target square), `OnTarget`, `HotRel` (hotspots against the target), exact min-cost box->target
  matching (Hungarian; `MatchParent`/`MatchChild` reuse the parent's duals exactly like Go's `incremental_match.go`), `HfFrozenOff`,
  Festival's HF scheduling tuples (`hfOwn`/`hfBest`, `HfBetter`, cell = best-ancestor (regions, boxes on target)), `CompleteTarget`, `BestTarget`
  (pull side) and the standalone driver `FullSolver.SolveHf`.
* `FullSolver.TowardPrune.cs`: Festival's inefficient positions (`festTunnels`, `festInefficient`) and the `DiagDeadChecker` hook (Go default
  `-diag-dead=target`: toward searches only).
* `FullSolver.FestCorral.cs`: Festival's component-growing PI-corral (`corral_fest.go`).
* Engine hooks: target-count `MPacked`, HF cell in `MAdd`, parent/child score overrides + `HfNoReturn` + one-advisor + unweighted-3/4 in `MOpen`/`MVisit`,
  best-so-far orders, target completion in the search loop; no plan / no displacement / no plan4 in this mode (Go `noPlan`, `hfRank`).
* CLI: `-strategy hf` with Go's switches (`-hf-festival=false`, `-hf-no-return`, `-hf-fest-corral`, `-hf-frozen-match`, `-hf-fest-sched`, `-hf-unweighted`,
  `-hf-match-first`, `-hf-one-advisor`, `-hf-best-fest`, `-hf-fest-ineff`, `-diag-dead=false`), `-no-meet`.

## Parity (deterministic `-nodes N`, `-no-meet`; `bench/hf-parity.py`; Go side = `bench/hf-ref/build.sh` patched copy that prints pull/toward stored counts)
Compared: solved, toward nodes, pushes, pull stored, toward stored, target_on_start, target_tail.

| configuration (Go flags) | testdata (19) | LTS sample (40) |
|---|---|---|
| reduced: `-hf-festival=false -diag-dead=false` (target mode alone) | 19/19 | 40/40 |
| `-hf-festival=false` (+ diag-dead) | 19/19 | |
| + `-hf-no-return` / `-hf-frozen-match` / `-hf-match-first` / `-hf-unweighted` / `-hf-one-advisor` / `-hf-best-fest` (each alone) | 19/19 each | |
| + `-hf-fest-sched` | 19/19 | |
| + `-hf-fest-corral` | 19/19 | |
| bundle minus fest-corral (`-hf-fest-corral=false`) | 19/19 | 40/40 |
| **default (all features), N=3000** | **19/19** | **40/40** |
| **default, N=15000** | **19/19** | |

(`-hf-fest-ineff` was only exercised inside the full default bundle runs, which include it.) Go's `hf` is *not* deterministic when a meeting
resolves the level (it races a drain goroutine), hence `-no-meet`; `hf-parity.py` skips levels where two Go runs differ.

## Speed / memory (AOT, equal work: `-nodes 15000`, 19 testdata levels, same machine, best of 2)
Go 9.4 s, C# 8.4 s => **0.90x** (worst levels 1.3x: Microban_155_31, Sasquatch_VI_50_24). Before the incremental matching repair it was 1.02x. Memory:
the C# CLI does not yet report `peak_memory_mb` for `hf` (not measured).

## Not ported
* The portfolio `toward` lane: it is a retargeting loop (`main.go` ~l.930: `RetargetReuse`, `retargetTo`, commitment windows, `towardStop`, `RetainFwdMail`
  previous trees) fed by the pull lane's *live* best state (`meet.Best`) plus meetings, not a standalone search. `hf` is its deterministic standalone form
  and is what is ported; the portfolio keeps its existing lanes (no `toward` lane).
* Meeting (`meet`) hooks inside the toward phase (forward adds / pull drain); `hf` runs `-no-meet` only.
* `hub-pull`, `hub-gen`, `hub`: not started in this fork (they need pullfest `pfOn` (400 lines), `hubrace`/`hubstrata`/`hubgen`/`hub`/`hfsched` (~2.8k lines)
  on top of the toward machinery now available; see the scope table above).

## Hub family — status after the 14th fork (pfOn leaf functions only)

**Determinism finding (blocks exact `-nodes` parity for the hub lanes).** `-strategy hub-pull` and `hub-gen` ignore `-nodes`
(only hubgen.go:858 reads `NodeBudget`); they run on wall-clock windows (`hubUnit(T)`, doubling slices, idle rings, `reviveLoop`), and two
identical runs of the unmodified Go binary expand different node counts (hub-pull 475,136 vs 495,616; hub-gen 139,264 vs 126,976 on
Holland_81_27, `-nodes 3000 -t 20`). Exact fingerprint parity is therefore only possible against a *patched* Go copy that bounds the
solver by expansions and disables the timed windows — i.e. after the engine hooks below exist.

**Ported and verified exactly (commit below):** `Search/Hub/PfFest.cs` = the leaf functions of `pullfest.go`:
`pushDistances` (Festival's player-aware push distances, `-pf-exact-dist` default), the matching-distance table `pfDist`, `pfHot`
(boxes no player can pull), `pfBicon` (free squares on no cycle), `pfSpreadSum`, the `pfTuple` order (`pfBetter`) and the packed
`pfScore`/`pfFromMove` mobility key. Test `PfFestTests.PullFest_LeafFunctions_MatchGo` compares against goldens dumped by Go
(`pfdump_test.go` in a scratch copy of `.reference`, `tests/Soksolv.Tests/golden/pffest.json`): pfDist checksum and non-negative count per
level + `pfHot`/`pfBicon`/`pfSpreadSum` on 8 pseudo-random box sets per level, 18 testdata levels (144 samples): all equal.

**Not ported (engine hooks of `pfOn`, each a branch next to the existing `hfRank` branches in `Macro/FullSolver.Macro*.cs`):**
`pfAdd`/`pfReparent` (node tuples, best-on-path, bucket = `project(oop=best.reg, connectivity=best.rooms)`), root scoring (`pfInit`, `rootBare`),
`open()` parent/child scoring (`pfFill`, `hfMatchParent/Child` dist, `pfScore` into oop/room/hot/mobility), the single Festival advisor
with board-order ties (`pfFestAdv`), `m.b/m.t` sort keys, `pfInefficient` dead reason (ported as `FestInefficient` for hf), start-zone
filtering (`PFReach` exact reach, `PFZoneDead`), `pfBetter` best-so-far in the frontier, type-exploration period `pfSty.types`,
`festRooms` (`-pf-fest-rooms`), revive-diversify skipped for pfOn. Then `hubrace.go` (393), `hubstrata.go` (255), `hubprobe.go` (530),
`festb.go` (214), `hubgen.go` (1037), `hub.go` (1112), `hfsched.go` (58) — about 3.6k Go lines — and the portfolio `toward` retargeting loop.

**Suggested method for the engine hooks:** a patched Go copy (like `bench/hf-ref/build.sh`) that adds `SOKSOLV_PFON=1` to `-strategy pull`
(sets `ps.pfOn=true`, `pfSty=festXStyle()`) so the Festival-order pull search can be fingerprint-compared under `-nodes N`, then `hubstrata`
(deterministic), then the timed `raceAlternate`/`hubLane` with a documented solve-rate/time equivalence.

### pfOn engine hooks — reference built, hook map for the next worker

**Reference:** `bench/pf-ref/build.sh` builds `$SCRATCH/soksolv-pf` from a copy of `.reference` where `SOKSOLV_PFON=1` makes `-strategy pull`
run the pull solver with `pfOn` + `festXStyle()` (exactly how `hub-pull` builds it, main.go:1093). It is deterministic under `-nodes`
(two runs identical) and pfOn changes the search (Holland_81_43 at 2000 nodes: stored 690 / generated 11864 with pfOn vs 1038 / 11038 without).
Compare with `bench/lane-parity.py pull "" N` after pointing GO_SOKSOLV at `soksolv-pf` with SOKSOLV_PFON=1 and adding a C# switch
(suggested: `-pf-on`, set on `FullOptions` as `PfOn`, valid with `Pull`).

**Hook map (Go site → C# analogue; each pfOn branch sits beside the existing hfRank branch):**
| Go | what | C# place |
|---|---|---|
| solver.go:1658 / pullfest.go `pfAdd` | node tuple `pfOwn`, best-on-path `pfBest`, bucket = `project(oop=best.reg, connectivity=best.rooms)`; root scored on its own board (`rootBare`) | `Macro/FullSolver.Macro.cs:253-255` (hfRank bucket/cell) |
| pullfest.go `pfReparent` | reparent keeps best-on-path | `Macro.cs:228` (`HfSchedReparent` analogue) |
| fess_search.go:365 | frontier best-so-far uses `pfBetter(pfBest)` | `Macro.cs:374` |
| fess_moves.go:77-90 | parent score = `pfScore(pfTuple{reg: s.reg[id], rooms: parent.room, dist: hfMatchParent})` filled by `pfFill`; `parent.conn = reg` (pfAdvFix) | `MacroOpen.cs:64-71` (hfRank parent block) |
| fess_moves.go:304-325 | child score = `pfScore` of `{m.r, m.room, dist: hfMatchChild}` + `pfFill`; `rootBare` branch | `MacroOpen.cs:~469` (hfRank child block) |
| advisors.go:104 | single advisor: best child better than parent, ties in board order (`m.b`, `m.t`), skips stored children (`PFFestAdv`) | `MacroOpen.cs:121` (hfRank one-advisor) |
| fess_moves.go:464, 785 | no extra zero-weight advisor under `pfFestAdv`; sort keys `k.x,k.y = m.b,m.t` | `MacroOpen.cs` rev-group weight + sort key code |
| fess_moves.go:948 | `PFIneff && pfOn` → `pfInefficient` dead reason | `MacroOpen.cs:558` (`FestInefficient`, already ported for hf) |
| fess_search.go:535-538 | `PFReach` / `pfZoneDead` start-zone filtering of roots | pull root setup in `Pull/FullSolver.Pull.cs` |
| fess_search.go:670, 826-831 | pfOn type-exploration period `pfSty.types` | Macro types code |
| pullfest.go `pfFill`/`pfMatch`/`pfInit` | tuple completion (hot, bic, spread, rooms=`festRooms` when `PFFestRooms`) | **ported**: `Search/Hub/PfFest.cs` (+ port `festRooms`) |
Ported leaf pieces are exact (PfFestTests). After the hooks: `hubstrata` (deterministic, ~255 lines), then add a node-slice switch to a patched
Go (`SOKSOLV_NODESLICES`: replace the wall-clock slices of `raceAlternate`/`festbAlternate`/`hubLane` by expansion counts) for the timed lanes.


## Hub family — status after the 15th fork: pfOn, strata and `hub-pull` ported (`-strategy hub-pull`)

**Step 1 — pfOn (Festival-order pull), exact.** `Search/Hub/FullSolver.PfOn.cs` (+ hooks in `Macro/FullSolver.Macro*.cs`): node tuples
`pfOwn/pfBest` and bucket = `(best.reg, best.rooms)` (MAdd/dup reparent), `MNoteBest` by `pfBetter`, parent/child scoring
(`MatchParent/MatchChild` against `pfDist` via `tgtDist`, `PfFill` = `festRooms` (Festival's score_rooms, flood version) + spread key + hotspots),
the single advisor (best child better than the parent, ties in board order `b`,`t`, stored children skipped), sort key `(b,t)` instead of `plen`,
`pfInefficient` dead reason, `pfReachInit` (HubReach narrows the start-square matching), `liveZoneRoots` (`pullZoneDead`, 1000 positions),
type exploration every 8th selection (`FessHeap.Remove` = Go `heap.Remove`, xorshift `Rnd`, seed `RngSeed`; hub lanes use `RevSeed(k)`).
Switch: `FullOptions.PfOn` / CLI `-pf-on` (with `-strategy pull`). Reference: `bench/pf-ref/build.sh` (`SOKSOLV_PFON=1`); compare with
`PARITY_FULL=1 GO_SOKSOLV=.../soksolv-pf SOKSOLV_PFON=1 CS_EXTRA=-pf-on bench/lane-parity.py pull "" N [list]` (solved, expanded, pushes, stored, generated,
duplicates):

| N | testdata (22 files) | LTS sample |
|---|---|---|
| 1 | 22/22 | 296/296 (whole sample list) |
| 10 / 100 / 1000 | 22/22 | 42/42 (every 7th level of the sample) |
| 20000 | 22/22 | 42/42 |

(`GrigrSpecial_40 #40` spends > 60 s in setup under pfOn in Go as well — `pushDistances` on its large board; excluded from the sample runs.)

**Step 2 — hub strata, exact.** `FullSolver.Strata.cs`: `Strata` tables (v0 room/goal signature, v1 half-depth ancestor), `StrataOffer` from `MNoteBest`,
`BoxSig`. `-strategy hub-strata -hub-strata-dump F` (+ `-nodes N`) writes the same dump as Go: byte-identical on all 22 testdata files at N=5000
(18 unsolved dumps + 4 levels solved by both), goldens in `tests/Soksolv.Tests/golden/strata_*` (`HubTests`: `HubStrata_DumpMatchesGo`).

**Step 3a — `hub-pull` = `raceAlternate`, exact in node-slice mode.** `FullSolver.HubRace.cs`: `SolveHubPull` (revive ring on `memory` / `festb ended`),
`HubPullConfig` (pull slices, base forward tree aimed at `BestTarget`, strata picking never-tried first then progress per expansion, `RaceTrial` with
budget doubling, process-wide tried-strata table), `NewTowardReal`/`TowardRun`. Timing: **wall clock by default** (festbUnit 250 ms, forward slice = 2 pull
slices, as Go); `-hub-node-slices K` (`FullOptions.HubNodeSlices`) replaces every wall-clock decision by expansion counts (pull slice = K pull expansions, forward
"time" = forward expansions; `-nodes N` caps the lane's total expansions). Reference: `bench/hub-ref/build.sh` (patched `raceAlternate`, env `SOKSOLV_NODESLICES`,
prints `HUBRACE ...`; `SOKSOLV_S1TRACE=1` prints one `S1 ...` line per expansion, comparable with C# `SOKSOLV_S1=1 SOKSOLV_S1TRACE=1`); run Go with `-no-meet -lane-revive=false`
(and `-retarget-reuse=false` + `RETARGET_REUSE=0 bench/hub-parity.py` for the no-reuse ablation).
`bench/hub-parity.py SLICE NODES [list]` compares solved, pushes and the counters (pull/base/forward expansions, trials, strata, reached, extensions, retries,
shared-table skips, base runs).

Retarget reuse (exp-299, Go default) is ported: `RetargetTo` (`Toward/FullSolver.Toward.cs`: re-keys every stored node of the base forward tree to the new
target, fresh unopened frontier entries `move -1`, `retargetNodes`), the reuse branch of `MAdd` (previous-graph duplicates reparent on a better cell / shorter path and always return -1),
`alreadyUsed` children in `MOpen` (moves into previous-graph nodes that cannot improve are pre-marked used; `MvLeft` counts the rest) and `OpenFrontierEntry` for lazily opened nodes.
It matters: without it Go itself solves 2 fewer testdata levels in 10 s (Holland_81_43 needs the reused tree).

Not ported in this step (all Go-side behaviours the C# hub-pull lacks): meetings between hub-pull and the other lanes
(the forward toward search has no `meet` hooks; `Back`/`Fwd` owners 4/5 do not exist), `relayBack` (off by default in Go anyway), the memory elastic budget
(`budgetP` shares: forward trees only count against `BudgetBytes` via `PeerBytes`). Portfolio: opt-in `-hub-pull` lane (`PortfolioOptions.HubPull`).

**Engine fix found by the node-slice parity (affects every macro-engine lane run in slices / with a cancelled window):** Go's `deferReopen`/`resumeWindow`
(`ResumeWindowFix`, default on): when a slice (or a node limit) ends in the middle of reopening a node's next move window, the exhausted window survives as a
frontier entry (`move = -2`, weight `w`, `lazyScore`) that reopens it on resume. The C# macro engine dropped such windows (it only mattered for
resumed searches: pull slices, hub trials/base trees; `-nodes` single runs never resume). Ported: `DeferReopen`, `LazyScore`, `OpenFrontierEntry`
(`Macro/FullSolver.Macro.cs`), also in the type-exploration pick. Before the fix hub-pull diverged by +-1 stratum at some slice boundaries; after it matches.

**Wall-clock mode (the default) — what is mirrored from Go:** `festbUnit` = 250 ms pull slices, a forward slice is 2 pull slices (here: forward time >= 2 x the
pull slice before the pull tree runs again; `pullSlice = max(festbUnit, fwdT/2)`), `roundEnd(slice, deadline)` clipping, trial/base budgets in expansions
(these are not wall-clock in Go either), `StallScale = t/600` (set by the CLI/Portfolio for `-t < 600`; stall finishing runs only in toward trees and never
in node-slice mode), memory: every tree counts the lane's other trees (`FullOptions.PeerBytes`) against `BudgetBytes`, lane revive ring (`memory` / `festb ended`
-> fresh pull tree, `RngSeed = RevSeed(k)`).

### hub-gen / hub ported (16th fork) — `-strategy hub-gen|hub`

Files: `Search/Hub/FullSolver.HubGen.cs` (hubgen.go generator: `HubGen`, own node store, cell-alternating heap, 48-state pull walks, `Tail`), `FullSolver.Hub.cs` (hub.go: pool,
`HarvestG/HarvestOne`, `Score`, `Admit`, `Nominate`, forward contexts `HubCtx`, `WindowCheck`, idle ring), `FullSolver.HubEntry.cs` (`SolveHub` = Go `festbRun`: ring of configs, hub
configs and — after a config ended `hub idle` — odd configs `FestbConfig` = `festbAlternate`; revive on `memory`/`hub idle`/`festb ended`/`hub ended`; `SolveHubGenOnly`).
Engine support: `RegionsRel` + `SetTargetPockets` (Go `regRel`/`tgtPocket`: `Regions()` in a hub forward context ignores components made only of target-sealed pocket cells; used for the
root and for children with > 1 regions), `NewTowardReal(regRel: true)`, `FullOptions.PfSpread` (hub-gen's pull solver has no spread key; hub-pull's festXStyle D has).

**Parity (exact).**
* Generator (`bench/hubgen-ref/build.sh` -> `$SCRATCH/soksolv-hubgen`; `bench/hubgen-parity.py N [list]`; `-strategy hub-gen -hub-gen-only -nodes N -lane-revive=false`, `SOKSOLV_GENDET=1`):
  the fingerprint line = expansions/created/dupes/nodes/candidates/best id, an FNV checksum over **every node** (parent, move, player, regions, trapped, mobility, bicon, far, on-goal, depth),
  the exact-reach class count, pool size after an unbounded harvest, per-tier counts, and the top-5 pool hubs (cut, pinned, trapped, dist, tier, pocket flag, node counts, reach-feasible):
  testdata 24/24 at N = 50 / 1000 / 20000, LTS-42 list 42/42 at 3000, hard.tsv (28 levels) 28/28 at 20000. This also covers `HubReach.Counts/Ok/Feasible` in the generator, `pfInefficient`,
  `harvest`, `score`, `admit` (strata signatures), `hubTier`.
* Lane (`SOKSOLV_NODESLICES=K` in the same patched Go: forward slice = K expansions, generator burst 4K, generator slice = half the round's forward expansions, unbounded harvest, no idle sleeping,
  `-nodes N` caps generator + forward expansions; `bench/hub-parity.py` with `HUB_STRATEGY=hub-gen GO_HUB=.../soksolv-hubgen`, C# `-hub-node-slices K`): compared solved, pushes and 23 counters
  (nominated/committed/reached/abandoned/extensions/memfull/exhausted/tail/infeasible/reachrej/fallbackrej, generator expanded/created/dupes, forward expansions, rounds, idle rounds, rescans, pool,
  scanned, seen, eligible, best_on): testdata 24/24 at slice/nodes 256/60000, 1000/150000, 64/20000. Goldens in `tests/Soksolv.Tests/golden/hubgen_1500.txt`, `hub_slices512.txt` (`HubTests`).

**Timing (default).** Wall clock, mirroring Go: `hubUnit(T)` = clamp(T/12, 2 s, 30 s) (10 s unlimited), forward slice q = U/4, generator burst `T * 0.15`, harvest budget `lastRound/20` (first 1.5 s, rescans 0.5 s),
backward slice = half the round's forward time, idle back-off 1..64 ms doubling and `HubIdleK = 4` rounds at the cap end a config (`hub idle`), `StallScale = t/600` reaches the forward trees (stall finishing only
in timed mode). Windows are expansion budgets (`HubRaceUnit` 4096, doubling while the context improved in the window's second half). Memory: generator cap 0.75 x lane budget, pause the generator at half the
budget, forward trees count the generator and the other context against `BudgetBytes` (`PeerBytes`).

**Portfolio.** Lanes `hub-pull` (default ON now; `-no-hub-pull`), `hub-gen` (default on; `-no-hub-gen`), `toward` (`-no-toward`; needs the pull lane). Memory weights as Go's `laneShares`
(reverse 3, full 3, every other lane 1). `toward` = `SolveTowardLane` (Go main.go "toward": waits for the pull lane's published best state — `FullOptions.PublishBest`, Go `publishPullBest`, at most
every 100 ms — builds a target-mode macro engine, retargets (`RetargetTo`, tree <= 16384 nodes) after a doubling minimum slice 500 ms << (runs-1) when a newer target exists). Meetings: the hub lanes'
forward trees probe/post on `Net` (`MeetOwner` 4 = hub-gen, 5 = hub-pull; `MeetNet` has 6 mailboxes), hub-pull's pull tree and `festbAlternate`'s pull tree add to `Net.Back` (`BackOwner` 5 / 4) and
complete meetings between forward slices (`PullDrain`; Go: a drain goroutine). (The toward lane meets and keeps `RetainFwdMail` previous trees since the 17th fork, see the last section.)

**Not ported / known gaps.** The generator-only config of the lane never runs the pull search (as Go); `-hub-inject`, `relayBack`, the idle-ring record keeping (`hubRec`, trace extras), `RetainFwdMail`
(mail-only), elastic memory (`budgetP` shares by lane), the toward lane's meetings and `towardStop` mid-slice polling (here: 50 ms slices).

### hub-gen / portfolio results (16th fork; shared 4-core Xeon with load average 9-16 from other agents: counts are noisy, compare counts first)
* **hub-gen alone, real wall clock** (`bench/hub-timing.py hub-gen 10 3`, JIT build, Go `-procs 1`): testdata 24 levels: Go 54 / C# 55 solved runs of 72; hard.tsv (28 levels): Go 27 / C# 27 of 84 (same set of
  solved levels). Time on solved levels: JIT start-up adds 0.1-0.5 s on quick levels (Microban_155_65 0.07 s vs 0.41 s) and 1.0-1.7x on mid levels; with the AOT build the slow solves are 0.9-1.4x Go
  (Sasquatch_III_50#30 3.85/3.49 s, VII_50#38 2.22/2.37 s, VI_50#34 1.95/1.99 s, V_50#44 3.85/5.26 s, Aymeric_273 1.48/1.77 s; Go/C#).
* **Portfolio vs Go** (`bench/portfolio-cmp.py 10 only_go_r4.txt 3`, AOT build, Go `-t 10 -procs 4`; the 25 boards Go's portfolio solves and the previous C# portfolio did not): Go 39 / C# 32 solved
  runs of 75. Boards solved by both: 15 of 25 (Sasquatch VIII#35, Small chessboards#37, SokoStation#222, Sokoban Revenge#212, Sonic -3-#19, Sven Egevad#1903, Bagatelle 2#7, beear#91, IAG#6, ...).
  Go-only after this fork: Sasquatch_50#40, Sven_1623#1560, Kevin -01-#26, Sasquatch XI#15 (Go solves them in 2-9 s but with a different winning lane from run to run — pull, fa2, hub-gen, toward — i.e. marginal under
  load; repeating Go alone gave 1/3-3/3). C#-only: Sasquatch II_50#10, Premysl Zika#146, Primus gradus#56. The C# portfolio also runs the `full` lane (Go's `fullLane = false`) and has no
  `-procs`: ~11 threads on 4 cores vs Go's 8 lanes; `-no-full` / `-no-reverse` switches exist for experiments (Kevin -01-#26: novelty alone solves it in 4.3 s in both; in the C# portfolio each lane gets
  ~1/3 core). `SOKSOLV_LANE_DEBUG=1` prints every lane's result.

### hub-pull results (15th fork; machine: shared 4-core Xeon, JIT build, `-strategy hub-pull -procs 1 -t 10`, 3 runs per level)
* **Node-slice parity** (`bench/hub-parity.py`, retarget reuse on, vs the patched Go): testdata (24 files) 24/24 identical at slice/nodes 256/100k, 1000/120k, 4000/150k, 1000/20k;
  no-reuse ablation (`RETARGET_REUSE=0`, 512/60k) 24/24; LTS 42-level list at 1000/60k 42/42. Compared: solved, pushes and the 11 HUBRACE counters (pull/base/forward expansions,
  trials, strata created/kept, reached, extensions, retries, shared-table skips, base runs).
* **Real wall-clock behaviour** (`bench/hub-timing.py hub-pull 10 3`): testdata 24 levels: Go 54 / C# 54 solved runs (of 72); the 28 hard levels (`hard.tsv`): Go 27 / C# 31 solved runs of 84
  (C# solved Sasquatch_50 #30 3/3, #39 1/3, Sasquatch_VII_50 #38 3/3 where Go did not; Go solved Sasquatch_VII_50 #27 3/3 where C# did not — scheduling-sensitive levels).
  Time per solved level is higher in C# on the quick levels (JIT start ~0.1-0.5 s; e.g. SokEvo_107_55 0.28 s vs 0.40 s) and comparable on the slow ones (Holland_81_43 3.5 s vs 4.5 s).
  Peak memory (reported tree bytes): Holland_81_43 38 vs 27 MB, Grigr2002_40_24 26.5 vs 25.6 MB.


---

# relay lane (`relay`, Go relay.go / relaytrial.go / relayback.go / relaysupply.go; exp-744/747/761/767)

Code: `Search/Relay/` (`Relay.cs` bank + helpers, `RelayRunner.cs` scheduler + child process, `FullSolver.Relay.cs` solver hooks), small hooks in
`Macro/FullSolver.MacroOpen.cs` (note per expansion, 50 ms back poll), `Hub/FullSolver.HubRace.cs` (back state, final step), `Pull/FullSolver.Pull.cs`
(`PullView(..., RelayEnd)`), `Reverse/*` (`RootCell`), `Portfolio.cs` (bank, lane thread, back-trial filter), `Program.cs` (flags).

## What the lane is, when it runs (analysis of the Go code, default flags)
* It is **not a search**. It is a weight-0 portfolio slot (`shares["relay"] = 0`, no memory share, no core of its own; `laneShares` does not list it) that exists
  whenever `-relay-trial` (default **on** since 2026-11-13) and the run is the full portfolio (`-strategy all`). In every Go JSON the lane is listed; on a
  winner other than `relay` its summary is a bare `{end: "stopped", ms: 0}` and the trials are copied into the *winner's* `extra.relay`.
* **Posters.** The macro (laneID 1, both engines) and novelty (laneID 5) lanes track their best live board (most boxes on goals, ties smaller h) and, at 100k lane
  expansions and then at every doubling, post it with the moves from the start (`relayNote` -> `relayFlushID`: `frozen(b)` boxes on goals become walls = the
  *residual*; a post needs `residualLive`: every residual box reaches a residual goal alone + perfect matching). `-relay-fzset` (default on) additionally keeps the
  best board per distinct frozen-on-goal set (within 2 boxes of the best) and posts up to 3 more per milestone (`-fz` posts). `-relay-back` (default on): the
  hub-pull lane scans its pull tree into two strata tables (v0, v1), and at 20k pull expansions (then doubling) and when its pull tree ends posts the deepest unposted
  tip B with the backward suffix (B -> goals pushes). At most 64 posts (12 back). Forward posts are deduplicated by (box set, normalised player).
* **Scheduler** (`relayRun`, 250 ms tick): bank = `phi x elapsed` (phi = 0.125). Board order: every first attempt before any retry (`-relay-fresh-first`), forward
  before back, newest first; a board's attempt k gets a slice of `unit x 2^k` (unit 2 s); a trial starts only when `phi*elapsed - spent >= slice + over` (over = largest
  wall past a slice seen, 0.3 s), i.e. **not before ~18.4 s of run time**, and never in the last second. Back posts get one attempt. The trial is a **child process of
  the same binary** running the whole portfolio on the post's rows for `slice - 0.25 s` and killed at `slice + 0.35 s`; meanwhile the parent drops to
  `GOMAXPROCS(1)` and the child gets the parent's `-procs` (so the pair never runs more threads than without relay). Child `-mem` = 12.5% of the parent's (the trial waits
  while mapped memory + that exceeds 90% of `-mem`). Forward trial: child rows = original rows with X's boxes/player and the residual walls; solution = prefix + child's
  moves. Back trial: child rows = original walls/boxes/player with **goals = B**, `-relay-end=<suffix player cell>`: the child's backward lanes (pull view, reverse lane)
  root only in that player region, a forward solution must end in it (`relayEndOK`), and both backward lanes "exhausted" = `infeasible` (the board is retired); the composed
  solution is the child's moves + `meet.Complete` walk of the suffix (a region miss posts the child's end board as a forward board instead). Everything is verified on the original
  level; the winner is reported as lane `relay`.
* **Gating consequence.** The lane only ever does anything in runs longer than ~20 s, and each trial is >= 2 s of full-portfolio work on a board the main portfolio
  already reached: it matters for the long tail, not for the typical (< 10 s) board. `-revive-root` (the older exp-744 variant: odd ring restarts of every lane start from a
  posted board) is **off** by default in Go and not ported; `-relay-fa2`, `-relay-back-pull` (pull lane back posts), `-revive-root-*`, `-relay-dump`-census flags are off by default.

## C# port: what is the same, what differs
* Same: posting rules and milestones, residual construction (`RootRows`/`GoalRows`/`ResidualLive`), strata tips, board ranking, slice / bank arithmetic, child protocol (`-relay-child`
  exits when stdin closes, `-relay-end`, `-no-relay` for the child), end-region filter, infeasible retirement, composition, flags `-relay-trial[=false]`, `-no-relay`, `-relay-phi`,
  `-relay-unit`, `-relay-child-mem`, `-relay-back`, `-relay-fzset`, `-relay-fz-k`, `-relay-fresh-first`, `-relay-dump DIR`. The posts are **byte-identical to Go's** (see below), and
  on Life#39 (OTS) a 60 s run posts the same two boards as Go (hub-pull back tip depth 30 / suffix 190 / 9 on goals, then a novelty board with a 903-move prefix).
* `GOMAXPROCS(1)` for the parent has no .NET equivalent: during a trial the parent's lanes are *held* at their next `CancelFlag.Stopped` poll (`CancelFlag.Pause/Resume`;
  the relay lane polls `Raw`); a cancel releases them. The child gets the whole machine, the parent's lanes lose the same wall time as in Go.
* Library default is relay **off** (`PortfolioOptions.Relay == null`; the child process is the CLI image); `Soksolv.Cli` turns it on unless `-no-relay` / `-relay-trial=false`.
* The relay lane thread also ends when every other lane has ended (Go would wait for its 100-year deadline on an unsolvable `-t 0` run).
* Back-trial children: a *forward* lane (full/macro/novelty/fa2) that solves the child level but ends in the wrong player region is dropped for the rest of the child run (Go: its
  ring revives the lane and searches on); the backward lanes are rooted in the region so their solutions are right by construction. The pull lane's/hub-gen's own `relayBack` posting
  (`-relay-back-pull`) is off in Go and not ported.
* Not ported: `-revive-root*` family (`relayPick`, `rootOf`, `relayFix`/`relaySolution` prefix repair, `-revive-root-seed`), `-relay-fa2`, `-macro-revive` posting restarts (the C# macro lane has no
  memory-revive ring yet), `SOKSOLV_RELAY_BACK_DUMP`.

## Checks
| check | result |
|---|---|
| `bench/golden/relay-posts.sh`: Go `-strategy macro\|novelty -nodes 20000 -procs 1 -relay-dump` (first milestone 3000 in a scratch copy of `.reference`), 6 testdata levels x 2 lanes: all posts (order, lane/fz tag, rows incl. residual walls, move prefix) vs C# | 12/12 identical (`RelayTests.Posts_MatchGoDump`, 39 posts) |
| `bench/relay-parity.py` stock Go (100k/200k milestones) vs C# `-parity`, `-nodes 450000`: Sasquatch_IV_50_42 novelty (5 posts incl. fz), SokHard_163_36 novelty (3), Sasquatch_VI_50_24 novelty (1; at N=230000) + 7 lane/level pairs where the lane solves before 100k (0 posts) | identical |
| back trial end to end (known solution split in half -> B + suffix; child level solved by the C# portfolio with `RelayEndCell`; composed solution replays OK) | 3/3 levels (`RelayTests.BackTrial_*`) |
| scheduler with a stub child process: composition, invalid child solution (retried on the doubled slice), infeasible back board retired, pause/resume gate, portfolio with relay on solves and the lane exits | pass |

## Survey and demonstration (shared 4-core Xeon, load average 8-20 from other jobs: counts only, no timing claims)
Go binary = `.reference` built at HEAD; C# = Native AOT build; both with `-mem 4000 -t 30` (13 of the 30 Go runs used the default `-mem`), the first 30 boards of the "Go solves, C# does not"
list (`bench/relay-survey.sh`, `bench/relay-survey-summary.py`).
* **Go**: 7/30 solved in 30 s (fa2 x3, hub-pull x2, pull x2); **relay won 0**. The relay lane ran trials on 4 boards (all hub-pull back posts; 2 of them retired as `infeasible`
  in 0.1-0.2 s by the child's two backward lanes) and found nothing. At `-t 60` on 21 boards of the same list (Go solve time 17-130 s in the reference list): 3 solved (fa2), relay won 0, trials on 3 boards (Life#39: a hub-pull back tip then a novelty board, 2 s each, both unsolved; Sasquatch_VI_50#18; Sven_Egevad_Sharpen#123 retired as infeasible).
  Reason: a trial needs `phi x elapsed >= 2.3 s`, i.e. >= ~18.4 s of run time, each trial is 2 s of work and a board gets its second attempt (4 s) only after another ~30 s of bank.
* **C#**: 0/30 solved in 30 s (these boards are C#-unsolved by construction: the fa2 anytime lane and a few hub details are not ported; relay is not the cause), relay trials ran on 19/30
  boards (Go's JSON only reports a relay trace when a trial ran or the lane stopped in time, so Go's per-board post counts for the untried boards are not known from this survey), 0 relay wins. Back trials agree with Go: on the 4 child levels
  of SokHard_163_36 that C# posted (`SOKSOLV_RELAY_BACK_DUMP`), Go and C# both answer `infeasible` (`-relay-end`); on Sven_Egevad_Sharpen#123 both retire the hub-pull tip as infeasible.
* **Residual children solve in both**: the 5 boards novelty posts on Sasquatch_IV_50_42 (`-relay-dump`), run as stand-alone levels with `-t 10` and no relay: Go solves 4/5 in
  0.04-0.25 s (hub-pull/reverse), C# 4/5 in 0.05-0.12 s (reverse); the 5th (the first post) is unsolved by both. These are exactly the boards a relay trial turns into a win.
* **A relay win end to end** (C# AOT, real child process, non-default diagnostic settings): `Sasquatch_IV_50_42`, `-no-full -no-reverse -no-pull -no-hub-pull -no-hub-gen -no-toward -no-fa2`
  (macro + novelty + relay only), `-relay-first 3000 -relay-phi 5 -relay-unit 1`: without relay `strategy: macro`, 4.45 s; with relay the 4th trial (a `macro-fz` residual) is solved by the child's novelty
  lane in 0.38 s and the run ends at 3.56 s with `strategy: relay`, 465 pushes, solution verified on the original level by the CLI. (With all lanes on, `pull` solves this board in < 1 s, so relay never gets to run.)
* Cost model check: SokHard_163_36 with `-relay-phi 5` (diagnostic) spends 5.7 s of trials and the run takes 8.0 s instead of 2.3 s: the parent hold works as intended (trials are exclusive).

### hub-pull on Haikemono #3 (17th fork check) — nothing left to port, big-board coverage added
The task "port pfOn/hubrace/hubstrata" was already done in the 15th fork (see above); this pass verified the lane on the 79-box board OTS Haikemono #3 (`testdata/Haikemono_3.xsb`, also `Haikemono_11`).
* **Portfolio (AOT, `-t 60 -mem 12000`)**: solved by `hub-pull`, 834 pushes (Go: 834 pushes), 13.7 / 15.2 / 14.2 s over three runs; Go portfolio on the same 4-core VM: 18.0 / 21.8 / 22.4 s (its own 8-11 s was measured on a quieter machine). The lane debug line shows `pull=0 base=694` (C#) vs Go HUBRACE `pull=0 base=704` / `pull=1 base=735`: the base forward tree aimed at the pull root wins through the timed StallFinish (`finishFromBest`, private reverse search of `100 ms = 1 s * t/600`).
* **Node-slice parity** (`bench/hub-ref/build.sh`, `SOKSOLV_NODESLICES=K ... -nodes N -no-meet -lane-revive=false`): K=1 N=3000 and K=100 N=800 give identical HUBRACE counters (`pull=1 base=4096 ... strata=1`, `pull=100 base=4096 ... strata=32`), both unsolved (node-slice runs never stall-finish, as Go). Goldens in `HubTests`. C# runs these 2x faster than Go (9.2 s vs 18.9 s for K=1).
* **Solo `-strategy hub-pull` is timing sensitive**: Go solves Haikemono #3 solo in ~5 s because setup eats its first 250 ms pull slice (pull=0/1). The C# AOT build finishes setup inside the slice and expands 7+ pulls, so the base tree aims at a different target and its three stall finishes fail; the solo C# lane then does not solve in 60 s. In the portfolio (CPU shared by 8 lanes) the setup is slower and the C# lane behaves like Go's. Both are wall-clock lucky; a deterministic variant would pin the first pull slice to zero expansions (not done: Go does not).
* Other boards where Go's portfolio reports `hub-pull` (12 s): Haikemono #3 and #11 (11 is a 4-way tie with novelty/macro/pull/reverse in C#), SokHard_163_23 (C# also hub-pull, 0.43 s), SokHard_163_36 (Go 9.4 s hub-pull; C# 4.2 s by reverse), Holland_81_27, Dive_Grigr2001_100_48 (C# wins them with macro/full, faster).

## toward lane: meetings via candidate references, retained trees (17th fork)

The portfolio `toward` lane (`SolveTowardLane`, ported in the 16th fork) did not meet: it only stored nodes in the perimeter. Go publishes **every alive candidate child**
a macro engine generates (`DensePerimeter` + `CleanPerimeter`, exp-179/288, both default on) into the searcher's perimeter together with a reference
(`publishCandidate`, `fess_pull.go`): `key -> (parent node, box index, target cell, final push side)` in a flat open-addressing table (`refPut`, first reference wins), so a
meeting on a child that was **never stored** resolves by replaying the box macro from the parent. That is what lets the forward toward tree and the live pull tree
meet through the (large) set of generated-but-unstored states, and it is what solved Life #39 / Sven_1623 #829 in Go. Ported:

* `Search/Meet/CandRefs.cs`: the reference table (native memory, no GC heap; key words/pack layout as Go's `packRef`). `Search/Meet/FullSolver.CandMeet.cs`: `PublishCandidate`
  (called from `MVisit` for every alive candidate when the search has a net and is not re-opening a window; key computed incrementally from the parent's box-key xor + moved box + `mCandNP`),
  `CandPrefix` (= Go `reconstructRef`: parent's prefix + the box macro, forward trees) and `CandTail` (= Go `candTail`: macro reversed + the parent's tail, pull trees).
* Forward trees (`macro`, `novelty`, `toward`, hub forward trees): `pendCands` -> `MeetPost` after the pending node hits (Go order), `MeetCheckMail` resolves a posted state that is not stored through `refGet`.
  Pull trees: `PullMeetPost` posts candidate hits first (Go order), `PullMeetCheckMail` resolves unstored states through `candTail` (`pullResolve`).
* `RetainFwdMail` (exp-288): when the toward lane starts a fresh tree instead of reusing the old one (tree > 16384 nodes, memory-full, other box count) the old tree is compacted
  (`CompactForMail` = Go `compactForMail`: drops move arenas, frontier, scores; keeps the node store and the references) and kept (at most 4); the new tree resolves received meetings against
  them as well (`ResolveMailRetained`); their bytes count against the lane budget (`PeerBytes`). `FullOptions.RetainFwdMail`.
* The reference table's bytes are charged to the tree's tracked memory (`CandRefBytes`).

**Parity (exact, deterministic): `hf` with meetings.** Go's `hf` runs the toward search with the meeting network on and a drain goroutine (races the toward search, so not reproducible). The patched
Go copy `bench/toward-ref/build.sh` (`SOKSOLV_HF_NODRAIN=1`) disables the goroutine and drains the pull mailbox once after the toward phase, printing both trees' candidate-reference tables (count +
order-independent checksum of every key/reference pair), the number of meetings the toward tree posted and the perimeter counters. C#: `-strategy hf -hf-no-drain` (meetings are on unless `-no-meet`;
without `-hf-no-drain` the pull mailbox is also drained every 256 toward expansions). `bench/toward-parity.py "" "" N [list]` compares solved, expanded, pushes, pull/toward stored, ref counts and checksums,
posted/confirmed/dropped: **testdata 24/24 identical at N=3000** (see todo.md for the other sizes); golden `tests/Soksolv.Tests/golden/toward_meet_6000.txt` (`TowardTests.HfMeet_MatchesGoCandidateReferencesAndMeetings`,
written by `bench/toward-golden.py` from Go, not by hand). Meeting races between real threads (the actual portfolio) are timing dependent in Go as well; there the check is that every joined solution verifies.



**Dive perimeter meetings (needed by the toward lane on gated boards).** On Sven_1623 #829 (dive gated) Go's three winners over three runs (toward, dive, novelty at 136-143 s, all with the toward trace's
`met` set) resolved one and the same meeting posted by the **dive** lane: the dive is a pull-view `newPullSolver` (`s.dive`), so its stored nodes fill `meet.Back`, probe `meet.Fwd`, are posted to every forward
mailbox with their pull tails (`pullPostMeetings`) and its loop polls `pullCheckMail` every 50 ms (owner `DiveOwner = 6`; 7 backward mailboxes when the lane runs). The C# dive had none of that, so on
this board no backward lane other than `pull` ever hit the forward perimeter: three C# runs (150/300/450 s) never solved it. Ported: `DiveAdd` -> `PullMeetAdd` (the dive publishes no candidate children, as Go),
`PullMeetPost` after each expansion, `PullMeetCheckMail` every 50 ms, `Net`/`BackOwner = DiveOwner` for both engines of the pair (`SolveDive` clears nothing now; the CLI `-strategy dive` has no net, so its parity is unchanged),
`MeetNet` with 7 backward mailboxes when the dive is on, and the perimeter size cap from Go's rule (`2^logSize` slots, largest with `8 << (logSize+1) <= mem/32`; `SOKSOLV_MEET_LOGSIZE` overrides it for experiments).
Result (AOT, `-t 250 -mem 12000`, shared 4-core machine, load 1-9): Sven_1623 #829 solved in 73 s (toward; posted to forward 5, confirmed 2), 75 s (full), 68 s (toward) vs Go 141 s (toward), 136 s (dive),
143 s (novelty); Life #39: C# 25.7 / 25.9 s (toward) vs Go 46.1 / 47.2 s (toward). Other Go `toward` winners now in testdata: Life_38 (13 s in Go), Sven_1623_826 (0.3 s), Sven_1623_827 (0.7 s).

Not ported: the toward lane's `relayFix`/`rootOf`/`relayPick` (relay walls), elastic memory shares (`budgetP`), candidate publishing by the dive/fa2/hub-gen *generator* trees (Go: none either for dive; fa2/hub-gen generators have their own stores).

