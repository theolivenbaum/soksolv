using System.Text;
using Soksolv.Model;
using Soksolv.Search.Meet;

namespace Soksolv.Search.Relay;

/// <summary>
/// Settings of the relay lane (Go relaytrial.go / relayback.go / relaysupply.go flags, defaults as in Go):
/// -relay-phi, -relay-unit, -relay-child-mem, -relay-back, -relay-fzset, -relay-fz-k, -relay-fresh-first and the posting milestones.
/// </summary>
public sealed class RelayConfig
{
    /// <summary>Share of elapsed wall time the trials may spend (Go relayPhi).</summary>
    public double Phi = 0.125;
    /// <summary>First slice per board in seconds; attempt k gets Unit * 2^k (Go relayUnit).</summary>
    public double Unit = 2.0;
    /// <summary>Child -mem as a fraction of the parent's (Go relayChildMem).</summary>
    public double ChildMem = 0.125;
    /// <summary>A forward solver's first best-board post after this many lane expansions, then doubling (Go relayTrialFirst).</summary>
    public long TrialFirst = 100000;
    /// <summary>hub-pull's first back post after this many pull expansions, then doubling (Go relayBackFirst).</summary>
    public long BackFirst = 20000;
    /// <summary>Backward trials: hub-pull posts pull-tree strata tips (Go -relay-back, default on).</summary>
    public bool Back = true;
    /// <summary>Posting lanes also post their best board per distinct frozen-on-goal set (Go -relay-fzset, default on).</summary>
    public bool FzSet = true;
    public int FzK = 3, FzSlack = 2;
    /// <summary>Every first attempt (forward, then back) before any retry; back posts get one attempt (Go -relay-fresh-first, default on).</summary>
    public bool FreshFirst = true;
    /// <summary>Executable and leading arguments (e.g. the dll for a JIT host) that start a trial child; null: this process's own image.</summary>
    public string? ChildExe;
    public string[] ChildPrefix = [];
    /// <summary>The parent's explicit flags forwarded to the child (Go relayArgs: all but -t -mem -procs -strategy and the relay ones).</summary>
    public string[] ChildFlags = [];
    /// <summary>Census diagnostic (Go -relay-dump): every accepted post is written here (residual rows, prefix, info); single macro/novelty lanes post too.</summary>
    public string? DumpDir;
    public bool Debug = Environment.GetEnvironmentVariable("SOKSOLV_RELAY_DEBUG") is { Length: > 0 };
}

/// <summary>A back-trial child (Go relayEnd/relayEndLv): a solution counts only if it ends with the player in the region of <see cref="Cell"/>.</summary>
public sealed class RelayEnd
{
    public readonly Level Lv; public readonly int Cell;
    public RelayEnd(Level lv, int cell) { Lv = lv; Cell = cell; }

    /// <summary>Go relayEndLv == lv: the lane's level is the child's main level (not a sub-level of the factor lane etc.).</summary>
    public bool Matches(Level lv) => lv.W == Lv.W && lv.H == Lv.H && lv.Player == Lv.Player && lv.Boxes.AsSpan().SequenceEqual(Lv.Boxes);

    /// <summary>Go relayEndOK.</summary>
    public bool Ok(string sol)
    {
        if (!RelayBank.ApplyPath(Lv, sol, out var boxes, out int pl)) return true;
        return RelayBank.NormPlayer(Lv, boxes, pl) == RelayBank.NormPlayer(Lv, boxes, Cell);
    }
}

/// <summary>Thread-local context of a portfolio lane thread: the relay bank and back-trial end of the run, read by <see cref="FullOptions"/> when a lane builds its options.</summary>
public static class RelayAmbient
{
    [ThreadStatic] public static RelayBank? Bank;
    [ThreadStatic] public static RelayEnd? End;
    [ThreadStatic] public static string? Lane;
}

/// <summary>A posted start (Go rootBoard): X's boxes (sorted) and player, the moves from the original start, and the child rows.</summary>
public sealed class RootBoard
{
    public int[] Boxes = [];
    public int Player, Norm;
    public string Prefix = "";
    public string[] Rows = [];
    /// <summary>The residual (frozen-on-goal boxes as walls); null when none is frozen or it does not parse.</summary>
    public string[]? RowsW;
    public string From = "";
    public int On;
    public double At;
    public int Att;
    /// <summary>A backward post: Rows = original start -> goals = Boxes; Tail = the suffix's pushes from Boxes (player's region) to the goals.</summary>
    public bool Back, Dead;
    public MPush[] Tail = [];
    public int Depth;
}

/// <summary>
/// The relay bank (Go package-level `relay`, one per portfolio run): boards posted by the forward lanes (macro, novelty: best live
/// board, most boxes on goals / smaller h, with the moves reaching it) and by hub-pull (strata tips of the pull tree, with the
/// backward suffix). The relay lane (<see cref="RelayRunner"/>) spends a share of the elapsed time on child-process trials on them.
/// </summary>
public sealed class RelayBank
{
    public const int Cap = 64, BackCap = 12;
    public readonly Level Lv; public readonly string[] Rows; public readonly RelayConfig Cfg;
    readonly object mu = new();
    public readonly List<RootBoard> Boards = new();
    public int Posts, Dups, DeadPosts;
    volatile int count;
    readonly System.Diagnostics.Stopwatch t0 = System.Diagnostics.Stopwatch.StartNew();
    readonly SemaphoreSlim wake = new(0, 1);

    public RelayBank(Level lv, string[] rows, RelayConfig cfg) { Lv = lv; Rows = rows; Cfg = cfg; }
    /// <summary>Go relay.n: posted boards so far.</summary>
    public int Count => count;
    public double Seconds => t0.Elapsed.TotalSeconds;
    public object Lock => mu;
    public bool WaitWake(int ms) => wake.Wait(ms);
    void Wake() { if (wake.CurrentCount == 0) { try { wake.Release(); } catch (SemaphoreFullException) { } } }
    public void NoteDead() { lock (mu) DeadPosts++; }

    public int BackCount() { lock (mu) { int k = 0; foreach (var b in Boards) if (b.Back) k++; return k; } }

    // ---- geometry helpers (Go relay.go) --------------------------------------------------------------------------------------

    /// <summary>Go applyPath: plays LURD moves from lv's start; false when a move is illegal (a lowercase move into a box counts as illegal).</summary>
    public static bool ApplyPath(Level lv, string path, out int[] boxes, out int player)
    {
        var occ = new bool[lv.Wall.Length];
        foreach (int b in lv.Boxes) occ[b] = true;
        int p = lv.Player;
        boxes = []; player = p;
        foreach (char ch in path)
        {
            int d;
            switch ((char)(ch | 0x20))
            {
                case 'u': d = -lv.W; break;
                case 'd': d = lv.W; break;
                case 'l': d = -1; break;
                case 'r': d = 1; break;
                default: return false;
            }
            int y = p + d;
            if (lv.Wall[y]) return false;
            if (occ[y])
            {
                if (ch >= 'a' || lv.Wall[y + d] || occ[y + d]) return false;
                occ[y] = false; occ[y + d] = true;
            }
            p = y;
        }
        var l = new List<int>();
        for (int c = 0; c < occ.Length; c++) if (occ[c]) l.Add(c);
        boxes = [.. l]; player = p;
        return true;
    }

    /// <summary>Go normPlayer: the smallest cell the player reaches with boxes in place.</summary>
    public static int NormPlayer(Level lv, int[] boxes, int player)
    {
        var occ = new bool[lv.Wall.Length];
        foreach (int b in boxes) occ[b] = true;
        var seen = new bool[lv.Wall.Length];
        Span<int> dirs = [-lv.W, lv.W, -1, 1];
        var q = new List<int> { player };
        seen[player] = true;
        int m = player;
        for (int i = 0; i < q.Count; i++)
        {
            int c = q[i];
            m = Math.Min(m, c);
            foreach (int d in dirs)
            {
                int y = c + d;
                if (!lv.Wall[y] && !occ[y] && !seen[y]) { seen[y] = true; q.Add(y); }
            }
        }
        return m;
    }

    /// <summary>Go rootRows: the original rows with boxes and the player moved (walls, goals and widths unchanged); <paramref name="walls"/> become '#'.</summary>
    public static string[] RootRows(string[] rows, Level lv, int[] boxes, int player, ReadOnlySpan<int> walls)
    {
        var box = new bool[lv.Wall.Length]; foreach (int b in boxes) box[b] = true;
        var wall = new bool[lv.Wall.Length]; foreach (int b in walls) wall[b] = true;
        var o = new string[rows.Length];
        for (int y = 0; y < rows.Length; y++)
        {
            var b = rows[y].ToCharArray();
            for (int x = 0; x < b.Length; x++)
            {
                char ch = b[x];
                if (!(ch is ' ' or '-' or '_' or '.' or '$' or '*' or '@' or '+')) continue;
                bool goal = ch is '.' or '*' or '+';
                int c = (y + 1) * lv.W + x + 1;
                if (wall[c]) ch = '#';
                else if (box[c] && goal) ch = '*';
                else if (box[c]) ch = '$';
                else if (c == player && goal) ch = '+';
                else if (c == player) ch = '@';
                else if (goal) ch = '.';
                else if (ch != '-' && ch != '_') ch = ' ';
                b[x] = ch;
            }
            o[y] = new string(b);
        }
        return o;
    }

    /// <summary>Go goalRows: the original rows with goals = <paramref name="goals"/> (walls, start boxes and player unchanged).</summary>
    public static string[] GoalRows(string[] rows, Level lv, int[] goals)
    {
        var goal = new bool[lv.Wall.Length]; foreach (int g in goals) goal[g] = true;
        var box = new bool[lv.Wall.Length]; foreach (int b in lv.Boxes) box[b] = true;
        var o = new string[rows.Length];
        for (int y = 0; y < rows.Length; y++)
        {
            var b = rows[y].ToCharArray();
            for (int x = 0; x < b.Length; x++)
            {
                char ch = b[x];
                if (!(ch is ' ' or '-' or '_' or '.' or '$' or '*' or '@' or '+')) continue;
                int c = (y + 1) * lv.W + x + 1;
                bool g = goal[c];
                if (box[c] && g) ch = '*';
                else if (box[c]) ch = '$';
                else if (c == lv.Player && g) ch = '+';
                else if (c == lv.Player) ch = '@';
                else if (g) ch = '.';
                else if (ch != '-' && ch != '_') ch = ' ';
                b[x] = ch;
            }
            o[y] = new string(b);
        }
        return o;
    }

    /// <summary>Go residualLive (exp-674): every residual box reaches some residual goal alone (pull flood) and a perfect matching exists.</summary>
    public static bool ResidualLive(Level lv, bool[] walls, int[] boxes, int[] goals)
    {
        if (boxes.Length != goals.Length) return false;
        int n = lv.Wall.Length;
        Span<int> d = [-lv.W, lv.W, -1, 1];
        bool Wall(int c) => lv.Wall[c] || walls[c];
        var idx = new int[n]; Array.Fill(idx, -1);
        for (int i = 0; i < boxes.Length; i++) idx[boxes[i]] = i;
        var adj = new List<int>[goals.Length];
        var seen = new bool[n]; var q = new List<int>(n);
        for (int gi = 0; gi < goals.Length; gi++)
        {
            adj[gi] = new List<int>();
            Array.Clear(seen); q.Clear();
            q.Add(goals[gi]); seen[goals[gi]] = true;
            for (int i = 0; i < q.Count; i++)
            {
                int c = q[i];
                int j = idx[c]; if (j >= 0) adj[gi].Add(j);
                foreach (int dd in d)
                {
                    int nb = c + dd, p = c + 2 * dd;
                    if (!Wall(nb) && !Wall(p) && !seen[nb]) { seen[nb] = true; q.Add(nb); }
                }
            }
            if (adj[gi].Count == 0) return false;
        }
        var match = new int[boxes.Length]; Array.Fill(match, -1);
        var vis = new bool[boxes.Length];
        bool Try(int g)
        {
            foreach (int b in adj[g])
            {
                if (vis[b]) continue;
                vis[b] = true;
                if (match[b] < 0 || Try(match[b])) { match[b] = g; return true; }
            }
            return false;
        }
        for (int g = 0; g < goals.Length; g++) { Array.Clear(vis); if (!Try(g)) return false; }
        return true;
    }

    // ---- posting (Go relayPost / relayPostBack / relayBackCompose) -------------------------------------------------------------

    /// <summary>Records board (boxes, player) reached by prefix, if new (Go relayPost).</summary>
    public bool Post(int[] boxes, int player, string prefix, string from, int on, int[] frozen)
    {
        lock (mu)
        {
            if (Boards.Count >= Cap) return false;
            var bx = (int[])boxes.Clone(); Array.Sort(bx);
            if (Lv.Wall[player] || bx.Any(c => Lv.Wall[c])) return false;
            var start = (int[])Lv.Boxes.Clone(); Array.Sort(start);
            if (bx.AsSpan().SequenceEqual(start) && NormPlayer(Lv, bx, player) == NormPlayer(Lv, bx, Lv.Player)) return false; // the start itself
            int norm = NormPlayer(Lv, bx, player);
            foreach (var b in Boards)
                if (!b.Back && b.Norm == norm && b.Boxes.AsSpan().SequenceEqual(bx)) { Dups++; return false; }
            var rb = new RootBoard { Boxes = bx, Player = player, Norm = norm, Prefix = prefix, Rows = RootRows(Rows, Lv, bx, player, []), From = from, On = on };
            if (frozen.Length > 0)
            {
                var rw = RootRows(Rows, Lv, bx, player, frozen);
                try { var w = Level.Parse(rw); if (w.W == Lv.W && w.H == Lv.H) rb.RowsW = rw; } catch (InvalidDataException) { }
            }
            rb.At = Seconds;
            if (Cfg.DumpDir != null) Dump(rb, Boards.Count, frozen.Length);
            Boards.Add(rb); Posts++; count = Boards.Count;
            Wake();
            return true;
        }
    }

    /// <summary>Lane expansions at the post being dumped (Go relayDumpExp).</summary>
    public long DumpExp;

    /// <summary>Go relayDump (-relay-dump): post i's rows (the residual when frozen boxes exist), prefix and info, as files.</summary>
    void Dump(RootBoard rb, int i, int frozen)
    {
        Directory.CreateDirectory(Cfg.DumpDir!);
        string bas = Path.Combine(Cfg.DumpDir!, $"{i:00}-{rb.From}");
        File.WriteAllText(bas + ".xsb", string.Join("\n", rb.RowsW ?? rb.Rows) + "\n");
        File.WriteAllText(bas + ".path", rb.Prefix + "\n");
        bool ok = false;
        if (ApplyPath(Lv, rb.Prefix, out var bx, out int pl)) ok = bx.AsSpan().SequenceEqual(rb.Boxes) && NormPlayer(Lv, rb.Boxes, pl) == NormPlayer(Lv, rb.Boxes, rb.Player);
        File.WriteAllText(bas + ".info", $"from {rb.From} on {rb.On} frozen {frozen} prefix {rb.Prefix.Length} at_s {rb.At:F2} exp {DumpExp} prefix_ok {(ok ? "true" : "false")}\n");
    }

    /// <summary>Records tip B (boxes, player, suffix) if new; its child level is the original walls, start boxes and player with goals = B (Go relayPostBack).</summary>
    public bool PostBack(int[] boxes, int player, MPush[] tail, int on, int depth, string from)
    {
        lock (mu)
        {
            if (Boards.Count >= Cap) return false;
            var bx = (int[])boxes.Clone(); Array.Sort(bx);
            var start = (int[])Lv.Boxes.Clone(); Array.Sort(start);
            if (Lv.Wall[player] || bx.Any(c => Lv.Wall[c]) || bx.AsSpan().SequenceEqual(start)) return false;
            int norm = NormPlayer(Lv, bx, player);
            int k = 0;
            foreach (var b in Boards)
                if (b.Back)
                {
                    k++;
                    if (b.Norm == norm && b.Boxes.AsSpan().SequenceEqual(bx)) { Dups++; return false; }
                }
            if (k >= BackCap) return false;
            var rows = GoalRows(Rows, Lv, bx);
            try { var w = Level.Parse(rows); if (w.W != Lv.W || w.H != Lv.H) return false; } catch (InvalidDataException) { return false; }
            var rb = new RootBoard { Boxes = bx, Player = player, Norm = norm, Rows = rows, From = from, On = on, Back = true, Tail = (MPush[])tail.Clone(), Depth = depth, At = Seconds };
            if (Environment.GetEnvironmentVariable("SOKSOLV_RELAY_BACK_DUMP") is { Length: > 0 } dd) // diagnostic (Go): the child level and its -relay-end cell
                File.WriteAllText($"{dd}/back-{Boards.Count:00}-{from}-d{depth}-end{player}.xsb", string.Join("\n", rows) + "\n");
            Boards.Add(rb); Posts++; count = Boards.Count;
            Wake();
            return true;
        }
    }

    /// <summary>
    /// A back trial's composed solution: the child's moves sol (start -> B) plus B's suffix walked from the child's final player.
    /// On a player-region miss the child's end board is posted as a forward board instead (Go relayBackCompose). Returns "" and the reason on failure.
    /// </summary>
    public string BackCompose(RootBoard b, string sol, out string why)
    {
        why = "";
        if (!ApplyPath(Lv, sol, out var boxes, out int pl)) { why = "back-replay"; return ""; }
        Array.Sort(boxes);
        if (!boxes.AsSpan().SequenceEqual(b.Boxes)) { why = "back-not-B"; return ""; }
        string suf = MeetNet.Complete(Lv.Wall, Lv.W, b.Boxes, pl, b.Tail);
        if (suf.Length == 0 && b.Tail.Length > 0)
        {
            Post(boxes, pl, sol, "back-end", b.On, []);
            why = "back-region";
            return "";
        }
        return sol + suf;
    }

    /// <summary>The trace of the bank (Go relayReport + report()): boards with their post time, prefix length and attempts.</summary>
    public string BoardsJson()
    {
        lock (mu)
        {
            var sb = new StringBuilder("[");
            for (int i = 0; i < Boards.Count; i++)
            {
                var b = Boards[i];
                if (i > 0) sb.Append(',');
                sb.Append($"{{\"from\":\"{b.From}\",\"on\":{b.On},\"at_s\":{b.At:F2},\"prefix\":{b.Prefix.Length},\"walls\":{(b.RowsW != null ? "true" : "false")},\"att\":{b.Att}");
                if (b.Back) sb.Append($",\"back\":true,\"depth\":{b.Depth},\"suffix\":{b.Tail.Length}");
                sb.Append('}');
            }
            return sb.Append(']').ToString();
        }
    }
}
