using System.Diagnostics;
using Soksolv.Model;

namespace Soksolv.Search;

/// <summary>
/// Go baton (lane.go): engines share one lane's core, one at a time (deterministic). A token passes round robin at every
/// slice (an engine calls Yield every 1024 expansions); with <c>Dbl &gt; 0</c> an engine keeps the token for
/// 1 &lt;&lt; min(k, Dbl) yields in its k-th turn (exp-769). Slots 0..2 are the fixed engines; slots 3.. are the fa2 lane's plan
/// stream engines (exp-690: while one lives the token alternates old, stream, old, stream); <see cref="Ring"/> is the fa2 lane's
/// shared memory pool (exp-711, <see cref="RingOver"/>); <see cref="MaxTurns"/> bounds the lane's summed turns (-fa2-lane-solo).
/// </summary>
public sealed class Baton
{
    public const int Old = 3;
    readonly List<SemaphoreSlim> ch = new();
    readonly List<bool> alive = new(), planning = new(), kill = new();
    readonly List<int> used = new(), pturns = new(), credit = new();
    readonly List<ulong> mem = new();
    readonly List<long> stale = new();
    readonly long[] quota; readonly int[] turnK;
    readonly object mu = new();
    bool stop, flip; int lastOld;
    public readonly int Dbl;
    /// <summary>Engine 0 calls it at each yield until it starts engine 1 (Go baton.spawn).</summary>
    public Action? Spawn;
    public long Turns, MaxTurns;
    /// <summary>fa2 lane memory ring (Go baton.ring/trk): the live engines' summed bytes at their last checks.</summary>
    public bool Ring; public ulong RingSum;
    /// <summary>Go baton.dynMem (exp-594): without the ring, the lane's memory share is split between the live engines.</summary>
    public bool DynMem;
    public readonly List<string> Kills = new();

    public Baton(bool[] aliveSlots, int dbl)
    {
        Dbl = dbl;
        quota = [1, 1, 0]; turnK = new int[3];
        foreach (bool a in aliveSlots) AddSlot(a, false);
    }

    /// <summary>Appends an engine slot (alive from the start) and returns its index.</summary>
    public int AddSlot(bool isAlive, bool isPlanning)
    {
        lock (mu)
        {
            ch.Add(new SemaphoreSlim(0)); alive.Add(isAlive); planning.Add(isPlanning); kill.Add(false);
            used.Add(0); pturns.Add(0); credit.Add(0); mem.Add(0); stale.Add(0);
            return ch.Count - 1;
        }
    }

    public void Wait(int me) => ch[me].Wait();
    /// <summary>Passes the token to slot (the Go lane's `bat.ch[slot] &lt;- struct{}{}`).</summary>
    public void Release(int slot) => ch[slot].Release();
    public bool IsAlive(int slot) { lock (mu) return alive[slot]; }
    public void RequestStop() { lock (mu) stop = true; }
    public int Live() { lock (mu) { int n = 0; foreach (bool a in alive) if (a) n++; return Math.Max(n, 1); } }
    public bool Stopped { get { lock (mu) return stop; } }
    public void SetPlanning(int me, bool v) { lock (mu) planning[me] = v; }
    public void Report(int me, int cr) { lock (mu) credit[me] = Math.Max(credit[me], cr); }

    /// <summary>Go baton.pickStream: the next stream engine or -1. Planning and trial engines alternate; trial engines run in doubling rounds.</summary>
    int PickStream()
    {
        int pl = -1, tr = -1;
        for (int i = Old; i < alive.Count; i++)
            if (alive[i] && planning[i] && (pl < 0 || pturns[i] < pturns[pl])) pl = i;
        for (int r = 0; r < 24 && tr < 0; r++)
        {
            int cum = 2 * ((1 << (r + 1)) - 1);
            for (int i = Old; i < alive.Count; i++)
                if (alive[i] && !planning[i] && used[i] < cum && (tr < 0 || credit[i] > credit[tr])) tr = i;
        }
        if (pl >= 0 && tr >= 0) { flip = !flip; return flip ? pl : tr; }
        return pl >= 0 ? pl : tr;
    }

    bool LiveStream() { for (int i = Old; i < alive.Count; i++) if (alive[i]) return true; return false; }

    int Next(int me)
    {
        if (me < Old) lastOld = me;
        if (me < Old && LiveStream()) return PickStream();
        int from = me >= Old ? lastOld : me;
        for (int k = 1; k <= Old; k++)
        {
            int j = (from + k) % Old;
            if (j < alive.Count && alive[j] && (j != me || me >= Old)) return j;
        }
        if (me >= Old) return PickStream();
        return -1;
    }

    /// <summary>Marks engine i live; when no other engine lives it also hands i the token (Go baton.add).</summary>
    public void Add(int i)
    {
        lock (mu)
        {
            bool alone = Next(i) < 0;
            alive[i] = true;
            if (alone) ch[i].Release();
        }
    }

    /// <summary>Hands the token to the next live engine and waits for it back; false = stop.</summary>
    public bool Yield(int me)
    {
        if (me == 0) Spawn?.Invoke();
        int other;
        lock (mu)
        {
            if (Dbl > 0)
            {
                if (--quota[me] > 0) return !stop;
                turnK[me]++;
                quota[me] = 1L << Math.Min(turnK[me], Dbl);
            }
            Turns++;
            if (MaxTurns > 0 && Turns >= MaxTurns) stop = true;
            if (me >= Old) { if (planning[me]) pturns[me]++; else used[me]++; }
            other = Next(me);
        }
        if (other >= 0) { ch[other].Release(); ch[me].Wait(); }
        lock (mu) return !stop;
    }

    /// <summary>
    /// Go baton.ringOver (exp-711): engine me reports its tracked bytes and its expansions since its last improvement. The live
    /// engines share one pool, the lane's share lim: while their sum exceeds it the live engine with the tree that has gone longest
    /// without improving is retired (it stops at its own next check). A lone engine thus gets the whole share. (The Go lane
    /// first borrows elastic bytes; the port has no elastic pool.) Reports whether me is retired.
    /// </summary>
    public bool RingOver(int me, ulong tb, long staleN, ulong lim)
    {
        lock (mu)
        {
            mem[me] = tb; stale[me] = staleN;
            if (kill[me]) return true;
            ulong sum = 0;
            for (int i = 0; i < alive.Count; i++) if (alive[i] && !kill[i]) sum += mem[i];
            RingSum = sum;
            if (lim == 0 || sum <= lim) return false;
            int v = -1;
            for (int i = 0; i < alive.Count; i++)
                if (alive[i] && !kill[i] && mem[i] > 0 && (v < 0 || stale[i] > stale[v] || (stale[i] == stale[v] && mem[i] > mem[v]))) v = i;
            if (v < 0) return false;
            kill[v] = true;
            if (Kills.Count < 32) Kills.Add($"{v}@{stale[v]}/{mem[v] >> 20}MB");
            return v == me;
        }
    }

    public void Done(int me, bool solved)
    {
        int other;
        lock (mu)
        {
            alive[me] = false; mem[me] = 0;
            if (solved) stop = true;
            other = Next(me);
        }
        if (other >= 0) ch[other].Release();
    }
}

public sealed unsafe partial class FullSolver
{
    // baton membership of this engine (Go s.bat / s.batMe / s.batDyn), and the per-engine node cap (s.nodeLimit)
    internal Baton? bat; internal int batMe; internal long nodeLimitOverride;

    /// <summary>One engine's ring of plans (Go macro lane ring): config k+1 restarts on the plan4 plan config k completed.</summary>
    static SolveResult RingRun(Level lv, string[] rows, FullOptions opt, double timeLimitSec, Stopwatch sw, Baton? baton, int me)
    {
        PackingPlan? pre = null; int preAt = 0;
        while (true)
        {
            double left = timeLimitSec > 0 ? timeLimitSec - sw.Elapsed.TotalSeconds : 0;
            if (timeLimitSec > 0 && left <= 0) return new SolveResult { Reason = "timeout" };
            using var s = new FullSolver(lv, opt) { mRows = rows, prePlan = pre, prePlanAt = preAt, bat = baton, batMe = me };
            if (baton != null && opt.NodeBudget > 0) s.nodeLimitOverride = Math.Max(opt.NodeBudget / 2, 1);
            var r = s.RunMacro(left);
            if (r.Reason == "replan" && (timeLimitSec <= 0 || sw.Elapsed.TotalSeconds < timeLimitSec)) { pre = s.prePlan; preAt = s.prePlanAt; continue; }
            return r;
        }
    }

    /// <summary>
    /// Go "macro" strategy: two macro engines alternate on the lane's core in doubling baton slices (exp-769): the default
    /// engine and an alt engine whose plan4 runs festsink + roomsep + keep-parks 1. Under -nodes each engine's configs are
    /// bounded by -nodes/2. The first solve wins; the lane's Nodes is the sum of both engines'.
    /// </summary>
    public static SolveResult SolveMacroLane(string[] rows, FullOptions opt, double timeLimitSec)
    {
        if (!opt.MacroAlt) return SolveMacro(rows, opt, timeLimitSec);
        Level lv;
        try { lv = Level.Parse(rows, opt.CloseHoles); }
        catch (InvalidDataException e) { return new SolveResult { Reason = e.Message }; }
        opt.Penalties = false;
        var sw = Stopwatch.StartNew();
        var baton = new Baton([true, true, false], 4); // MacroAltShift 4: slices 1024 << min(k, 4)
        var altOpt = opt.Clone(); altOpt.PlanAlt = true; altOpt.MacroAlt = false;
        SolveResult altRes = new() { Reason = "alt not run" };
        var t = new Thread(() =>
        {
            baton.Wait(1);
            if (opt.NodeBudget == 0 && baton.Stopped) { altRes = new SolveResult { Reason = "stopped" }; baton.Done(1, false); return; } // timed runs: no point planning after a solve (Go does; node counts are only deterministic under -nodes)
            try { altRes = RingRun(lv, rows, altOpt, timeLimitSec, sw, baton, 1); }
            catch (Exception e) { altRes = new SolveResult { Reason = "alt: " + e.GetType().Name + " " + e.Message }; }
            finally { baton.Done(1, altRes.Solved); }
        }, 256 << 20) { IsBackground = true, Name = "macro-alt" };
        t.Start();
        SolveResult r;
        try { r = RingRun(lv, rows, opt, timeLimitSec, sw, baton, 0); }
        catch (Exception e) { if (Environment.GetEnvironmentVariable("SOKSOLV_EXTRACE") == "1") Console.Error.WriteLine(e.ToString()); r = new SolveResult { Reason = "macro: " + e.GetType().Name + " " + e.Message }; }
        baton.Done(0, r.Solved);   // a solve stops the other engine; otherwise it continues alone
        t.Join();
        SolveResult res;
        if (!r.Solved && altRes.Solved) { altRes.Nodes += r.Nodes; res = altRes; }
        else { r.Nodes += altRes.Nodes; res = r; }
        res.TimeMs = sw.Elapsed.TotalMilliseconds;
        return res;
    }
}
