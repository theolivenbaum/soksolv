using System.Diagnostics;
using Soksolv.Model;

namespace Soksolv.Search;

public sealed unsafe partial class FullSolver
{
    /// <summary>
    /// The portfolio's toward lane (Go main.go "toward", exp-177/277/278): forward FESS in target mode aimed at the pull lane's best state (published
    /// by publishPullBest), retargeted when a newer target arrives after a doubling minimum slice (500 ms &lt;&lt; runs-1, at most &lt;&lt; 8), keeping the
    /// stored tree when it is small enough (RetargetReuse). Not ported: meetings with the live perimeter, previous-tree mail.
    /// </summary>
    public static SolveResult SolveTowardLane(string[] rows, FullOptions opt, double timeLimitSec, Func<TowardTarget?> best)
    {
        Level lv;
        try { lv = Level.Parse(rows, opt.CloseHoles); }
        catch (InvalidDataException e) { return new SolveResult { Reason = e.Message }; }
        var sw = Stopwatch.StartNew();
        bool Cancelled() => opt.Cancel?.Stopped ?? false;
        double Left() => timeLimitSec > 0 ? timeLimitSec - sw.Elapsed.TotalSeconds : double.MaxValue;
        TowardTarget? last = null;
        FullSolver? active = null;
        int runs = 0;
        long nodes = 0;
        bool dbg = Environment.GetEnvironmentVariable("SOKSOLV_TOWARD_DEBUG") == "1";
        var prevTrees = new List<FullSolver>();   // Go prevTrees (RetainFwdMail): compacted earlier trees, at most 4, kept to resolve meetings
        ulong PrevBytes() { ulong b = 0; foreach (var p in prevTrees) b += p.MailBytes; return b; }
        SolveResult Done(SolveResult r)
        {
            r.Nodes = nodes + (active?.mExpandedN ?? 0); r.TimeMs = sw.Elapsed.TotalMilliseconds;
            active?.Dispose(); foreach (var p in prevTrees) p.Dispose();
            return r;
        }
        while (Left() > 0.3 && !Cancelled())
        {
            var tgt = best();
            if (tgt == null || ReferenceEquals(tgt, last)) { Thread.Sleep(50); continue; }
            last = tgt; runs++;
            if (dbg) Console.Error.WriteLine($"toward run {runs} t={sw.Elapsed.TotalSeconds:F1}s tail={tgt.Tail.Length} active={(active == null ? -1 : active.nodes.Count)} expanded={(active?.mExpandedN ?? 0)} prev={prevTrees.Count}");
            double minSliceMs = 500.0 * (1L << Math.Min(runs - 1, 8));
            double startMs = sw.Elapsed.TotalMilliseconds;
            if (opt.RetargetReuse && active != null && active.n == tgt.Boxes.Length && !active.mMemFull && active.nodes.Count > 0 && active.nodes.Count <= 16384)
            {
                string? rsol = active.RetargetTo(tgt);
                if (rsol != null) return Done(new SolveResult { Solved = true, Solution = rsol });
            }
            else
            {
                if (active != null)
                {
                    nodes += active.mExpandedN;
                    if (opt.RetainFwdMail && opt.Net != null)
                    {
                        active.CompactForMail(); prevTrees.Add(active);
                        while (prevTrees.Count > 4) { prevTrees[0].Dispose(); prevTrees.RemoveAt(0); }
                    }
                    else active.Dispose();
                    active = null;
                }
                active = NewTowardReal(rows, lv, opt, tgt, 0, false, PrevBytes);
                if (prevTrees.Count > 0) active.PrevTrees = [.. prevTrees];
            }
            while (!Cancelled() && Left() > 0)
            {
                string? sol = active.TowardRun(Math.Min(0.05, Left()), out var r);
                if (sol != null) return Done(new SolveResult { Solved = true, Solution = sol });
                if (r.Reason != "timeout") break;                         // exhausted / memory / target unreachable: wait for another target
                if (sw.Elapsed.TotalMilliseconds - startMs >= minSliceMs && !ReferenceEquals(best(), tgt)) break;
            }
        }
        return Done(new SolveResult { Reason = "toward ended" });
    }
}
