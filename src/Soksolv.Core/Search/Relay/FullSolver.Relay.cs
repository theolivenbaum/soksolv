using Soksolv.Model;
using Soksolv.Search.Meet;
using Soksolv.Search.Relay;

namespace Soksolv.Search;

/// <summary>
/// Solver side of the relay lane (Go relay.go relayNote/relayFlush/relayFlushID, relaysupply.go fzNote/fzFlush, relayback.go relayBackState).
/// The macro and novelty lanes track their best live board (most boxes on goals, ties smaller h) and post it with the moves that reach it
/// at 100k lane expansions, then doubling; hub-pull posts pull-tree strata tips.
/// </summary>
public sealed unsafe partial class FullSolver
{
    int rlOn, rlH, rlId;     // best board so far: boxes on goals, h, node id + 1 (0: none)
    long rlNext;             // lane expansions of the next post
    FzState? rlFz;
    RelayBackState? rback;

    /// <summary>Go relayPoster: a forward lane solver (macro / novelty) that posts boards.</summary>
    bool RelayPoster => opt.RelayBank != null && !pull && tgtFull == null && opt.RelayLane is "macro" or "novelty";

    /// <summary>Per expansion of a posting lane (Go relayNote): tracks the best board and posts at the milestones. cur: the expanded node's boxes.</summary>
    void RelayNote(int id, int[] cur)
    {
        int on = 0, h = 0;
        foreach (int b in cur) { if (goal[b]) on++; h += dist[b]; }
        if (rlId == 0 || on > rlOn || on == rlOn && h < rlH) { rlOn = on; rlH = h; rlId = id + 1; }
        var cfg = opt.RelayBank!.Cfg;
        if (rlNext == 0) rlNext = cfg.TrialFirst;
        if (cfg.FzSet) FzNote(id, cur, on, h);
        if (mExpandedN >= rlNext)
        {
            rlNext *= 2;
            RelayFlush();
            if (cfg.FzSet) FzFlush();
        }
    }

    /// <summary>Posts the solver's best board if it is live and not the start (Go relayFlush).</summary>
    void RelayFlush()
    {
        if (!RelayPoster || rlId == 0 || opt.RelayBank!.Count >= RelayBank.Cap) return;
        RelayFlushId(rlId - 1, rlOn, "", null);
    }

    /// <summary>Posts node id's board (on boxes on goals) as lane+tag if it is live and accept (null: all) takes its frozen-on-goal set (Go relayFlushID).</summary>
    void RelayFlushId(int id, int on, string tag, Func<int[], bool>? accept)
    {
        var bank = opt.RelayBank!; var lv0 = bank.Lv;
        if (lv.Wall.Length != lv0.Wall.Length) return;
        // the search loop holds the expanded node's boxes in occ: put them aside, work on an empty board, restore
        var saved = new List<int>();
        for (int c = 0; c < cells; c++) if (occ[c]) { saved.Add(c); SetOcc(c, false); }
        var best = new int[n];
        nodes.Unpack(id, best);
        foreach (int b in best) SetOcc(b, true);
        var frozen = new List<int>();
        foreach (int b in best)
            if (goal[b]) { bool off = false; if (Frozen(b, ref off)) frozen.Add(b); }
        foreach (int b in best) SetOcc(b, false);
        var fr = frozen.ToArray();
        if (accept != null && !accept(fr)) { foreach (int c in saved) SetOcc(c, true); return; }
        string path = MReconstruct(id);
        foreach (int c in saved) SetOcc(c, true);
        if (path.Length == 0) return;
        int pl = lv.Player;
        foreach (char ch in path)
            switch ((char)(ch | 0x20)) { case 'u': pl += dirs[0]; break; case 'd': pl += dirs[1]; break; case 'l': pl += dirs[2]; break; case 'r': pl += dirs[3]; break; }
        var walls = new bool[cells];
        foreach (int f in fr) walls[f] = true;
        var rb = new List<int>(); var rg = new List<int>();
        foreach (int x in best) if (!walls[x]) rb.Add(x);
        for (int c = 0; c < cells; c++) if (goal[c] && !walls[c]) rg.Add(c);
        if (!RelayBank.ResidualLive(lv, walls, [.. rb], [.. rg])) { bank.NoteDead(); return; }
        string lane = opt.RelayLane + tag;
        if (best.Length != lv0.Boxes.Length) return;
        bank.DumpExp = mExpandedN;
        bank.Post(best, pl, path, lane, on, fr);
    }

    // ---- relay-fzset (Go relaysupply.go): the best board per distinct frozen-on-goal set -------------------------------------

    const int FzCap = 4096;
    readonly record struct FzEnt(int Id, int On, int H);
    sealed class FzState { public readonly Dictionary<ulong, FzEnt> Tab = new(); public readonly HashSet<ulong> Posted = new(); }

    static ulong FzMix(int c)
    {
        ulong x = (ulong)(uint)c * 0x9E3779B97F4A7C15UL + 0x632BE59BD9B4E019UL;
        x ^= x >> 31;
        x *= 0xBF58476D1CE4E5B9UL;
        return x ^ x >> 29;
    }

    static ulong FzHash(int[] frozen)
    {
        ulong h = (ulong)frozen.Length + 1;
        foreach (int c in frozen) h ^= FzMix(c);
        return h;
    }

    void FzNote(int id, int[] boxes, int on, int h)
    {
        int slack = opt.RelayBank!.Cfg.FzSlack;
        if (on == 0 || on + slack < rlOn) return;
        rlFz ??= new FzState();
        ulong key = 0;
        foreach (int b in boxes) if (goal[b]) key ^= FzMix(b);
        bool ok = rlFz.Tab.TryGetValue(key, out var e);
        if (ok && h >= e.H) return;
        if (!ok && rlFz.Tab.Count >= FzCap)
        {
            List<ulong>? del = null;
            foreach (var kv in rlFz.Tab) if (kv.Value.On + slack < rlOn) (del ??= []).Add(kv.Key);
            if (del != null) foreach (var k in del) rlFz.Tab.Remove(k);
            if (rlFz.Tab.Count >= FzCap) return;
        }
        rlFz.Tab[key] = new FzEnt(id, on, h);
    }

    void FzFlush()
    {
        if (rlFz == null || !RelayPoster || rlId == 0) return;
        var cfg = opt.RelayBank!.Cfg; var fz = rlFz;
        int best = rlId - 1;
        RelayFlushId(best, rlOn, "", fr => { fz.Posted.Add(FzHash(fr)); return false; }); // the best boards' sets count as posted
        var c = new List<FzEnt>(); List<ulong>? del = null;
        foreach (var kv in fz.Tab)
        {
            if (kv.Value.On + cfg.FzSlack < rlOn) { (del ??= []).Add(kv.Key); continue; }
            if (kv.Value.Id != best) c.Add(kv.Value);
        }
        if (del != null) foreach (var k in del) fz.Tab.Remove(k);
        c.Sort((a, b) =>
        {
            int r = b.On.CompareTo(a.On); if (r != 0) return r;
            r = a.H.CompareTo(b.H); if (r != 0) return r;
            return a.Id.CompareTo(b.Id);
        });
        int n2 = 0;
        foreach (var x in c)
        {
            if (n2 >= cfg.FzK || opt.RelayBank!.Count >= RelayBank.Cap) break;
            RelayFlushId(x.Id, x.On, "-fz", fr =>
            {
                ulong h = FzHash(fr);
                if (!fz.Posted.Add(h)) return false;
                n2++;
                return true;
            });
        }
    }

    // ---- backward posts (Go relayback.go): hub-pull's pull tree strata tips ----------------------------------------------------

    /// <summary>One hub-pull pull solver's posting state (Go relayBackState).</summary>
    sealed class RelayBackState
    {
        public long Next; public int Scanned; public Strata[] St = []; public readonly List<ushort> Depth = new(); public bool Final;
        public readonly HashSet<int> Tried = new();
    }

    /// <summary>Go newRelayBack: posting state for the hub-pull pull solver, or null (the lane has no bank, relay-back is off, or this is not hub-pull's pull tree).</summary>
    internal void NewRelayBack()
    {
        var bank = opt.RelayBank;
        if (bank == null || !bank.Cfg.Back || !pull || opt.RelayLane != "hub-pull" || opt.RelayEnd != null || !pfOn) return;
        rback = new RelayBackState { Next = bank.Cfg.BackFirst, St = [new Strata(this, 0), new Strata(this, 1)] };
    }

    long rbNextPollMs;
    /// <summary>The 50 ms poll inside the pull search loop (Go: s.rback.step(s, false) with publishPullBest).</summary>
    void RelayBackPoll()
    {
        long now = clock.ElapsedMilliseconds;
        if (now < rbNextPollMs) return;
        rbNextPollMs = now + 50;
        RelayBackStep(false);
    }

    /// <summary>Runs after a pull round (the solver idle): at a milestone or at the pull tree's end, scan new nodes and post tips (Go relayBackState.step).</summary>
    internal void RelayBackStep(bool done)
    {
        var rb = rback; var bank = opt.RelayBank;
        if (rb == null || bank == null || bank.BackCount() >= RelayBank.BackCap) return;
        if (mExpandedN < rb.Next && !(done && !rb.Final)) return;
        if (done) rb.Final = true;
        while (rb.Next <= mExpandedN) rb.Next *= 2;
        int cnt = nodes.Count;
        for (int id = rb.Scanned; id < cnt; id++)
        {
            ushort d = 0;
            int p = nodes.Parent(id);
            if (p >= 0 && p < id) d = (ushort)Math.Min(rb.Depth[p] + 1, 65535);
            rb.Depth.Add(d);
            foreach (var t in rb.St) StrataOffer(t, id);
        }
        rb.Scanned = cnt;
        var cs = new List<(int id, int depth)>();
        void Add(int id)
        {
            if (id < 0 || id >= cnt || maux[id].Dead != 0) return;
            foreach (var c in cs) if (c.id == id) return;
            cs.Add((id, rb.Depth[id]));
        }
        Add(mBest);
        foreach (var t in rb.St) foreach (int id in t.Best) Add(id);
        if (cs.Count == 0) return;
        cs.Sort((a, b) => a.depth != b.depth ? b.depth - a.depth : b.id - a.id); // deepest first, newest on ties
        for (int i = 0; i < cs.Count; i++)
        {
            var c = cs[i];
            if (rb.Tried.Contains(c.id) || c.depth == 0) continue;
            rb.Tried.Add(c.id);
            var boxes = new int[n];
            nodes.Unpack(c.id, boxes);
            var isGoal = new bool[cells];
            foreach (int g in lv.Boxes) isGoal[g] = true; // the pull tree's root: the real goals
            int on = 0;
            foreach (int b in boxes) if (isGoal[b]) on++;
            bool ok = bank.PostBack(boxes, nodes.Player(c.id), ToMPush(PullTail(c.id)), on, c.depth, "hub-pull");
            if (bank.Cfg.Debug) Console.Error.WriteLine($"relay-back: post id {c.id} depth {c.depth} on {on} ok {ok} of {cs.Count}");
            if (ok) break;
        }
    }
}
