using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Soksolv.Model;

namespace Soksolv.Search.Relay;

/// <summary>One relay trial in the trace (Go relayTrialRec).</summary>
public sealed class RelayTrialRec
{
    public int Board; public string From = ""; public int On; public bool Walls; public int Att; public double At, Slice, Wall;
    public string End = "", Lane = ""; public double PeakMB; public bool Back;
}

/// <summary>
/// The relay lane (Go relayRun, exp-747): weight 0, no memory share. It spends a bank of Phi x elapsed wall time on short exclusive
/// trials: a fresh child process of this executable runs the whole portfolio on a posted board's residual (frozen-on-goal boxes
/// as walls; the full re-rooted board when none is frozen) for a slice of Unit x 2^k seconds (attempt k on that board) and is killed at
/// the slice's end. A back post (hub-pull's pull-tree tip B) is a child level with goals = B and `-relay-end` = the suffix's player cell.
/// While a trial runs the parent's lanes are held at their next cancellation poll (<see cref="CancelFlag.Pause"/>), the analogue of Go's
/// GOMAXPROCS(1) for the parent, so the pair never runs more busy threads than the run without relay. A child solve is prefix + child
/// solution (or child solution + suffix), verified on the original level, and wins as lane `relay`.
/// </summary>
public static class RelayRunner
{
    public static SolveResult Run(RelayBank bank, CancelFlag cancel, double timeLimitSec, ulong memLimit, Func<bool> othersAlive, Stopwatch portfolioClock)
    {
        var cfg = bank.Cfg;
        var start = Stopwatch.StartNew();
        double TimeLeft() => timeLimitSec > 0 ? timeLimitSec - portfolioClock.Elapsed.TotalSeconds : double.MaxValue;
        bool Stopped() => cancel.Raw || !othersAlive() || TimeLeft() < 1;
        var trials = new List<RelayTrialRec>();
        double spent = 0; int skippedMem = 0;
        double over = 0.3; // a trial's wall past its slice (start-up, kill latency): the largest seen
        string solvedBy = "";
        SolveResult Done(SolveResult r)
        {
            r.RelayInfo = Report(bank, trials, spent, start.Elapsed.TotalSeconds, skippedMem, solvedBy);
            return r;
        }
        while (true)
        {
            if (Stopped()) return Done(new SolveResult { Reason = $"stopped ({trials.Count} trials, {spent:F1} s)" });
            bank.WaitWake(250);
            // Pick: fewest attempts, newest on ties.
            RootBoard? b = null; int pick = -1;
            lock (bank.Lock)
            {
                int Rank(RootBoard x)
                {
                    if (cfg.FreshFirst) { if (x.Att == 0 && x.Back) return 1; return 2 * x.Att; } // exp-767: every first attempt (forward, then back) before any retry
                    if (x.Back) return 2 * x.Att + 3; // att+1, and after a forward board with that count
                    return 2 * x.Att;
                }
                for (int i = bank.Boards.Count - 1; i >= 0; i--)
                {
                    var x = bank.Boards[i];
                    if (x.Dead || cfg.FreshFirst && x.Back && x.Att > 0) continue; // back posts get one attempt
                    if (pick < 0 || Rank(x) < Rank(bank.Boards[pick])) pick = i;
                }
                if (pick >= 0) b = bank.Boards[pick];
            }
            if (b == null) continue;
            double slice = cfg.Unit * Math.Pow(2, b.Att);
            if (cfg.Phi * start.Elapsed.TotalSeconds - spent < slice + over) continue;
            double left = TimeLeft() - 0.5;
            if (left < slice)
            {
                slice = left; // the run's end cuts the last trial short
                if (slice < 1) continue;
            }
            int childMB = (int)((memLimit >> 20) * cfg.ChildMem);
            if ((double)MappedBytes() + childMB * (double)(1 << 20) > 0.9 * memLimit) { skippedMem++; continue; } // headroom short: wait for it
            var rows = b.RowsW ?? b.Rows; bool walls = b.RowsW != null;
            int att;
            lock (bank.Lock) { att = b.Att; b.Att++; }
            var t0 = Stopwatch.StartNew();
            var tr = new RelayTrialRec { Board = pick, From = b.From, On = b.On, Walls = walls, Att = att, At = Math.Round(start.Elapsed.TotalSeconds - 0, 2), Slice = slice, Back = b.Back };
            int end = b.Back ? b.Player : -1;
            var (sol, why, lane, peak) = ChildRun(cfg, cancel, rows, slice, childMB, end, TimeLeft);
            double wall = t0.Elapsed.TotalSeconds;
            spent += wall;
            over = Math.Max(over, wall - slice);
            tr.Wall = Math.Round(wall, 3); tr.End = why; tr.Lane = lane; tr.PeakMB = peak;
            if (why == "infeasible" && b.Back) lock (bank.Lock) b.Dead = true; // start -> (B, region) does not exist; the unused slice stays in the bank
            if (cfg.Debug) Console.Error.WriteLine($"relay: trial board {pick} ({b.From} on {b.On}) att {att} slice {slice:F1}: {why} {lane} {wall:F2}s (spent {spent:F1} of {cfg.Phi * start.Elapsed.TotalSeconds:F1})");
            if (sol.Length > 0)
            {
                string full = b.Prefix + sol, bw = "";
                if (b.Back) full = bank.BackCompose(b, sol, out bw);
                if (bw.Length > 0) tr.End = bw;
                else if (Verifier.CheckSolution(bank.Rows, full) == null)
                {
                    trials.Add(tr); solvedBy = lane;
                    return Done(new SolveResult { Solved = true, Solution = full });
                }
                else tr.End = "verify-failed";
            }
            trials.Add(tr);
        }
    }

    /// <summary>Process-mapped bytes (Go mappedBytes): resident set.</summary>
    public static long MappedBytes() => Environment.WorkingSet;

    /// <summary>
    /// Runs the whole portfolio on res in a child process for slice seconds while the parent's lanes are held. Returns the child's
    /// solution (or ""), why it ended, its winning lane and its peak memory (Go relayChildRun).
    /// </summary>
    static (string sol, string why, string lane, double peak) ChildRun(RelayConfig cfg, CancelFlag cancel, string[] res, double slice, int memMB, int endCell, Func<double> timeLeft)
    {
        string exe; var args = new List<string>();
        if (cfg.ChildExe != null) { exe = cfg.ChildExe; args.AddRange(cfg.ChildPrefix); }
        else
        {
            exe = Environment.ProcessPath ?? "";
            if (exe.Length == 0) return ("", "exec: no process path", "", 0);
            if (Path.GetFileNameWithoutExtension(exe) == "dotnet" && Environment.GetCommandLineArgs() is { Length: > 0 } ca && ca[0].EndsWith(".dll")) args.Add(ca[0]);
        }
        string tmp;
        try { tmp = Path.Combine(Path.GetTempPath(), "soksolv-relay-" + Guid.NewGuid().ToString("N") + ".xsb"); File.WriteAllText(tmp, string.Join("\n", res) + "\n"); }
        catch (Exception e) { return ("", "tmp: " + e.Message, "", 0); }
        try
        {
            args.AddRange(cfg.ChildFlags);
            if (endCell >= 0) args.Add($"-relay-end={endCell}");
            args.Add("-t"); args.Add(Math.Max(slice - 0.25, 0.5).ToString("F3", CultureInfo.InvariantCulture));
            args.Add("-mem"); args.Add(memMB.ToString(CultureInfo.InvariantCulture));
            args.Add("-no-relay"); args.Add("-relay-child"); // no recursive relay in children
            args.Add(tmp); args.Add("1");
            var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = !cfg.Debug, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            var t0 = Stopwatch.StartNew();
            cancel.Pause(); // the parent's lanes wait while the child owns the machine (Go: GOMAXPROCS(1))
            try
            {
                Process p;
                try { p = Process.Start(psi)!; } catch (Exception e) { return ("", "start: " + e.Message, "", 0); }
                using (p)
                {
                    var outTask = p.StandardOutput.ReadToEndAsync();
                    if (!cfg.Debug) _ = p.StandardError.ReadToEndAsync();
                    double endAt = slice + 0.35; // the child stops at slice - 0.25 s (its -t) plus its shutdown grace; killed if it has not reported by then
                    while (!p.WaitForExit(20))
                    {
                        if (cancel.Raw || t0.Elapsed.TotalSeconds > endAt || timeLeft() < -0.25)
                        {
                            try { p.Kill(true); } catch (Exception) { }
                            p.WaitForExit();
                            return ("", "killed", "", 0);
                        }
                    }
                    p.WaitForExit();
                    string json = outTask.GetAwaiter().GetResult();
                    try
                    {
                        using var doc = JsonDocument.Parse(json);
                        var root = doc.RootElement;
                        string strat = root.TryGetProperty("strategy", out var sv) ? sv.GetString() ?? "" : "";
                        double peak = root.TryGetProperty("peak_memory_mb", out var pm) && pm.ValueKind == JsonValueKind.Number ? pm.GetDouble() : 0;
                        if (root.TryGetProperty("solved", out var so) && so.ValueKind == JsonValueKind.True)
                            return (root.GetProperty("solution").GetString() ?? "", "solved", strat, peak);
                        string reason = root.TryGetProperty("reason", out var rv) ? rv.GetString() ?? "" : "";
                        return ("", reason.Length == 0 || reason.Contains(';') ? "unsolved" : reason, strat, peak);
                    }
                    catch (JsonException) { return ("", "child output", "", 0); }
                }
            }
            finally { cancel.Resume(); }
        }
        finally { try { File.Delete(tmp); } catch (IOException) { } }
    }

    static string Esc(string x) => x.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", " ");

    static string Report(RelayBank bank, List<RelayTrialRec> trials, double spent, double elapsed, int skippedMem, string solvedBy)
    {
        var sb = new StringBuilder("{");
        sb.Append(CultureInfo.InvariantCulture, $"\"posts\":{bank.Posts},\"dups\":{bank.Dups},\"dead\":{bank.DeadPosts},\"boards\":{bank.BoardsJson()},\"trials\":[");
        for (int i = 0; i < trials.Count; i++)
        {
            var t = trials[i];
            if (i > 0) sb.Append(',');
            sb.Append(CultureInfo.InvariantCulture, $"{{\"board\":{t.Board},\"from\":\"{t.From}\",\"on\":{t.On},\"walls\":{(t.Walls ? "true" : "false")},\"att\":{t.Att},\"at_s\":{t.At:F2},\"slice_s\":{t.Slice:F2},\"wall_s\":{t.Wall:F3},\"end\":\"{Esc(t.End)}\",\"lane\":\"{Esc(t.Lane)}\",\"peak_mb\":{t.PeakMB:F1}{(t.Back ? ",\"back\":true" : "")}}}");
        }
        sb.Append(CultureInfo.InvariantCulture, $"],\"spent_s\":{spent:F3},\"elapsed_s\":{elapsed:F3},\"skipped_mem\":{skippedMem}");
        if (solvedBy.Length > 0) sb.Append($",\"solved_by\":\"{solvedBy}\"");
        return sb.Append('}').ToString();
    }
}
