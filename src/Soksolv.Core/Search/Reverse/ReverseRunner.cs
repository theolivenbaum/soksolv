using System.Diagnostics;
using Soksolv.Model;

namespace Soksolv.Search.Reverse;

/// <summary>Runs the reverse lane as Go's `-strategy reverse`: a ring of phases, each perturbed (key8 offsets), restarted when a phase fills its memory budget.</summary>
public static class ReverseRunner
{
    /// <summary>lanes: 1 = plain lane (cells + supply); 2 (Go default) = the portfolio configuration (cells, novelty, types, walks, connected best).</summary>
    public static RevOptions Config(int lanes, int supply)
    {
        var o = new RevOptions { Supply = supply, Cells = true };
        if (lanes >= 2) { o.Novelty = true; o.Types = true; o.Walks = true; o.Connected = true; }
        return o;
    }

    static double EnvD(string n) => double.TryParse(Environment.GetEnvironmentVariable(n), out var v) ? v : 0;
    static readonly bool ExpP0Lanes1 = EnvD("SOKSOLV_REV_P0LANES1") > 0;   // experiment knobs (reverse restart policy study)
    static readonly bool ExpNoCap = EnvD("SOKSOLV_REV_NOCAP") > 0;
    static readonly int ExpCapMb = (int)EnvD("SOKSOLV_REV_CAP_MB");
    static readonly double ExpPhaseSec = EnvD("SOKSOLV_REV_PHASE_SEC");
    static readonly double ExpPhase0Mult = Math.Max(1, EnvD("SOKSOLV_REV_PHASE0_MULT"));

    public static SolveResult Solve(string[] rows, RevOptions template, double timeLimitSec, Action<RevOptions>? tweak = null)
    {
        var sw = Stopwatch.StartNew();
        Level lv;
        try { lv = Level.Parse(rows, template.CloseHoles); }
        catch (InvalidDataException e) { return new SolveResult { Reason = e.Message }; }
        long nodes = 0; int quick = 0;
        // Go -stall-scale (default on, exp-349): fixed wall-clock constants scale with the budget: CellsAfter = 2 s * t/600 for t < 600 s
        double cellsAfter = template.CellsAfterSec;
        if (template.StallScale && timeLimitSec > 0 && timeLimitSec < 600) cellsAfter *= timeLimitSec / 600;
        for (int phase = 0; ; phase++)
        {
            var o = Clone(template); o.Phase = phase; o.CellsAfterSec = cellsAfter;
            if (Relay.RelayAmbient.End is { } rend && rend.Matches(lv)) o.RootCell = rend.Cell + 1; // exp-761 back-trial child: only the suffix's player region is a root
            tweak?.Invoke(o);
            if (ExpP0Lanes1 && phase == 0) { o.Novelty = false; o.Types = false; o.Walks = false; o.Connected = false; }
            if (ExpCapMb > 0 && (o.BudgetBytes == 0 || o.BudgetBytes > (ulong)ExpCapMb << 20)) o.BudgetBytes = (ulong)ExpCapMb << 20;
            long begun = sw.ElapsedMilliseconds;
            SolveResult r;
            using (var s = new ReverseSolver(lv, o))
            {
                double left = timeLimitSec > 0 ? Math.Max(0.001, timeLimitSec - sw.Elapsed.TotalSeconds) : 0;
                // phase time cap: Go's memory governor restarts a stuck phase early (GC overhead shrinks every budget); with unmanaged
                // arenas the budget never fills, so cap the phase by time instead (portfolio only, scaled like Go's stall-scale: t/6 for phase 0, t/24 later)
                double ph = ExpPhaseSec > 0 ? ExpPhaseSec * (phase == 0 ? ExpPhase0Mult : 1)
                    : template.PhaseCap && !ExpNoCap && timeLimitSec > 0 ? Math.Max(5, timeLimitSec / (phase == 0 ? 6 : 24)) : 0;
                if (ph > 0 && (left == 0 || ph < left)) { r = s.Run(ph); if (r.Reason == "timeout") r.Reason = "memory"; }
                else r = s.Run(left);
            }
            nodes += r.Nodes; r.Nodes = nodes;
            double remaining = timeLimitSec > 0 ? timeLimitSec - sw.Elapsed.TotalSeconds : double.MaxValue;
            if (r.Reason == "memory" && remaining > 1.0 && !template.Stop && !(template.Cancel?.Stopped ?? false) && template.NodeBudget == 0)
            {
                GC.Collect();
                // restart backoff: quick failures sleep with exponential backoff (20 ms .. 1 s)
                if (sw.ElapsedMilliseconds - begun >= 250) quick = 0;
                else
                {
                    double d = Math.Min(20 << Math.Min(quick, 6), 1000); quick++;
                    d = Math.Min(d, Math.Max(0, (remaining - 1.0) * 1000));
                    Thread.Sleep((int)d);
                }
                continue;
            }
            r.TimeMs = sw.Elapsed.TotalMilliseconds;
            return r;
        }
    }

    static RevOptions Clone(RevOptions t) => (RevOptions)typeof(RevOptions).GetMethod("MemberwiseClone", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(t, null)!;
}
