using System.Diagnostics;
using Soksolv.Model;
using Soksolv.Search.Relay;
using Soksolv.Search.Reverse;

namespace Soksolv.Search;

public sealed class PortfolioOptions
{
    public bool Meet = true;   // bidirectional meetings (Go: on in `all` mode; -no-meet)
    public long NodeBudget;
    public ulong MemBytes = 15360UL << 20;   // total budget (Go -mem); 70% goes to lane data structures, split by share
    public bool Full = true, Reverse = true, Macro = true;
    /// <summary>Novelty lane (forward FESS with the novelty advisor). Pull lane: on by default (Go's laneShares); it needs the meeting perimeter to finish levels.</summary>
    public bool Novelty = true, Pull = true;
    /// <summary>hub-pull and hub-gen lanes (Go laneShares: weight 1 each; wall-clock slices; no meetings with the other lanes yet), and the toward lane (retargeting forward search aimed at the pull lane's best state; needs the pull lane).</summary>
    public bool HubPull = true, HubGen = true, Toward = true;
    /// <summary>fa2 lane: Go's anytime lane (plan-guided forward FESS engines on one baton: own v2 plan, the macro lane's plan4 list, a Festival-style plan4, the plan stream); see <see cref="Fa2Options"/>.</summary>
    public bool Fa2 = true;
    /// <summary>fa2 lane settings (Go FA2* flags); LaneAny = the anytime lane (own plan + the macro lane's plan4 list + Festival-style plan + plan stream), else the plain engine.</summary>
    public Fa2Options Fa2Options = new();
    /// <summary>factor lane (component planning; joins only boards with >= 2 non-trivial static box components, as Go's factorGate).</summary>
    public bool Factor = true;
    /// <summary>dive lane (landmark-phased greedy backward search; base + A engines on one baton): joins boards whose solved-board peel depth is >= 10 and replaces the reverse lane there (Go -dive, -dive-replace reverse).</summary>
    public bool Dive = true;
    public int MacroStage = 5, MacroFeatures = 255; // all ported stage-6 features (bits 0-4: windows, deadzone+frontier corral, displacement, corridor flow, obligations)
    public int RevSupply = 4;
    /// <summary>relay lane (Go -relay-trial, default on in the CLI; null here = off): macro/novelty/hub-pull post boards, a weight-0 lane runs child-process trials on them.</summary>
    public RelayConfig? Relay;
    /// <summary>A back-trial child (Go -relay-end): the solution must end with the player in this cell's region; both backward lanes exhausted = "infeasible".</summary>
    public int RelayEndCell = -1;
    public Action<string>? Log;
}

/// <summary>
/// Runs the ported lanes on their own threads (full + reverse + macro) over one level; the first verified solution wins and
/// cancels the others. Lanes share the cluster proof tables. Starts-solved (circular) levels are routed through
/// <see cref="Circular"/>. Memory: 70% of -mem split equally between the running lanes (Go splits by weight, both 3).
/// </summary>
public static class Portfolio
{
    public static SolveResult Solve(string[] rows, PortfolioOptions po, double timeLimitSec)
    {
        Level lv;
        try { lv = Level.Parse(rows); }
        catch (InvalidDataException e) { return new SolveResult { Reason = e.Message }; }
        if (Circular.StartsSolved(lv))
            return Circular.Solve(rows, (r, t) => SolveInner(r, po, t), timeLimitSec);
        return SolveInner(rows, po, timeLimitSec);
    }

    static SolveResult SolveInner(string[] rows, PortfolioOptions po, double timeLimitSec)
    {
        var sw = Stopwatch.StartNew();
        var cancel = new CancelFlag();
        Level? lvForGates = null;
        try { lvForGates = Level.Parse(rows); } catch (InvalidDataException) { }
        bool diveOn = po.Dive && lvForGates != null && FullSolver.DiveMaxPeel(lvForGates) >= 10;
        bool reverseOn = po.Reverse && !diveOn; // the dive takes the reverse lane's core on gated boards
        bool factorOn = po.Factor && lvForGates != null && Factor.FactorLane.Gate(lvForGates);
        bool towardOn = po.Toward && po.Pull;
        // Go laneShares: reverse 3, full 3, every other lane 1 (the 70% of -mem split by weight)
        int weights = (po.Full ? 3 : 0) + (reverseOn ? 3 : 0) + (diveOn ? 1 : 0) + (po.Macro ? 1 : 0) + (po.Novelty ? 1 : 0) + (po.Pull ? 1 : 0) + (po.HubPull ? 1 : 0) + (po.HubGen ? 1 : 0) + (towardOn ? 1 : 0) + (po.Fa2 ? 1 : 0) + (factorOn ? 1 : 0);
        if (weights == 0) return new SolveResult { Reason = "no lanes" };
        ulong unit = po.MemBytes / 100 * 70 / (ulong)weights;
        ulong budget = unit, budget3 = unit * 3;
        FullSolver.ResetRaceShared();
        var fa2Board = new Fa2PlanBoard();   // Go fa2LanePlan: the macro lane's complete plan4 list for the anytime fa2 lane
        TowardTarget? pullBest = null;
        var shared = new ClusterTable(16); var sharedPen = new ClusterTable(16); var sharedDz = new Search.DeadZone.DeadZoneTable(18);
        SolveResult? winner = null; var all = new List<SolveResult>(); var gate = new object();
        var threads = new List<Thread>();
        // bidirectional meetings between forward lanes (full) and the backward reverse lane (Go: meet.Back/Fwd in `all` mode)
        Meet.MeetNet? net = null;
        if (po.Meet && (reverseOn || po.Pull) && (po.Full || po.Macro || po.Novelty))
        {
            try
            {
                // Go main.go: the perimeter caps at 2^logSize slots, the largest with 8 << (logSize+1) <= memLimit/32 (>= 2^10)
                int logSize = 10;
                while (logSize < 30 && (8UL << (logSize + 1)) <= po.MemBytes / 32) logSize++;
                if (int.TryParse(Environment.GetEnvironmentVariable("SOKSOLV_MEET_LOGSIZE"), out int ls)) logSize = ls;   // experiments
                net = new Meet.MeetNet(Level.Parse(rows).Cells, diveOn ? 7 : 6, 6, logSize);   // Go: 7 backward mailboxes when the dive lane runs (DiveOwner)
            }
            catch (InvalidDataException) { }
        }

        // relay lane (Go relayReset/relayRun): the bank the posting lanes share, or a back-trial child's end region
        RelayBank? relayBank = po.Relay != null && lvForGates != null ? new RelayBank(lvForGates, rows, po.Relay) : null;
        RelayEnd? relayEnd = po.RelayEndCell >= 0 && lvForGates != null ? new RelayEnd(lvForGates, po.RelayEndCell) : null;
        int running = 0; bool infeasibleBoth = false; var exhausted = new HashSet<string>(); string relayInfo = "";
        void Lane(string name, Func<SolveResult> run)
        {
            Interlocked.Increment(ref running);
            var t = new Thread(() =>
            {
                RelayAmbient.Bank = relayBank; RelayAmbient.End = relayEnd; RelayAmbient.Lane = name; // FullOptions built on this thread join the relay
                SolveResult r;
                try { r = run(); }
                catch (Exception e) { r = new SolveResult { Reason = name + ": " + e.GetType().Name + " " + e.Message }; }
                r.Strategy = name;
                if (r.Solved && Verifier.CheckSolution(rows, r.Solution) is { } bad) { r.Solved = false; r.Reason = name + ": invalid solution (" + bad + ")"; }
                if (r.Solved && relayEnd != null && !relayEnd.Ok(r.Solution)) { r.Solved = false; r.Reason = "relay-end: wrong player region"; } // back-trial child: this lane is out, the others go on
                Interlocked.Decrement(ref running);
                lock (gate)
                {
                    all.Add(r);
                    if (r.Solved && winner == null) { winner = r; cancel.Cancel(); }
                    // back-trial child: both backward searches, rooted only in the suffix's player region, ran dry: no start -> (B, region) exists
                    if (relayEnd != null && winner == null && r.Reason == "exhausted" && name is "pull" or "reverse")
                    {
                        exhausted.Add(name);
                        if (exhausted.Contains("pull") && exhausted.Contains("reverse")) { infeasibleBoth = true; cancel.Cancel(); }
                    }
                }
            }, 256 << 20) { IsBackground = true, Name = name };
            threads.Add(t); t.Start();
        }

        if (po.Full)
            Lane("full", () => FullSolver.Solve(rows, new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget3, Cancel = cancel, SharedClusters = shared, SharedPenalties = sharedPen, SharedDeadZone = sharedDz, Net = net, MeetOwner = 0,
            }, timeLimitSec));
        if (diveOn)
            Lane("dive", () => FullSolver.SolveDive(rows, new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0, Net = net,
            }, timeLimitSec));
        if (reverseOn)
        {
            var ro = ReverseRunner.Config(2, po.RevSupply);
            ro.NodeBudget = po.NodeBudget; ro.PhaseCap = po.NodeBudget == 0; ro.BudgetBytes = budget3; ro.MemLimitBytes = po.MemBytes; ro.Cancel = cancel; ro.Net = net; ro.BackOwner = 0;
            Lane("reverse", () => ReverseRunner.Solve(rows, ro, timeLimitSec));
        }
        if (po.Macro)
            Lane("macro", () => FullSolver.SolveMacroLane(rows, new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, Net = net, MeetOwner = 1, Fa2Board = po.Fa2 && po.Fa2Options.LaneAny ? fa2Board : null,
                MacroStage = po.MacroStage, MacroFeatures = po.MacroFeatures, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
            }, timeLimitSec));
        if (po.Novelty)
            Lane("novelty", () => FullSolver.SolveNovelty(rows, new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, SharedDeadZone = sharedDz, Net = net, MeetOwner = 3,
                MacroStage = po.MacroStage, MacroFeatures = po.MacroFeatures, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
            }, timeLimitSec));
        if (po.Fa2)
        {
            var fo = new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, SharedDeadZone = sharedDz, Fa2 = po.Fa2Options, Fa2Board = fa2Board,
                StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
            };
            // Go: the anytime lane (exp-594) in the portfolio; the plain engine with -fa2-lane-any=false
            Lane("fa2", () => po.Fa2Options.LaneAny ? FullSolver.SolveFa2Lane(rows, fo, timeLimitSec) : FullSolver.SolveFa2(rows, fo, timeLimitSec));
        }
        if (factorOn)
            Lane("factor", () =>
            {
                var eng = new FullOptions { BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, SharedDeadZone = sharedDz, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0, NodeBudget = po.NodeBudget, MacroStage = po.MacroStage, MacroFeatures = po.MacroFeatures };
                return Factor.FactorLane.Run(lvForGates!, new Factor.FactorOptions { NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, Engine = eng, TimeLimitSec = timeLimitSec, Solo = false }, timeLimitSec);
            });
        if (po.HubPull)
            Lane("hub-pull", () => FullSolver.SolveHubPull(rows, new FullOptions
            {
                BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, NodeBudget = po.NodeBudget, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
                HubNodeSlices = po.NodeBudget > 0 ? 1024 : 0, SharedRace = true, Net = net, MeetOwner = 5, BackOwner = 5,
            }, timeLimitSec));
        if (po.HubGen)
            Lane("hub-gen", () => FullSolver.SolveHub(rows, new FullOptions
            {
                BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, NodeBudget = po.NodeBudget, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
                HubNodeSlices = po.NodeBudget > 0 ? 1024 : 0, SharedRace = true, Net = net, MeetOwner = 4, BackOwner = 4,
            }, timeLimitSec));
        if (towardOn)
            Lane("toward", () => FullSolver.SolveTowardLane(rows, new FullOptions
            {
                BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, NodeBudget = po.NodeBudget, Net = net, MeetOwner = 2, StallScale = timeLimitSec > 0 && timeLimitSec < 600 ? timeLimitSec / 600 : 1.0,
            }, timeLimitSec, () => Volatile.Read(ref pullBest)));
        if (po.Pull)
            Lane("pull", () => FullSolver.SolvePull(rows, new FullOptions
            {
                NodeBudget = po.NodeBudget, BudgetBytes = budget, Cancel = cancel, SharedClusters = shared, Net = net,
                PublishBest = towardOn ? t => Volatile.Write(ref pullBest, t) : null,
            }, timeLimitSec));
        if (relayBank != null)
        {
            // Go relayRun: a weight-0 lane, no memory share
            Interlocked.Increment(ref running);
            var rt = new Thread(() =>
            {
                SolveResult r;
                try { r = RelayRunner.Run(relayBank, cancel, timeLimitSec, po.MemBytes, () => Volatile.Read(ref running) > 1, sw); }
                catch (Exception e) { r = new SolveResult { Reason = "relay: " + e.GetType().Name + " " + e.Message }; }
                r.Strategy = "relay";
                if (r.Solved && Verifier.CheckSolution(rows, r.Solution) is { } bad) { r.Solved = false; r.Reason = "relay: invalid solution (" + bad + ")"; }
                Interlocked.Decrement(ref running);
                lock (gate)
                {
                    all.Add(r);
                    if (r.Solved && winner == null) { winner = r; cancel.Cancel(); }
                    if (r.RelayInfo.Length > 0) relayInfo = r.RelayInfo;
                }
            }, 16 << 20) { IsBackground = true, Name = "relay" };
            threads.Add(rt); rt.Start();
        }
        foreach (var t in threads) t.Join();
        if (net != null && Environment.GetEnvironmentVariable("SOKSOLV_MEET_DEBUG") == "1")
            Console.Error.WriteLine($"meet: back adds {net.Back.Adds} fwd adds {net.Fwd.Adds} posted(to back) {net.Back.Posted} confirmed(back) {net.Back.Confirmed} posted(to fwd) {net.Fwd.Posted} confirmed(fwd) {net.Fwd.Confirmed} dropped {net.Back.Dropped + net.Fwd.Dropped}");

        if (Environment.GetEnvironmentVariable("SOKSOLV_LANE_DEBUG") == "1")
            foreach (var a in all) Console.Error.WriteLine($"lane {a.Strategy}: solved={a.Solved} reason={a.Reason} nodes={a.Nodes} ms={a.TimeMs:F0} fp={a.Fingerprint}");
        var res = winner ?? new SolveResult { Reason = string.Join("; ", all.Select(a => $"{a.Strategy}:{a.Reason}")) };
        res.Nodes = all.Sum(a => a.Nodes);
        res.PeakBytes = all.Sum(a => a.PeakBytes);
        res.TimeMs = sw.Elapsed.TotalMilliseconds;
        if (winner != null) { res.Stats = winner.Stats; }
        if (winner == null && infeasibleBoth) res.Reason = "infeasible";
        res.RelayInfo = relayInfo;
        return res;
    }
}
