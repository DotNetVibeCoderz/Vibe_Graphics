using System.Numerics;
using System.Text;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.RL;

/// <summary>
/// Implemented by environments that can be playtested: where the agent is, and whether it finished the level.
/// </summary>
public interface IPlaytestProbe
{
    /// <summary>The agent's position in world units.</summary>
    Vector2 AgentPosition { get; }
    /// <summary>True once the level's goal was reached this episode.</summary>
    bool LevelCompleted { get; }
    /// <summary>Whether a position can be stood on at all (walls are excluded from coverage). Default: everything.</summary>
    bool IsWalkable(Vector2 position) => true;
}

/// <summary>Settings for <see cref="PlaytestBot.Run"/>.</summary>
public sealed record PlaytestOptions
{
    public int Episodes { get; init; } = 20;
    public int Seed { get; init; } = 100;
    /// <summary>Area covered by the coverage grid, in world units.</summary>
    public Rect Bounds { get; init; } = new(0, 0, 16, 16);
    /// <summary>Coverage cell size in world units.</summary>
    public float CellSize { get; init; } = 1f;
    /// <summary>The agent counts as stuck when it stays within this radius...</summary>
    public float StuckRadius { get; init; } = 0.75f;
    /// <summary>...for at least this many decisions.</summary>
    public int StuckDecisions { get; init; } = 30;
    /// <summary>Act deterministically (default) or sample, to explore around the policy's favourite route.</summary>
    public bool Deterministic { get; init; } = true;
    public BlitzEnvironmentOptions Environment { get; init; } = new();
}

/// <summary>A place where bots got stuck.</summary>
/// <param name="Position">Centre of the stuck cluster (world units).</param>
/// <param name="Occurrences">How many times a bot got stuck there.</param>
/// <param name="LongestDecisions">The longest stay, in decisions.</param>
public sealed record StuckPoint(Vector2 Position, int Occurrences, int LongestDecisions);

/// <summary>What a playtest found.</summary>
public sealed class PlaytestReport
{
    public int Episodes { get; init; }
    public int Completed { get; init; }
    public float CompletionRate => Episodes == 0 ? 0 : (float)Completed / Episodes;
    /// <summary>Mean decisions to finish, over completed episodes (NaN when none finished).</summary>
    public float AverageStepsToComplete { get; init; }
    public float AverageReturn { get; init; }
    public int GridWidth { get; init; }
    public int GridHeight { get; init; }
    /// <summary>Visits per coverage cell, row-major; -1 marks unwalkable cells.</summary>
    public int[] Visits { get; init; } = [];
    public int CellsVisited => Visits.Count(v => v > 0);
    public int WalkableCells => Visits.Count(v => v >= 0);
    /// <summary>Fraction of walkable cells any bot reached.</summary>
    public float Coverage => WalkableCells == 0 ? 0 : (float)CellsVisited / WalkableCells;
    public IReadOnlyList<StuckPoint> StuckPoints { get; init; } = [];

    /// <summary>A heatmap: unwalkable cells dark, unvisited cells dim, visits from blue to amber, stuck cells red.</summary>
    public Texture2D RenderHeatmap(int cellPixels = 8)
    {
        var t = new Texture2D(Math.Max(1, GridWidth * cellPixels), Math.Max(1, GridHeight * cellPixels));
        int max = Math.Max(1, Visits.Length == 0 ? 1 : Visits.Max());
        for (int cy = 0; cy < GridHeight; cy++)
        for (int cx = 0; cx < GridWidth; cx++)
        {
            int v = Visits[cy * GridWidth + cx];
            Color c = v < 0 ? new Color(22, 19, 46) : v == 0 ? new Color(44, 39, 87) :
                Color.Lerp(new Color(60, 120, 230), new Color(255, 196, 0), MathF.Sqrt((float)v / max));
            for (int y = 0; y < cellPixels; y++)
            for (int x = 0; x < cellPixels; x++) t.SetPixel(cx * cellPixels + x, cy * cellPixels + y, c);
        }
        return t;
    }

    public override string ToString()
    {
        var sb = new StringBuilder();
        sb.Append($"{Completed}/{Episodes} completed ({CompletionRate:P0})");
        if (!float.IsNaN(AverageStepsToComplete)) sb.Append($", {AverageStepsToComplete:0.#} decisions on average");
        sb.Append($", coverage {Coverage:P0} ({CellsVisited}/{WalkableCells} cells)");
        sb.Append($", {StuckPoints.Count} stuck point(s)");
        foreach (var s in StuckPoints.Take(5)) sb.Append($"\n  stuck at ({s.Position.X:0.#}, {s.Position.Y:0.#}) x{s.Occurrences}, up to {s.LongestDecisions} decisions");
        return sb.ToString();
    }
}

/// <summary>
/// Playtesting bots: run a trained policy through a level many times and report whether it can be finished, how
/// much of it the bots explore, and where they get stuck. A level that a bot trained on similar levels cannot
/// finish, or a spot where every run stalls, is worth a designer's look before a human tester ever sees it.
/// </summary>
public static class PlaytestBot
{
    /// <summary>Plays <see cref="PlaytestOptions.Episodes"/> episodes. The environment must implement <see cref="IPlaytestProbe"/>.</summary>
    public static PlaytestReport Run(Func<IBlitzEnvironment> factory, RlPolicy policy, PlaytestOptions? options = null)
    {
        var o = options ?? new PlaytestOptions();
        var game = factory();
        if (game is not IPlaytestProbe probe) throw new ArgumentException("The environment must implement IPlaytestProbe to be playtested.", nameof(factory));
        var env = new BlitzRlEnvironment(game, o.Environment);

        int gw = Math.Max(1, (int)MathF.Ceiling(o.Bounds.Width / o.CellSize)), gh = Math.Max(1, (int)MathF.Ceiling(o.Bounds.Height / o.CellSize));
        var visits = new int[gw * gh];
        for (int cy = 0; cy < gh; cy++)
        for (int cx = 0; cx < gw; cx++)
            if (!probe.IsWalkable(new Vector2(o.Bounds.X + (cx + 0.5f) * o.CellSize, o.Bounds.Y + (cy + 0.5f) * o.CellSize))) visits[cy * gw + cx] = -1;

        var obs = new float[game.ObservationSize];
        var stuck = new List<(Vector2 Pos, int Length)>();
        int completed = 0; long completedSteps = 0; double totalReturn = 0;
        for (int e = 0; e < o.Episodes; e++)
        {
            env.Reset(o.Seed + e);
            var anchor = probe.AgentPosition; int stay = 0;
            int steps = 0;
            Visit(probe.AgentPosition);
            while (true)
            {
                env.Observation.CopyTo(obs);
                var r = env.Step(policy.Act(obs, o.Deterministic));
                totalReturn += r.Reward; steps++;
                var pos = probe.AgentPosition;
                Visit(pos);
                if (Vector2.Distance(pos, anchor) <= o.StuckRadius) stay++;
                else
                {
                    if (stay >= o.StuckDecisions) stuck.Add((anchor, stay));
                    anchor = pos; stay = 0;
                }
                if (r.Done)
                {
                    if (stay >= o.StuckDecisions) stuck.Add((anchor, stay));
                    if (probe.LevelCompleted) { completed++; completedSteps += steps; }
                    break;
                }
            }
        }

        // Cluster stuck positions by coverage cell.
        var clusters = stuck.GroupBy(s => ((int)((s.Pos.X - o.Bounds.X) / o.CellSize), (int)((s.Pos.Y - o.Bounds.Y) / o.CellSize)))
            .Select(g => new StuckPoint(new Vector2(g.Average(s => s.Pos.X), g.Average(s => s.Pos.Y)), g.Count(), g.Max(s => s.Length)))
            .OrderByDescending(s => s.Occurrences).ThenByDescending(s => s.LongestDecisions).ToList();

        return new PlaytestReport
        {
            Episodes = o.Episodes, Completed = completed,
            AverageStepsToComplete = completed > 0 ? (float)completedSteps / completed : float.NaN,
            AverageReturn = (float)(totalReturn / Math.Max(1, o.Episodes)),
            GridWidth = gw, GridHeight = gh, Visits = visits, StuckPoints = clusters,
        };

        void Visit(Vector2 p)
        {
            int cx = (int)MathF.Floor((p.X - o.Bounds.X) / o.CellSize), cy = (int)MathF.Floor((p.Y - o.Bounds.Y) / o.CellSize);
            if ((uint)cx < (uint)gw && (uint)cy < (uint)gh && visits[cy * gw + cx] >= 0) visits[cy * gw + cx]++;
        }
    }

    /// <summary>Trains a bot on the level, then playtests it: the whole "can this level be finished?" check in one call.</summary>
    public static (RlTrainingResult Training, PlaytestReport Report) TrainAndPlaytest(Func<IBlitzEnvironment> factory, PolicySpec spec, RlTrainingOptions? training = null, PlaytestOptions? playtest = null)
    {
        var t = training ?? new RlTrainingOptions();
        var p = playtest ?? new PlaytestOptions();
        var result = RlTrainer.Train(factory, spec, t with { Environment = p.Environment });
        return (result, Run(factory, result.Policy, p));
    }
}
