using Soksolv.Model;
using Soksolv.Search;

namespace Soksolv.Tests;

/// <summary>The anytime fa2 lane (Go fa2lane.go / fa2stream.go): baton scheduling, memory ring, and Go parity under -fa2-lane-solo.</summary>
public class Fa2LaneTests
{
    static FullOptions Opt(long nodes) => new() { NodeBudget = nodes, SharedClusters = new ClusterTable(16), SharedDeadZone = new Search.DeadZone.DeadZoneTable(18), Fa2 = new Fa2Options { LaneSolo = true } };

    // Golden values from the Go solver (bench/fa2lane-parity.py): `soksolv -strategy fa2 -fa2-lane-solo -nodes N` (solved, nodes_expanded, pushes).
    // Sonic -3- #26 / Frantisek Pokorny #3 are won by engine 1 (plan4 planned in its own slices), #43 / #18 by the plan stream's engine "b" (exp-689 levers).
    [Theory]
    [InlineData("Sonic3_26", 400000, 3733, 775)]
    [InlineData("Sonic3_43", 400000, 3724, 755)]
    [InlineData("Sonic3_18", 400000, 4186, 474)]
    [InlineData("FrantisekPokorny_3", 400000, 3714, 388)]
    public void LaneSolo_MatchesGoCounts(string level, int nodes, int expected, int pushes)
    {
        bool a = ClusterChecker.AStar, s = ClusterChecker.SkipCapped;
        ClusterChecker.AStar = false; ClusterChecker.SkipCapped = false;
        try
        {
            var rows = TestData.Rows(level);
            var r = FullSolver.SolveFa2Lane(rows, Opt(nodes), 120);
            Assert.True(r.Solved, r.Reason);
            Assert.Null(Verifier.CheckSolution(rows, r.Solution));
            Assert.Equal(expected, r.Nodes);
            Assert.Equal(pushes, r.Solution.Count(char.IsUpper));
        }
        finally { ClusterChecker.AStar = a; ClusterChecker.SkipCapped = s; }
    }

    /// <summary>The plain fa2 engine alone (Go -strategy fa2) does not solve these boards in the same budget: the lane's extra plans are what wins them.</summary>
    [Fact]
    public void PlainFa2_DoesNotSolveLaneBoardInTheLaneBudget()
    {
        bool a = ClusterChecker.AStar, s = ClusterChecker.SkipCapped;
        ClusterChecker.AStar = false; ClusterChecker.SkipCapped = false;
        try
        {
            var r = FullSolver.SolveFa2(TestData.Rows("Sonic3_18"), new FullOptions { NodeBudget = 4200, SharedClusters = new ClusterTable(16), SharedDeadZone = new Search.DeadZone.DeadZoneTable(18) }, 120);
            Assert.False(r.Solved);
        }
        finally { ClusterChecker.AStar = a; ClusterChecker.SkipCapped = s; }
    }

    /// <summary>The macro lane publishes its complete plan4 list (Go fa2PublishPlan) and the lane runs engine 1 on it.</summary>
    [Fact]
    public void MacroLane_PublishesPlan4_AndLaneUsesIt()
    {
        var rows = TestData.Rows("Sonic3_26");
        var board = new Fa2PlanBoard();
        var mo = new FullOptions { NodeBudget = 6000, Fa2Board = board, SharedClusters = new ClusterTable(16) };
        FullSolver.SolveMacroLane(rows, mo, 120);
        Assert.True(board.Published);
        var fo = new FullOptions { NodeBudget = 100000, Fa2Board = board, SharedClusters = new ClusterTable(16), SharedDeadZone = new Search.DeadZone.DeadZoneTable(18) };
        var r = FullSolver.SolveFa2Lane(rows, fo, 120);
        Assert.True(r.Solved, r.Reason);
        Assert.Null(Verifier.CheckSolution(rows, r.Solution));
    }

    [Fact]
    public void Baton_StreamEngineAlternatesWithOldEngines()
    {
        var b = new Baton([true, false, false], 0);
        int s = b.AddSlot(true, false);
        Assert.Equal(Baton.Old, s);
        var log = new List<int>();
        Thread Run(int me) => new(() =>
        {
            b.Wait(me);
            for (int i = 0; i < 3; i++) { log.Add(me); b.Yield(me); }
            b.Done(me, false);
        });
        var t0 = Run(0); var t3 = Run(s);
        t0.Start(); t3.Start();
        b.Release(0);
        Assert.True(t0.Join(10000) && t3.Join(10000));
        Assert.Equal([0, 3, 0, 3, 0, 3], log);
    }

    [Fact]
    public void Baton_MaxTurnsStopsTheLane()
    {
        var b = new Baton([true, false, false], 0) { MaxTurns = 3 };
        Assert.True(b.Yield(0)); Assert.True(b.Yield(0));
        Assert.False(b.Yield(0));
        Assert.True(b.Stopped);
    }

    [Fact]
    public void Baton_RingRetiresTheStalestEngineWhenOverTheShare()
    {
        var b = new Baton([true, true, true], 0) { Ring = true };
        Assert.False(b.RingOver(0, 100, 5, 1000));
        Assert.False(b.RingOver(1, 100, 50, 1000));
        Assert.False(b.RingOver(2, 900, 10, 1000));   // sum 1100 > 1000: engine 1 (longest without improving) is retired, not the caller
        Assert.True(b.RingOver(1, 100, 51, 1000));
        Assert.False(b.RingOver(0, 100, 6, 1000));    // 1 no longer counts: 1000 fits
        b.Done(1, false);
        Assert.False(b.RingOver(2, 2000, 11, 0));     // limit 0: unbounded
    }

    [Fact]
    public void FestPlan_PublishedPlanIsASnapshot_AndSameDetectsEqualLists()
    {
        // two lane runs on the same board plan the same Festival-style / default plans: the dedup must see equal lists as equal
        var rows = TestData.Rows("Sonic3_26");
        var r1 = FullSolver.SolveFa2Lane(rows, Opt(40000), 60);
        var r2 = FullSolver.SolveFa2Lane(rows, Opt(40000), 60);
        Assert.Equal(r1.Nodes, r2.Nodes);   // the lane is deterministic under -nodes
        Assert.Equal(r1.Solution, r2.Solution);
    }
}
