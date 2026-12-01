using System.Globalization;
using System.Text;
using Soksolv.Diagnostics;
using Soksolv.Model;
using Soksolv.Search;
using Soksolv.Search.Reverse;

// soksolv [-t seconds] [-mem MiB] [-nodes N] [-header] <file.xsb> [level index (1-based)]
ClusterChecker.AStar = true; ClusterChecker.SkipCapped = true; // fast cluster proofs by default (see docs); -parity restores Go behaviour
string strategy = "all"; int revLanes = 2, revSupply = 4, revExtra = 0;
int macroStage = 5, macroFeat = 255; bool macroPlanAlt = false, macroAlt = true;
bool portFull = true, portReverse = true, portPull = true, portHubPull = true, portHubGen = true, portToward = true, portNovelty = true, portFa2 = true;
bool noMeet = false, pfOn = false, hubGenOnly = false; string? strataDump = null; bool retargetReuse = true; long hubSlices = 0;
var hfSwitches = new Dictionary<string, bool>();
double tLimit = 0; int memMb = 15360; long nodes = 0; bool header = false;
var pos = new List<string>();
var fa2o = new Fa2Options();
// relay lane (Go -relay-trial, default on): flags below; childFlags = the explicit flags a trial child inherits (Go relayArgs)
var relayCfg = new Soksolv.Search.Relay.RelayConfig(); bool relayOn = true, relayChild = false; int relayEnd = -1;
var childFlags = new List<string>();
static bool GoBool(string a) => !a.EndsWith("=false") && !a.EndsWith("=0");
for (int i = 0; i < args.Length; i++)
{
    int argStart = i;
    switch (args[i])
    {
        case "-t": tLimit = double.Parse(args[++i], CultureInfo.InvariantCulture); break;
        case "-mem": memMb = int.Parse(args[++i]); break;
        case "-nodes": nodes = long.Parse(args[++i]); break;
        case "-header": header = true; break;
        case var f when f.StartsWith("-hf-") || f.StartsWith("-diag-dead"):
        {
            string name = f.TrimStart('-'); string val = "true";
            int eq = name.IndexOf('='); if (eq >= 0) { val = name[(eq + 1)..]; name = name[..eq]; }
            hfSwitches[name] = val != "false"; break;
        }
        case "-no-relay": relayOn = false; break;
        case "-relay-child": relayChild = true; break;
        case var f when f.StartsWith("-relay-"):
        {
            // Go flag syntax: -name=value, -name value (bool flags: -name or -name=false)
            string name = f.TrimStart('-'); string? val = null;
            int eq = name.IndexOf('='); if (eq >= 0) { val = name[(eq + 1)..]; name = name[..eq]; }
            string Val() => val ?? args[++i];
            switch (name)
            {
                case "relay-trial": relayOn = val == null || GoBool(f); break;
                case "relay-back": relayCfg.Back = val == null || GoBool(f); break;
                case "relay-fzset": relayCfg.FzSet = val == null || GoBool(f); break;
                case "relay-fresh-first": relayCfg.FreshFirst = val == null || GoBool(f); break;
                case "relay-phi": relayCfg.Phi = double.Parse(Val(), CultureInfo.InvariantCulture); break;
                case "relay-unit": relayCfg.Unit = double.Parse(Val(), CultureInfo.InvariantCulture); break;
                case "relay-child-mem": relayCfg.ChildMem = double.Parse(Val(), CultureInfo.InvariantCulture); break;
                case "relay-fz-k": relayCfg.FzK = int.Parse(Val()); break;
                case "relay-end": relayEnd = int.Parse(Val()); break;
                case "relay-dump": relayCfg.DumpDir = Val(); break;
                case "relay-first": relayCfg.TrialFirst = long.Parse(Val()); relayCfg.BackFirst = Math.Max(1, relayCfg.TrialFirst / 5); break; // diagnostic (not a Go flag): first post milestones (Go: 100k forward expansions / 20k pull expansions)
                default: Console.Error.WriteLine($"unknown flag {f}"); return 2;
            }
            break;
        }
        case "-no-meet": noMeet = true; break;
        case "-hub-gen-only": hubGenOnly = true; break;
        case "-hub-strata-dump": strataDump = args[++i]; break;
        case "-hub-node-slices": hubSlices = long.Parse(args[++i]); break; // hub lanes: expansion-count slices instead of wall-clock ones (deterministic; -nodes caps the lane)
        case "-retarget-reuse=false": retargetReuse = false; break;
        case "-pf-on": pfOn = true; break; // pull: Festival-ordered pull (hub lanes' backward solver)
        case "-macro-alt": macroAlt = args[++i] != "0"; break;
        case "-macro-planalt": macroPlanAlt = true; break;
        case "-parity": ClusterChecker.AStar = false; ClusterChecker.SkipCapped = false; break; // Go-identical cluster proofs (BFS, no skipping)
        case "-macro-features": macroFeat = int.Parse(args[++i]); break;
        case "-macro-stage": macroStage = int.Parse(args[++i]); break;
        case "-cluster-astar": ClusterChecker.AStar = true; break;
        case "-cluster-check": ClusterChecker.CheckFast = true; break;
        case "-cluster-skipcap": ClusterChecker.SkipCapped = true; break;
        case "-cluster-cap": ClusterChecker.StateCap = int.Parse(args[++i]); break;
        case "-procs": i++; break; // accepted for CLI compatibility (single lane for now)
        case "-strategy": strategy = args[++i]; break;
        case "-hub-pull": portHubPull = true; break;
        case "-no-hub-pull": portHubPull = false; break;
        case "-no-hub-gen": portHubGen = false; break;
        case "-no-toward": portToward = false; break;
        case "-no-full": portFull = false; break;       // Go's portfolio has no full lane (fullLane = false)
        case "-no-reverse": portReverse = false; break;
        case "-pull": portPull = true; break;
        case "-no-pull": portPull = false; break;           // add the pull lane to the portfolio (off by default: no backward perimeter yet)
        case "-no-novelty": portNovelty = false; break;
        case "-no-fa2": portFa2 = false; break;
        case "-rev-lanes": revLanes = int.Parse(args[++i]); break;
        case "-rev-supply": revSupply = int.Parse(args[++i]); break;
        case "-rev-novelty": revExtra = 1; break;
        case var a when a.StartsWith("-fa2-") || a.StartsWith("-hot-sides"):
            {
                string nm = a.Split('=')[0];
                switch (nm)
                {
                    case "-fa2-plan": fa2o.Plan = args[++i]; break;
                    case "-fa2-oopadv": fa2o.OopAdv = int.Parse(args[++i]); break;
                    case "-fa2-edge-win": fa2o.EdgeWin = int.Parse(args[++i]); break;
                    case "-fa2-plan-exp": fa2o.PlanExp = int.Parse(args[++i]); break;
                    case "-fa2-smallfree": fa2o.SmallFree = GoBool(a); break;
                    case "-fa2-opener": fa2o.Opener = GoBool(a); break;
                    case "-fa2-noreturn": fa2o.NoReturn = GoBool(a); break;
                    case "-fa2-verifyadv": fa2o.VerifyAdv = GoBool(a); break;
                    case "-fa2-ooptail": fa2o.OopTail = GoBool(a); break;
                    case "-fa2-explorer": fa2o.Explorer = GoBool(a); break;
                    case "-fa2-rooms": fa2o.Rooms = GoBool(a); break;
                    case "-fa2-goalhot": fa2o.GoalHot = GoBool(a); break;
                    case "-fa2-dist": fa2o.Dist = GoBool(a); break;
                    case "-fa2-corral": fa2o.Corral = GoBool(a); break;
                    case "-fa2-hall": fa2o.Hall = GoBool(a); break;
                    case "-hot-sides": fa2o.HotSides = GoBool(a); break;
                    case "-fa2-lastkey": fa2o.Mobility = args[++i] == "mobility"; break;
                    case "-fa2-debug": fa2o.Debug = GoBool(a); break;
                    case "-fa2-lane-solo": fa2o.LaneSolo = GoBool(a); break;
                    case "-fa2-lane-any": fa2o.LaneAny = GoBool(a); break;
                    case "-fa2-festplan": fa2o.FestPlan = GoBool(a); break;
                    case "-fa2-festplan-dedup": fa2o.FestDedup = GoBool(a); break;
                    case "-fa2-festplan-slice": fa2o.FestSlice = int.Parse(args[++i]); break;
                    case "-fa2-plan-stream": fa2o.PlanStream = GoBool(a); break;
                    case "-fa2-stream-sources": fa2o.StreamSources = args[++i]; break;
                    case "-fa2-ring": fa2o.Ring = GoBool(a); break;
                    case "-fa2-ring-revive": fa2o.RingRevive = GoBool(a); break;
                }
                break;
            }
        default: pos.Add(args[i]); break;
    }
    // flags a relay trial child inherits: every explicit flag but the parent-only ones (Go relayArgs)
    if (args[argStart].StartsWith('-') && !(args[argStart] is "-t" or "-mem" or "-procs" or "-strategy" or "-header" or "-no-relay" || args[argStart].StartsWith("-relay-")))
        for (int k = argStart; k <= i; k++) childFlags.Add(args[k]);
}
if (pos.Count < 1) { Console.Error.WriteLine("usage: soksolv [-t seconds] [-mem MiB] [-nodes N] [-header] <file.xsb> [level index]"); return 2; }
if (header) Console.Error.Write(MachineInfo.Header());
if (relayChild) // exp-747: a relay trial child exits as soon as its parent closes our stdin or dies
    new Thread(() => { try { using var si = Console.OpenStandardInput(); var buf = new byte[256]; while (si.Read(buf, 0, buf.Length) > 0) { } } catch (IOException) { } Environment.Exit(3); }) { IsBackground = true }.Start();
relayCfg.ChildFlags = [.. childFlags];
var levels = XsbCollection.ReadFile(pos[0]);
int idx = pos.Count > 1 ? int.Parse(pos[1]) : 1;
if (idx < 1 || idx > levels.Count) { Console.Error.WriteLine("level index out of range"); return 2; }
var rows = levels[idx - 1];

var opt = new FullOptions
{
    
    NodeBudget = nodes,
    BudgetBytes = (ulong)memMb * 1024 * 1024 / 100 * 70,
    SharedClusters = new ClusterTable(16),
    SharedPenalties = new ClusterTable(16),
    SharedDeadZone = new Soksolv.Search.DeadZone.DeadZoneTable(18),
    PfOn = pfOn, RetargetReuse = retargetReuse, HubNodeSlices = hubSlices, MacroStage = macroStage, MacroFeatures = macroFeat, PlanAlt = macroPlanAlt, MacroAlt = macroAlt, Fa2 = fa2o,
};
{
    bool bundle = !hfSwitches.TryGetValue("hf-festival", out bool bv) || bv;
    bool Sw(string k) => hfSwitches.TryGetValue(k, out bool v) ? v : bundle;
    opt.HfNoReturn = Sw("hf-no-return"); opt.HfFestCorral = Sw("hf-fest-corral"); opt.HfFrozenMatch = Sw("hf-frozen-match"); opt.HfFestSched = Sw("hf-fest-sched");
    opt.HfUnweighted = Sw("hf-unweighted"); opt.HfMatchFirst = Sw("hf-match-first"); opt.HfOneAdvisor = Sw("hf-one-advisor"); opt.HfBestFest = Sw("hf-best-fest"); opt.HfFestIneff = Sw("hf-fest-ineff");
    opt.HfMeet = !noMeet; opt.HfNoDrain = hfSwitches.TryGetValue("hf-no-drain", out bool hnd) && hnd;
    opt.HfDiagDead = !hfSwitches.TryGetValue("diag-dead", out bool dd) || dd;
}
SolveResult Run(string[] r, double tl)
{
    if (relayCfg.DumpDir != null && strategy is "macro" or "novelty") // Go -relay-dump: single lanes post too (census / differential tests)
    {
        opt.RelayBank = new Soksolv.Search.Relay.RelayBank(Level.Parse(r), r, relayCfg); opt.RelayLane = strategy;
    }
    if (strategy == "reverse")
    {
        var ro = ReverseRunner.Config(revLanes, revSupply);
        ro.NodeBudget = nodes; ro.BudgetBytes = opt.BudgetBytes; ro.MemLimitBytes = (ulong)memMb * 1024 * 1024;
        return ReverseRunner.Solve(r, ro, tl);
    }
    if (strategy == "full") return FullSolver.Solve(r, opt, tl);
    if (strategy == "hf") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolveHf(r, opt, tl); }
    if (strategy == "hub-pull") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolveHubPull(r, opt, tl); }
    if (strategy is "hub-gen" or "hub")
    {
        opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0;
        return hubGenOnly ? FullSolver.SolveHubGenOnly(r, opt) : FullSolver.SolveHub(r, opt, tl);
    }
    if (strategy == "hub-strata") { opt.StallScale = 1.0; return FullSolver.SolveHubStrata(r, opt, tl, strataDump ?? "hub-strata.txt"); }
    if (strategy == "pull") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolvePull(r, opt, tl); }
    if (strategy == "fa2") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return fa2o.LaneAny && fa2o.LaneSolo ? FullSolver.SolveFa2Lane(r, opt, tl) : FullSolver.SolveFa2(r, opt, tl); }
    if (strategy == "novelty") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolveNovelty(r, opt, tl); }
    if (strategy == "dive") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolveDive(r, opt, tl); }
    if (strategy == "factor")
    {
        var lvf = Level.Parse(r);
        var eng = opt.Clone(); eng.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; eng.NodeBudget = nodes;
        return Soksolv.Search.Factor.FactorLane.Run(lvf, new Soksolv.Search.Factor.FactorOptions { NodeBudget = nodes, BudgetBytes = opt.BudgetBytes, Engine = eng, TimeLimitSec = tl, Solo = true }, tl);
    }
    if (strategy == "macro") { opt.StallScale = tl > 0 && tl < 600 ? tl / 600 : 1.0; return FullSolver.SolveMacroLane(r, opt, tl); } // main.go -stall-scale
    return Portfolio.Solve(r, new PortfolioOptions { Relay = relayOn && !relayChild ? relayCfg : null, RelayEndCell = relayEnd, Full = portFull, Reverse = portReverse, Meet = !noMeet, Pull = portPull, HubPull = portHubPull, HubGen = portHubGen, Toward = portToward, Novelty = portNovelty, Fa2 = portFa2, Fa2Options = fa2o, NodeBudget = nodes, MemBytes = (ulong)memMb << 20, RevSupply = revSupply }, tl);
}
SolveResult res;
{
    Level lvl;
    try { lvl = Level.Parse(rows); } catch (InvalidDataException) { lvl = null!; }
    // levels that start solved need a solution with at least one push: try each first push (circular.go)
    res = lvl != null && strategy != "all" && Circular.StartsSolved(lvl) ? Circular.Solve(rows, Run, tLimit) : Run(rows, tLimit);
}
string? verr = res.Solved ? Verifier.CheckSolution(rows, res.Solution) : null;
int pushes = res.Solution.Count(char.IsUpper);
var sb = new StringBuilder();
sb.Append("{\n");
sb.Append(CultureInfo.InvariantCulture, $"  \"level\": \"{Path.GetFileNameWithoutExtension(pos[0])}-{idx}\",\n");
sb.Append($"  \"solved\": {(res.Solved && verr == null ? "true" : "false")},\n");
sb.Append(CultureInfo.InvariantCulture, $"  \"time_ms\": {res.TimeMs:F1},\n");
sb.Append($"  \"moves\": {res.Solution.Length},\n  \"pushes\": {pushes},\n  \"nodes_expanded\": {res.Nodes},\n");
sb.Append(CultureInfo.InvariantCulture, $"  \"peak_memory_mb\": {res.PeakBytes / 1048576.0:F1},\n");
sb.Append(CultureInfo.InvariantCulture, $"  \"alloc_mb\": {GC.GetTotalAllocatedBytes(false) / 1048576.0:F1},\n  \"gc_gen0\": {GC.CollectionCount(0)},\n  \"gc_gen2\": {GC.CollectionCount(2)},\n");
sb.Append($"  \"stored\": {res.Stats.Stored},\n  \"generated\": {res.Stats.Generated},\n  \"duplicates\": {res.Stats.Duplicates},\n");
sb.Append($"  \"reason\": \"{res.Reason}\",\n");
if (res.Fingerprint != "") sb.Append($"  \"fingerprint\": \"{res.Fingerprint}\",\n");
if (res.RelayInfo != "") sb.Append($"  \"relay\": {res.RelayInfo},\n");
if (verr != null) sb.Append($"  \"verify_error\": \"{verr}\",\n");
sb.Append($"  \"solution\": \"{res.Solution}\",\n  \"strategy\": \"{(res.Strategy != "" ? res.Strategy : strategy)}\"\n}}\n");
Console.Out.Write(sb.ToString());
return res.Solved && verr == null ? 0 : 1;
