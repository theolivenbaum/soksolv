using System.Diagnostics;
using Soksolv.Model;
using Soksolv.Search;
using Soksolv.Search.Meet;
using Soksolv.Search.Relay;

namespace Soksolv.Tests;

public class RelayTests
{
    static string[] Tiny() => ["########", "#@$  .##", "#  $ . #", "########"];

    // ---- posts of the macro / novelty lanes vs Go's own dump ----------------------------------------------------------------------------
    // Goldens: bench/golden/relay-posts.sh (Go `-strategy LANE -nodes 20000 -procs 1 -relay-dump`, first milestone lowered to 3000 in a scratch copy).
    // Every post (its rows = the residual when boxes are frozen on goals, and the moves from the start) must be identical, in order.
    [Theory]
    [InlineData("SokHard_163_36", "macro")]
    [InlineData("SokHard_163_36", "novelty")]
    [InlineData("Holland_81_27", "macro")]
    [InlineData("Holland_81_27", "novelty")]
    [InlineData("Sasquatch_IV_50_42", "macro")]
    [InlineData("Sasquatch_IV_50_42", "novelty")]
    [InlineData("Sasquatch_VI_50_24", "macro")]
    [InlineData("Sasquatch_VI_50_24", "novelty")]
    [InlineData("Grigr2002_40_24", "macro")]
    [InlineData("Grigr2002_40_24", "novelty")]
    [InlineData("Holland_81_57", "macro")]
    [InlineData("Holland_81_57", "novelty")]
    public void Posts_MatchGoDump(string level, string lane)
    {
        bool a = ClusterChecker.AStar, k = ClusterChecker.SkipCapped;
        ClusterChecker.AStar = false; ClusterChecker.SkipCapped = false; // -parity: Go-identical cluster proofs
        try
        {
            var rows = TestData.Rows(level);
            var lv = Level.Parse(rows);
            var bank = new RelayBank(lv, rows, new RelayConfig { TrialFirst = 3000, FzSet = true });
            var opt = new FullOptions { NodeBudget = 20000, SharedClusters = new ClusterTable(16), SharedPenalties = new ClusterTable(16), SharedDeadZone = new Search.DeadZone.DeadZoneTable(18), RelayBank = bank, RelayLane = lane };
            if (lane == "macro") FullSolver.SolveMacroLane(rows, opt, 0); else FullSolver.SolveNovelty(rows, opt, 0);
            string dir = Path.Combine(TestPaths.Root, "tests", "Soksolv.Tests", "golden", "relay", level + "." + lane);
            var paths = !Directory.Exists(dir) ? Array.Empty<string>() : Directory.GetFiles(dir, "*.path").OrderBy(x => x, StringComparer.Ordinal).ToArray();
            Assert.Equal(paths.Length, bank.Boards.Count);
            for (int i = 0; i < paths.Length; i++)
            {
                string stem = paths[i][..^".path".Length];
                string name = Path.GetFileName(stem);
                Assert.Equal(i.ToString("00") + "-" + bank.Boards[i].From, name);
                Assert.Equal(File.ReadAllText(stem + ".path").TrimEnd('\n'), bank.Boards[i].Prefix);
                Assert.Equal(File.ReadAllText(stem + ".xsb"), string.Join("\n", bank.Boards[i].RowsW ?? bank.Boards[i].Rows) + "\n");
            }
        }
        finally { ClusterChecker.AStar = a; ClusterChecker.SkipCapped = k; }
    }

    // ---- bank mechanics (Go relay_test.go TestRelayRootRows, relayback_test.go) -----------------------------------------------------------
    [Fact]
    public void RootRows_KeepWallsGoalsAndSolveFromX()
    {
        var rows = Tiny(); var lv = Level.ParseRaw(rows);
        var bank = new RelayBank(lv, rows, new RelayConfig());
        int[] box = (int[])lv.Boxes.Clone();
        for (int i = 0; i < box.Length; i++) if (box[i] == lv.Player + 1) box[i]++;
        int player = lv.Player + 1;
        Assert.True(bank.Post(box, player, "R", "macro", 0, []));
        Assert.Equal(1, bank.Count);
        Assert.False(bank.Post(box, player, "R", "macro", 0, [])); // same board: a dup
        Assert.Equal(1, bank.Dups);
        Assert.False(bank.Post(lv.Boxes, lv.Player, "", "macro", 0, [])); // the start itself
        var b = bank.Boards[0];
        var lv2 = Level.ParseRaw(b.Rows);
        Assert.Equal(lv.Wall, lv2.Wall); Assert.Equal(lv.Goal, lv2.Goal); Assert.Equal(player, lv2.Player);
        Assert.Equal(b.Boxes, lv2.Boxes);
        // a solution from X, prefixed, is a solution of the original level
        var r = FullSolver.Solve(b.Rows, new FullOptions(), 10);
        Assert.True(r.Solved);
        Assert.Null(Verifier.CheckSolution(rows, b.Prefix + r.Solution));
    }

    [Fact]
    public void ApplyPath_AndRegions()
    {
        var rows = Tiny(); var lv = Level.Parse(rows);
        Assert.True(RelayBank.ApplyPath(lv, "R", out var bx, out int pl));
        Assert.Equal(lv.Player + 1, pl);
        Assert.Contains(lv.Player + 2, bx);
        Assert.False(RelayBank.ApplyPath(lv, "r", out _, out _));   // a lowercase move into a box
        Assert.False(RelayBank.ApplyPath(lv, "L", out _, out _));   // into the wall
        // a back-trial child accepts a wrong region only when the replay is impossible
        var end = new RelayEnd(lv, lv.Player);
        Assert.True(end.Ok("R"));
    }

    [Fact]
    public void BackCompose_JoinsChildAndSuffix()
    {
        string[] rows = ["#########", "#@ $  . #", "#  $  . #", "#  $  . #", "#########"];
        var lv = Level.Parse(rows);
        int W = lv.W; int At(int x, int y) => (y + 1) * W + x + 1; // cell of rows[y][x]
        // B: the first box pushed one step right; its suffix pushes it back to the goal (two more pushes) with the player in its region
        int[] B = [At(4, 1), At(3, 2), At(3, 3)];
        var tail = new[] { new MPush(At(4, 1), 3), new MPush(At(5, 1), 3), new MPush(At(3, 2), 3), new MPush(At(4, 2), 3), new MPush(At(5, 2), 3), new MPush(At(3, 3), 3), new MPush(At(4, 3), 3), new MPush(At(5, 3), 3) };
        var bank = new RelayBank(lv, rows, new RelayConfig());
        Assert.True(bank.PostBack(B, At(3, 1), tail, 0, 3, "hub-pull"));
        Assert.Equal(1, bank.BackCount());
        var b = bank.Boards[0];
        Assert.True(b.Back);
        var clv = Level.Parse(b.Rows);
        Assert.Equal(lv.Wall, clv.Wall); Assert.Equal(lv.Player, clv.Player); Assert.All(B, c => Assert.True(clv.Goal[c]));
        string full = bank.BackCompose(b, "rR", out string why);
        Assert.Equal("", why);
        Assert.Null(Verifier.CheckSolution(rows, full));
        Assert.Equal("", bank.BackCompose(b, "r", out why)); Assert.NotEqual("", why); // not B
    }

    // A back trial end to end: B = the board after the first half of a known solution, its suffix = the second half. The child level has goals = B
    // and -relay-end = the suffix's player cell; the portfolio solves it with the solution ending in that region, and it composes with the suffix.
    [Theory]
    [InlineData("Microban_155_65")]
    [InlineData("Microban_155_31")]
    [InlineData("SokEvo_107_55")]
    public void BackTrial_ChildSolvesAndComposes(string level)
    {
        var rows = TestData.Rows(level); var lv = Level.Parse(rows);
        var sol = FullSolver.Solve(rows, new FullOptions(), 20);
        Assert.True(sol.Solved);
        Span<int> dirs = [-lv.W, lv.W, -1, 1];
        var occ = new bool[lv.Cells]; foreach (int bx0 in lv.Boxes) occ[bx0] = true;
        int p = lv.Player; var pushes = new List<MPush>(); var cut = new List<(int[] boxes, int player, int npush)>();
        foreach (char ch in sol.Solution)
        {
            int di = "udlr".IndexOf(char.ToLowerInvariant(ch)); int y = p + dirs[di];
            if (char.IsUpper(ch)) { pushes.Add(new MPush(y, (sbyte)di)); occ[y] = false; occ[y + dirs[di]] = true; }
            p = y;
        }
        int k = pushes.Count / 2;
        // replay the first k pushes to get B and its player
        Array.Fill(occ, false); foreach (int bx0 in lv.Boxes) occ[bx0] = true; p = lv.Player; int done = 0; string prefix = "";
        foreach (char ch in sol.Solution)
        {
            if (done == k) break;
            int di = "udlr".IndexOf(char.ToLowerInvariant(ch)); int y = p + dirs[di];
            if (char.IsUpper(ch)) { occ[y] = false; occ[y + dirs[di]] = true; done++; }
            p = y; prefix += ch;
        }
        var B = Enumerable.Range(0, lv.Cells).Where(c => occ[c]).ToArray();
        var bank = new RelayBank(lv, rows, new RelayConfig());
        Assert.True(bank.PostBack(B, p, pushes.Skip(k).ToArray(), 0, k, "hub-pull"));
        var b = bank.Boards[0];
        var r = Portfolio.Solve(b.Rows, new PortfolioOptions { MemBytes = 2048UL << 20, RelayEndCell = b.Player }, 30);
        Assert.True(r.Solved, r.Reason);
        Assert.Null(Verifier.CheckSolution(b.Rows, r.Solution));
        var end = new RelayEnd(Level.Parse(b.Rows), b.Player);
        Assert.True(end.Ok(r.Solution));
        string full = bank.BackCompose(b, r.Solution, out string why);
        Assert.Equal("", why);
        Assert.Null(Verifier.CheckSolution(rows, full));
    }

    // ---- the scheduler with a stub child (a shell command printing the child's JSON) ------------------------------------------------------
    static SolveResult RunStub(RelayBank bank, string childJson, double limit = 30)
    {
        bank.Cfg.ChildExe = "/bin/sh"; bank.Cfg.ChildPrefix = ["-c", "cat > /dev/null & echo '" + childJson + "'", "stub"];
        var cancel = new CancelFlag();
        return RelayRunner.Run(bank, cancel, limit, 4096UL << 20, () => true, Stopwatch.StartNew());
    }

    [Fact]
    public void Runner_ComposesPrefixAndChildSolution()
    {
        var rows = Tiny(); var lv = Level.Parse(rows);
        var cfg = new RelayConfig { Phi = 1000, Unit = 1 };
        var bank = new RelayBank(lv, rows, cfg);
        int[] box = (int[])lv.Boxes.Clone();
        for (int i = 0; i < box.Length; i++) if (box[i] == lv.Player + 1) box[i]++;
        Assert.True(bank.Post(box, lv.Player + 1, "R", "macro", 0, []));
        var r = RunStub(bank, "{\"solved\":true,\"solution\":\"RRlldRR\",\"strategy\":\"stub\",\"peak_memory_mb\":1.5}");
        Assert.True(r.Solved, r.Reason + " " + r.RelayInfo);
        Assert.Equal("RRRlldRR", r.Solution);
        Assert.Null(Verifier.CheckSolution(rows, r.Solution));
        Assert.Contains("\"solved_by\":\"stub\"", r.RelayInfo);
    }

    [Fact]
    public void Runner_RejectsAnInvalidChildSolution_AndRetriesOnTheNextSlice()
    {
        var rows = Tiny(); var lv = Level.Parse(rows);
        var bank = new RelayBank(lv, rows, new RelayConfig { Phi = 1000, Unit = 1 });
        int[] box = (int[])lv.Boxes.Clone();
        for (int i = 0; i < box.Length; i++) if (box[i] == lv.Player + 1) box[i]++;
        bank.Post(box, lv.Player + 1, "R", "macro", 0, []);
        var sw = Stopwatch.StartNew();
        var r = RunStub(bank, "{\"solved\":true,\"solution\":\"uuu\",\"strategy\":\"stub\"}", 6);
        Assert.False(r.Solved);
        Assert.Contains("verify-failed", r.RelayInfo);
        Assert.True(bank.Boards[0].Att >= 2); // attempted again on the next (doubled) slice
    }

    [Fact]
    public void Runner_InfeasibleBackBoardIsRetired()
    {
        string[] rows = ["#########", "#@ $  . #", "#  $  . #", "#  $  . #", "#########"];
        var lv = Level.Parse(rows);
        int W = lv.W; int At(int x, int y) => (y + 1) * W + x + 1; // cell of rows[y][x]
        var bank = new RelayBank(lv, rows, new RelayConfig { Phi = 1000, Unit = 1 });
        Assert.True(bank.PostBack([At(4, 1), At(3, 2), At(3, 3)], At(3, 1), [new MPush(At(4, 1), 3)], 0, 1, "hub-pull"));
        var r = RunStub(bank, "{\"solved\":false,\"reason\":\"infeasible\",\"strategy\":\"pull\"}", 5);
        Assert.False(r.Solved);
        Assert.True(bank.Boards[0].Dead);
        Assert.Contains("\"end\":\"infeasible\"", r.RelayInfo);
    }

    [Fact]
    public void Pause_HoldsPollingLanesUntilResume()
    {
        var c = new CancelFlag();
        c.Pause();
        var polled = new ManualResetEventSlim();
        var t = new Thread(() => { _ = c.Stopped; polled.Set(); }) { IsBackground = true };
        t.Start();
        Assert.False(polled.Wait(300));   // held
        Assert.False(c.Raw);              // the relay lane's own poll is not
        c.Resume();
        Assert.True(polled.Wait(2000));
        c.Pause(); c.Cancel();            // cancelling releases a paused run
        Assert.True(c.Stopped);
    }

    // ---- portfolio wiring ----------------------------------------------------------------------------------------------------------------------
    [Fact]
    public void Portfolio_WithRelayLane_SolvesAndTheRelayLaneExits()
    {
        var rows = TestData.Rows("Holland_81_27");
        var sw = Stopwatch.StartNew();
        var r = Portfolio.Solve(rows, new PortfolioOptions { MemBytes = 2048UL << 20, Relay = new RelayConfig() }, 60);
        Assert.True(r.Solved, r.Reason);
        Assert.Null(Verifier.CheckSolution(rows, r.Solution));
        Assert.True(sw.Elapsed.TotalSeconds < 30);
    }

    [Fact]
    public void Portfolio_RelayLaneEndsWhenAllLanesEnd()
    {
        var rows = TestData.Rows("Holland_81_57");
        var r = Portfolio.Solve(rows, new PortfolioOptions { MemBytes = 2048UL << 20, NodeBudget = 200, HubPull = false, HubGen = false, Toward = false, Relay = new RelayConfig() }, 20);
        Assert.False(r.Solved);
        Assert.Contains("relay", r.Reason);
    }
}
