using System.Diagnostics;
using Soksolv.Model;

namespace Soksolv.Search;

/// <summary>
/// The anytime fa2 lane (Go fa2lane.go, fa2stream.go; exp-594/615/618/690/711). Engine 0 starts at t=0 on fa2's own v2 plan. When
/// the macro lane holds a complete, packed plan4 plan it publishes the event list (<see cref="Fa2PlanBoard"/>); engine 0 then starts
/// engine 1 on that list (no replanning). Engine 2 searches a Festival-style plan4 plan (festsink + roomsep) planned in its own
/// baton slices, and the plan stream's engines (sources b, bf, fsbf) plan in slices too and are dropped when their event list
/// repeats a plan the lane already runs. The engines alternate 1024-expansion slices on one <see cref="Baton"/> (deterministic) and
/// share one memory pool (the ring). Under -fa2-lane-solo (a deterministic stand-in for `-strategy fa2`) engine 1 plans the default
/// plan4 itself and the lane's total is bounded by baton turns (-nodes/1024).
/// </summary>
public sealed unsafe partial class FullSolver
{
    // ---- per-engine state of the anytime lane ------------------------------------------------------------------------------------
    string fa2Kind = "v2";                 // engine kind: v2 (own plan, or fa2Preset), fest, p4own, stream:NAME
    FestPlan? fa2Preset;                   // the macro lane's plan4 event list (engine 1)
    Fa2Peer? fa2Peer;                      // the lane's shared plan lists (dedup)
    Stopwatch? fa2LaneClock; double fa2LimitMs;   // the lane's wall clock and limit (0: unlimited)
    bool festPlan, planBF;                 // Go solver.festPlan / planBF (this engine's planner config)
    P4Levers p4Lv;                         // Go solver.p4lv
    int fa2MaxPk;                          // exp-690: best packed credit any node reached (plan-stream scheduling)

    /// <summary>The lane's plan4 lists for dedup (Go fa2LaneShared): engine 1's, the Festival-style engine's and the stream plans.</summary>
    sealed class Fa2Peer
    {
        public volatile FestPlan? P4, Fest;
        public Fa2PlanBoard? Board;
        readonly List<FestPlan> streams = new();
        public FestPlan? BoardPlan => Board != null ? Volatile.Read(ref Board.Plan) as FestPlan : null;
        /// <summary>Records p unless an equal plan is known (the lane's other engines included); false means duplicate.</summary>
        public bool Claim(FestPlan p, FestPlan? a, FestPlan? b, FestPlan? c)
        {
            lock (streams)
            {
                if (FestPlan.Same(p, a) || FestPlan.Same(p, b) || FestPlan.Same(p, c)) return false;
                foreach (var o in streams) if (FestPlan.Same(p, o)) return false;
                streams.Add(p);
                return true;
            }
        }
        public bool Has(FestPlan p) { lock (streams) { foreach (var o in streams) if (FestPlan.Same(p, o)) return true; return false; } }
    }

    /// <summary>Go fa2PublishPlan (macro lane): hands the complete plan4 list to the fa2 lane (first one wins).</summary>
    void Fa2PublishPlan()
    {
        var board = opt.Fa2Board;
        if (board == null || PlanAlt || mPlan == null || !mPlan.Complete || !mPlan.FestPacked || mPlan.Fest == null || mPlan.Fest.E.Count == 0) return;
        board.TryPublish(mPlan.Fest.Clone());   // a snapshot: the macro engine keeps using (and caching on) its own list
    }

    // ---- plan4 planned in the engine's own baton slices --------------------------------------------------------------------------
    bool Fa2Stopped() => opt.Stop || (opt.Cancel?.Stopped ?? false);
    bool Fa2TimeLeft() => fa2LimitMs <= 0 || fa2LaneClock == null || fa2LaneClock.ElapsedMilliseconds < fa2LimitMs;
    long Fa2PlanDeadlineMs() => opt.NodeBudget > 0 || fa2LimitMs <= 0 || fa2LaneClock == null ? long.MaxValue : clock.ElapsedMilliseconds + (long)(fa2LimitMs - fa2LaneClock.ElapsedMilliseconds);

    /// <summary>Go fa2OwnPlan4 (exp-618): plan4 in this engine's slices, Festival-style when fest (else the default plan4).</summary>
    PackingPlan? Fa2OwnPlan4(bool fest)
    {
        festPlan = fest;
        var p = NewPlanner4(Fa2PlanDeadlineMs(), 4096);
        var res = Fa2StepPlanner(p, out bool ok);
        if (!ok) return null;
        res = EndPlan4(res)!;
        res.FestPacked = true;
        return res;
    }

    /// <summary>Go fa2StepPlanner (exp-690): planner p in this engine's baton slices (FestSlice planner expansions each); ok = a complete plan.</summary>
    PackingPlan? Fa2StepPlanner(Planner4 p, out bool ok)
    {
        ok = false;
        if (!p.Start4()) return null;
        p.DeadlineMs = Fa2PlanDeadlineMs();
        while (!p.Done && !p.Exhausted && p.Expanded < p.MaxExp && !Fa2Stopped() && Fa2TimeLeft())
        {
            p.Step4(opt.Fa2.FestSlice);
            if (bat != null && !bat.Yield(batMe)) return null;
        }
        var res = p.Finish4();
        ok = res != null && res.Complete;
        return res;
    }

    /// <summary>Go fa2PlanA (exp-689 levers A; retry: then a plain best-first planner when A ends incomplete).</summary>
    PackingPlan? Fa2PlanA(bool retry)
    {
        p4Lv = P4LeversA;
        var p = NewPlanner4(Fa2PlanDeadlineMs(), 4096);
        var res = Fa2StepPlanner(p, out bool ok);
        if (!ok && retry && !Fa2Stopped())
        {
            var q = NewPlanner4(Fa2PlanDeadlineMs(), 4096);
            q.Bf = true; q.Fest = false; q.RoomSep = false;
            var r2 = Fa2StepPlanner(q, out ok);
            if (ok) { p = q; res = r2; }
        }
        if (!ok) return null;
        res = EndPlan4(res)!;
        res.FestPacked = true;
        return res;
    }

    /// <summary>Go fa2StreamPlan: a stream source in this engine's slices, then drops duplicates and flips the engine from planning to searching.</summary>
    PackingPlan? Fa2StreamPlan(string src)
    {
        PackingPlan? pl;
        switch (src)
        {
            case "b": pl = Fa2PlanA(true); break;
            case "bf": planBF = true; pl = Fa2OwnPlan4(false); break;    // plain best-first plan4 (Sonic -3- #18)
            case "fsbf": planBF = true; pl = Fa2OwnPlan4(true); break;   // Festival-style plan4 best-first
            default: return null;
        }
        if (pl == null || pl.Fest == null || pl.Fest.E.Count == 0) return null;
        var sh = fa2Peer;
        if (sh != null && !sh.Claim(pl.Fest, sh.P4, sh.Fest, sh.BoardPlan)) return null;
        bat?.SetPlanning(batMe, false);
        return pl;
    }

    // ---- one engine of the lane ---------------------------------------------------------------------------------------------------
    /// <summary>Go fa2Run with a baton: waits for its token, runs, and hands the token on when it ends.</summary>
    internal SolveResult RunFa2Engine(double timeLimitSec, string kind, Baton b, int me)
    {
        bat = b; batMe = me; fa2Kind = kind;
        b.Wait(me);
        var r = new SolveResult { Reason = "fa2: engine failed" };
        try { r = RunFa2(timeLimitSec); }
        catch (Exception e)
        {
            if (Environment.GetEnvironmentVariable("SOKSOLV_EXTRACE") == "1") Console.Error.WriteLine(e.ToString());
            r = new SolveResult { Reason = "fa2: " + e.GetType().Name + " " + e.Message };
        }
        finally { b.Done(me, r.Solved); }
        return r;
    }

    sealed class LaneEngine
    {
        public FullSolver S = null!; public SolveResult R = new() { Reason = "not run" }; public Thread? T; public long Expanded; public string Kind = "";
        public void Start(double tl, Baton bat, int me, string kind)
        {
            Kind = kind;
            T = new Thread(() =>
            {
                try { R = S.RunFa2Engine(tl, kind, bat, me); Expanded = S.fa2ExpandedN; }
                finally { S.Dispose(); }
            }, 256 << 20) { IsBackground = true, Name = "fa2-" + kind };
            T.Start();
        }
        public void Join() => T?.Join();
    }

    static LaneEngine NewLaneEngine(Level lv, string[] rows, FullOptions opt, Stopwatch clock, double limitMs, Fa2Peer? peer, long nodeLimit, FestPlan? preset = null, bool fest = false)
    {
        var s = new FullSolver(lv, opt) { mRows = rows, fa2Wide = true, fa2LaneClock = clock, fa2LimitMs = limitMs, fa2Peer = peer, fa2Preset = preset, festPlan = fest, nodeLimitOverride = nodeLimit };
        return new LaneEngine { S = s };
    }

    static readonly string[] Fa2StreamNames = ["b", "bf", "fsbf"];

    /// <summary>Go fa2ActiveSources.</summary>
    static List<string> Fa2ActiveSources(Fa2Options o)
    {
        var l = new List<string>();
        if (!o.PlanStream) return l;
        foreach (var n in Fa2StreamNames)
            if (o.StreamSources.Length == 0 || ("," + o.StreamSources + ",").Contains("," + n + ",")) l.Add(n);
        return l;
    }

    /// <summary>
    /// Go fa2LaneRun: the portfolio's fa2 lane (and `-strategy fa2 -fa2-lane-solo`). A lane memory death (every engine ended before
    /// the deadline, one on memory) revives the lane plan4-only once (exp-711; Go's further revives need a larger share, which the
    /// port's fixed budget never has).
    /// </summary>
    public static SolveResult SolveFa2Lane(string[] rows, FullOptions opt, double timeLimitSec)
    {
        Level lv;
        try { lv = Level.Parse(rows, opt.CloseHoles); }
        catch (InvalidDataException e) { return new SolveResult { Reason = e.Message }; }
        opt.Penalties = false;
        var sw = Stopwatch.StartNew();
        double limitMs = timeLimitSec > 0 && opt.NodeBudget == 0 ? timeLimitSec * 1000 : 0;
        var r = Fa2LaneRun1(lv, rows, opt, sw, limitMs, timeLimitSec, out bool death, out long turns);
        bool solo = opt.Fa2.LaneSolo && opt.NodeBudget > 0;
        bool timeLeft() => !(opt.Stop || (opt.Cancel?.Stopped ?? false)) && (limitMs <= 0 || limitMs - sw.ElapsedMilliseconds > 1000);
        if (opt.Fa2.Ring && opt.Fa2.RingRevive && death && !r.Solved && timeLeft())
        {
            GC.Collect();
            long n = r.Nodes;
            var r2 = Fa2P4Only(lv, rows, opt, sw, limitMs, timeLimitSec, turns, out _);
            r2.Nodes += n;
            r = r2;
        }
        r.TimeMs = sw.Elapsed.TotalMilliseconds;
        return r;
    }

    /// <summary>Go fa2P4Only (exp-711): the revived lane: one plan4 engine (the macro lane's list, else its own default plan4) alone in the lane's pool.</summary>
    static SolveResult Fa2P4Only(Level lv, string[] rows, FullOptions opt, Stopwatch clock, double limitMs, double tl, long turns, out bool death)
    {
        death = false;
        bool solo = opt.Fa2.LaneSolo && opt.NodeBudget > 0;
        var bat = new Baton([false, true, false], 0) { Ring = true };
        if (solo)
        {
            if (turns <= 0) return new SolveResult { Reason = "timeout" };
            bat.MaxTurns = turns;
        }
        var board = opt.Fa2Board;
        var preset = board != null ? Volatile.Read(ref board.Plan) as FestPlan : null;
        var e = NewLaneEngine(lv, rows, opt, clock, limitMs, null, 1L << 62, preset);
        bat.Release(1);
        e.Start(tl, bat, 1, preset != null ? "v2" : "p4own");
        e.Join();
        var r = e.R;
        r.Nodes = e.Expanded;
        long left = bat.MaxTurns > 0 ? Math.Max(bat.MaxTurns - bat.Turns, 0) : 0;
        death = !r.Solved && r.Reason == "memory" && !(opt.Stop || (opt.Cancel?.Stopped ?? false)) && (limitMs <= 0 || limitMs - clock.ElapsedMilliseconds > 1000);
        _ = left;
        return r;
    }

    static SolveResult Fa2LaneRun1(Level lv, string[] rows, FullOptions opt, Stopwatch clock, double limitMs, double tl, out bool death, out long turnsLeft)
    {
        var o = opt.Fa2;
        bool solo = o.LaneSolo && opt.NodeBudget > 0;
        var bat = new Baton([true, solo, o.FestPlan], 0) { Ring = o.Ring, DynMem = true };
        var peer = new Fa2Peer { Board = opt.Fa2Board };
        if (solo) bat.MaxTurns = Math.Max(opt.NodeBudget / 1024, 1);
        var srcs = Fa2ActiveSources(o);
        long baseLimit = solo ? 1L << 62 : 0;
        var e0 = NewLaneEngine(lv, rows, opt, clock, limitMs, peer, baseLimit);
        long Lim() => solo ? 1L << 62 : opt.NodeBudget > 0 ? Math.Max(opt.NodeBudget - e0.S.fa2ExpandedN, 1) : 0;
        LaneEngine? e1 = null, e2 = null; var es = new List<LaneEngine>();
        bool p4done = false;   // engine 1 started or skipped
        var board = opt.Fa2Board;

        // start1 starts engine 1 on the macro lane's plan once it exists.
        bool Start1()
        {
            if (p4done) return true;
            var p = board != null ? Volatile.Read(ref board.Plan) as FestPlan : null;
            if (p == null) return false;
            p4done = true;
            bat.Spawn = null;
            peer.P4 = p;
            if ((o.FestPlan && o.FestDedup && FestPlan.Same(p, peer.Fest)) || peer.Has(p)) return true;   // exp-618: the fest engine already runs this plan
            e1 = NewLaneEngine(lv, rows, opt, clock, limitMs, peer, Lim(), p);
            bat.Add(1);
            e1.Start(tl, bat, 1, "v2");
            return true;
        }

        if (solo)
        {
            p4done = true;
            e1 = NewLaneEngine(lv, rows, opt, clock, limitMs, peer, 1L << 62);
            e1.Start(tl, bat, 1, "p4own");
        }
        else bat.Spawn = () => Start1();
        if (o.FestPlan)
        {
            e2 = NewLaneEngine(lv, rows, opt, clock, limitMs, peer, Lim(), null, true);
            e2.Start(tl, bat, 2, "fest");
        }
        foreach (var name in srcs)
        {
            int slot = bat.AddSlot(true, true);
            var x = NewLaneEngine(lv, rows, opt, clock, limitMs, peer, Lim());
            es.Add(x);
            x.Start(tl, bat, slot, "stream:" + name);
        }
        bat.Release(0);
        e0.Start(tl, bat, 0, "v2");
        e0.Join();
        var r = e0.R;
        long n0 = e0.Expanded;
        if (!p4done && !r.Solved)
        {
            // Engine 0 ended before the plan arrived: wait for it (idle, no CPU); engine 1 then shares the lane with whatever else still runs.
            while (!p4done && !(opt.Stop || (opt.Cancel?.Stopped ?? false)) && (limitMs <= 0 || limitMs - clock.ElapsedMilliseconds > 300))
            {
                if (bat.Stopped) break;
                if (!Start1()) Thread.Sleep(20);
            }
        }
        e1?.Join(); e2?.Join();
        foreach (var x in es) x.Join();
        var res1 = e1?.R ?? new SolveResult { Reason = "" }; var res2 = e2?.R ?? new SolveResult { Reason = "" };
        if (e1 != null) n0 += e1.Expanded;
        if (e2 != null) n0 += e2.Expanded;
        LaneEngine? rs = null;
        foreach (var x in es) { n0 += x.Expanded; if (x.R.Solved && rs == null) rs = x; }
        if (r.Solved) { }
        else if (res1.Solved) r = res1;
        else if (res2.Solved) r = res2;
        else if (rs != null) r = rs.R;
        r.Nodes = n0;
        bat.RingSum = 0;
        bool mem = r.Reason == "memory" || res1.Reason == "memory" || res2.Reason == "memory";
        foreach (var x in es) mem |= x.R.Reason == "memory";
        death = !r.Solved && mem && res1.Reason != "exhausted" && !(opt.Stop || (opt.Cancel?.Stopped ?? false)) && (limitMs <= 0 || limitMs - clock.ElapsedMilliseconds > 1000) && !(bat.MaxTurns > 0 && bat.Turns >= bat.MaxTurns);
        turnsLeft = bat.MaxTurns > 0 ? Math.Max(bat.MaxTurns - bat.Turns, 0) : 0;
        return r;
    }
}
