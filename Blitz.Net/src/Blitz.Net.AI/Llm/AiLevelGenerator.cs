using System.Text;
using System.Text.Json;
using Blitz.Net.AI.Procedural;
using Blitz.Net.Navigation;

namespace Blitz.Net.AI.Llm;

/// <summary>What to generate.</summary>
public sealed record LevelRequest
{
    public int Width { get; init; } = 32;
    public int Height { get; init; } = 20;
    /// <summary>Free-form theme, e.g. "flooded crypt", "goblin cave", "castle dungeon".</summary>
    public string Theme { get; init; } = "dungeon";
    /// <summary>1 (easy) .. 5 (hard): enemy density and maze complexity hint.</summary>
    public int Difficulty { get; init; } = 2;
    /// <summary>Seed for the procedural fallback/repairs (and the offline path), so results are reproducible.</summary>
    public int Seed { get; init; } = 1;
    public string? ExtraInstructions { get; init; }
}

/// <summary>Where a generated level came from.</summary>
public enum LevelSource : byte
{
    /// <summary>The LLM layout was valid as-is.</summary>
    Llm,
    /// <summary>The LLM layout needed repairs (size, characters, connectivity, spawn/exit).</summary>
    LlmRepaired,
    /// <summary>Procedural generator (offline, or the LLM output was unusable).</summary>
    Procedural,
}

/// <summary>Result of validation.</summary>
public sealed class LevelValidation
{
    public List<string> Errors { get; } = new();
    public bool IsValid => Errors.Count == 0;
    public override string ToString() => IsValid ? "valid" : string.Join("; ", Errors);
}

/// <summary>A generated level.</summary>
public sealed class GeneratedLevel
{
    public required TileGrid Grid { get; init; }
    public required LevelSource Source { get; init; }
    public GridPoint Spawn { get; init; }
    public GridPoint Exit { get; init; }
    /// <summary>Problems found in the LLM output (and repaired), or why the fallback was used.</summary>
    public List<string> Issues { get; init; } = new();
    /// <summary>Raw LLM output (null when procedural).</summary>
    public string? Raw { get; init; }
    public string[] Rows => Grid.ToAscii(AiLevelGenerator.Legend);
}

/// <summary>
/// Generates tile levels with an LLM and guarantees they are playable. The model is asked for strict JSON
/// (<c>{"legend": {...}, "rows": ["#####", ...]}</c>); the result is validated (size, allowed characters,
/// spawn and exit present, every walkable cell connected), repaired where possible (pad/crop, unknown chars
/// → wall, border walls, carved connections, placed spawn/exit) and otherwise replaced by a deterministic
/// procedural level chosen from the theme. Without a client it is fully procedural and deterministic per seed.
/// <code>
/// var gen = new AiLevelGenerator(LlmClientFactory.FromEnvironment());
/// GeneratedLevel level = await gen.GenerateAsync(new LevelRequest { Width = 40, Height = 24, Theme = "ice cave", Seed = 7 });
/// NavGrid nav = level.Grid.ToNavGrid();
/// </code>
/// </summary>
public sealed class AiLevelGenerator(ILlmClient? client = null)
{
    /// <summary>Characters the model may use.</summary>
    public static IReadOnlyDictionary<char, int> Legend => Tiles.DefaultLegend;

    private static readonly Dictionary<char, string> LegendNames = new()
    {
        ['#'] = "wall", ['.'] = "floor", ['S'] = "player spawn (exactly one)", ['E'] = "exit (exactly one)",
        ['D'] = "door", ['~'] = "water (not walkable)", ['T'] = "treasure", ['M'] = "monster",
    };

    public ILlmClient? Client { get; set; } = client;
    /// <summary>LLM attempts before falling back (a retry includes the validation errors as feedback).</summary>
    public int MaxLlmAttempts { get; set; } = 2;
    public int MaxTokens { get; set; } = 8000;
    /// <summary>Accept repaired LLM levels (true) or require a valid one and otherwise fall back (false).</summary>
    public bool AllowRepair { get; set; } = true;

    public async Task<GeneratedLevel> GenerateAsync(LevelRequest request, CancellationToken ct = default)
    {
        var issues = new List<string>();
        if (Client != null)
        {
            string? feedback = null;
            for (int attempt = 0; attempt < MaxLlmAttempts; attempt++)
            {
                string raw;
                try
                {
                    var req = new LlmRequest { JsonMode = true, MaxTokens = MaxTokens, Temperature = 0.7f };
                    req.Messages.Add(ChatMessage.System(SystemPrompt));
                    req.Messages.Add(ChatMessage.User(BuildUserPrompt(request, feedback)));
                    var resp = await Client.CompleteAsync(req, ct).ConfigureAwait(false);
                    raw = resp.Text;
                }
                catch (Exception e) when (e is LlmException || e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
                {
                    issues.Add("LLM error: " + e.Message);
                    break;
                }

                var rows = ParseRows(raw, out var parseError);
                if (rows == null) { issues.Add("unparseable output: " + parseError); feedback = parseError; continue; }

                var validation = Validate(rows, request.Width, request.Height);
                if (validation.IsValid)
                {
                    return Finish(TileGrid.FromAscii(rows, Legend), LevelSource.Llm, issues, raw);
                }
                issues.AddRange(validation.Errors);
                if (AllowRepair)
                {
                    var repaired = Repair(rows, request);
                    if (Validate(repaired.ToAscii(Legend), request.Width, request.Height).IsValid)
                        return Finish(repaired, LevelSource.LlmRepaired, issues, raw);
                }
                feedback = validation.ToString();
            }
        }
        else issues.Add("offline: no LLM client configured");
        return Finish(GenerateProcedural(request), LevelSource.Procedural, issues, null);
    }

    private static GeneratedLevel Finish(TileGrid grid, LevelSource source, List<string> issues, string? raw) => new()
    {
        Grid = grid, Source = source, Issues = issues, Raw = raw,
        Spawn = grid.Find(Tiles.Spawn) ?? default, Exit = grid.Find(Tiles.Exit) ?? default,
    };

    internal static string SystemPrompt
    {
        get
        {
            var sb = new StringBuilder("You are a level designer for a 2D top-down tile game. Output ONLY a JSON object of the form ");
            sb.Append("{\"legend\": {\"#\": \"wall\", ...}, \"rows\": [\"#####\", ...]} with no prose and no code fences. Allowed characters:\n");
            foreach (var (c, n) in LegendNames) sb.Append("  '").Append(c).Append("' = ").Append(n).Append('\n');
            sb.Append("Constraints: every row has exactly the requested width; exactly the requested number of rows; the outer border is all '#'; ");
            sb.Append("exactly one 'S' and one 'E'; every walkable cell (anything except '#' and '~') is reachable from 'S' moving up/down/left/right.");
            return sb.ToString();
        }
    }

    internal static string BuildUserPrompt(LevelRequest r, string? feedback)
    {
        var sb = new StringBuilder();
        sb.Append($"Design a {r.Width}x{r.Height} level (width {r.Width} characters, {r.Height} rows). Theme: {r.Theme}. Difficulty {Math.Clamp(r.Difficulty, 1, 5)} of 5 ");
        sb.Append("(more 'M' and longer winding routes when harder). Place a few 'T' rewards off the main route.");
        if (!string.IsNullOrWhiteSpace(r.ExtraInstructions)) sb.Append(' ').Append(r.ExtraInstructions);
        if (feedback != null) sb.Append("\nYour previous answer was rejected: ").Append(feedback).Append(". Fix these problems.");
        return sb.ToString();
    }

    /// <summary>Parses the "rows" array from model output (JSON, possibly wrapped in prose). Returns null on failure.</summary>
    public static List<string>? ParseRows(string raw, out string error)
    {
        error = "";
        var json = LlmText.ExtractJsonObject(raw);
        if (json == null) { error = "no JSON object found"; return null; }
        try
        {
            using var doc = JsonDocument.Parse(json);
            JsonElement rowsEl;
            if (!doc.RootElement.TryGetProperty("rows", out rowsEl) && !doc.RootElement.TryGetProperty("map", out rowsEl)) { error = "missing \"rows\""; return null; }
            var rows = new List<string>();
            if (rowsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var r in rowsEl.EnumerateArray()) if (r.ValueKind == JsonValueKind.String) rows.Add(r.GetString() ?? "");
            }
            else if (rowsEl.ValueKind == JsonValueKind.String)
            {
                rows.AddRange((rowsEl.GetString() ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(s => s.TrimEnd('\r')));
            }
            if (rows.Count == 0) { error = "\"rows\" is empty"; return null; }
            return rows;
        }
        catch (JsonException e) { error = "invalid JSON: " + e.Message; return null; }
    }

    /// <summary>Checks size, characters, border, spawn/exit counts and full connectivity.</summary>
    public static LevelValidation Validate(IReadOnlyList<string> rows, int width, int height)
    {
        var v = new LevelValidation();
        if (rows.Count != height) v.Errors.Add($"expected {height} rows, got {rows.Count}");
        int badLen = 0;
        foreach (var r in rows) if (r.Length != width) badLen++;
        if (badLen > 0) v.Errors.Add($"{badLen} row(s) not exactly {width} characters");
        var bad = new SortedSet<char>();
        int spawns = 0, exits = 0;
        foreach (var r in rows)
            foreach (var c in r)
            {
                if (!Legend.ContainsKey(c)) bad.Add(c);
                if (c == 'S') spawns++; else if (c == 'E') exits++;
            }
        if (bad.Count > 0) v.Errors.Add("unknown characters: " + string.Concat(bad));
        if (spawns != 1) v.Errors.Add($"expected exactly one 'S', found {spawns}");
        if (exits != 1) v.Errors.Add($"expected exactly one 'E', found {exits}");
        if (!v.IsValid) return v;

        var grid = TileGrid.FromAscii(rows, Legend);
        for (int x = 0; x < width; x++)
            if (grid[x, 0] != Tiles.Wall || grid[x, height - 1] != Tiles.Wall) { v.Errors.Add("border is not closed"); return v; }
        for (int y = 0; y < height; y++)
            if (grid[0, y] != Tiles.Wall || grid[width - 1, y] != Tiles.Wall) { v.Errors.Add("border is not closed"); return v; }
        int walkable = grid.CountWalkable();
        int reached = grid.FloodFill(grid.Find(Tiles.Spawn)!.Value);
        if (reached != walkable) v.Errors.Add($"{walkable - reached} walkable cell(s) unreachable from spawn");
        return v;
    }

    /// <summary>Best-effort repair of a malformed layout into a valid one.</summary>
    public static TileGrid Repair(IReadOnlyList<string> rows, LevelRequest request)
    {
        int w = request.Width, h = request.Height;
        var grid = new TileGrid(w, h, Tiles.Wall);
        for (int y = 0; y < Math.Min(h, rows.Count); y++)
        for (int x = 0; x < Math.Min(w, rows[y].Length); x++)
            grid[x, y] = Legend.TryGetValue(rows[y][x], out var t) ? t : Tiles.Wall;
        grid.SetBorder();

        // keep only the first spawn/exit
        var spawn = grid.Find(Tiles.Spawn); var exit = grid.Find(Tiles.Exit);
        for (int i = 0; i < grid.Cells.Length; i++)
        {
            if (grid.Cells[i] == Tiles.Spawn && spawn is { } s && i != s.Y * w + s.X) grid.Cells[i] = Tiles.Floor;
            if (grid.Cells[i] == Tiles.Exit && exit is { } e && i != e.Y * w + e.X) grid.Cells[i] = Tiles.Floor;
        }

        if (grid.CountWalkable() < Math.Max(4, w * h / 10)) return GenerateProcedural(request); // nothing usable
        grid.ConnectRegions();
        if (spawn == null || exit == null)
        {
            if (spawn != null) grid[spawn.Value] = Tiles.Floor;
            if (exit != null) grid[exit.Value] = Tiles.Floor;
            grid.PlaceSpawnAndExit(new GridPoint(1, 1));
        }
        return grid;
    }

    /// <summary>Deterministic procedural level for the theme (cave → cellular automata, open/organic → drunkard walk, else BSP dungeon).</summary>
    public static TileGrid GenerateProcedural(LevelRequest r)
    {
        string theme = r.Theme.ToLowerInvariant();
        TileGrid grid;
        if (theme.Contains("cave") || theme.Contains("cavern") || theme.Contains("mine"))
            grid = CellularAutomataCaves.Generate(r.Width, r.Height, r.Seed);
        else if (theme.Contains("forest") || theme.Contains("ruin") || theme.Contains("swamp") || theme.Contains("organic"))
            grid = DrunkardWalk.Generate(r.Width, r.Height, r.Seed, 0.45f);
        else
        {
            int leaf = Math.Clamp(Math.Min(r.Width, r.Height) / 3, 5, 10);
            grid = BspDungeon.Generate(r.Width, r.Height, r.Seed, new BspDungeon.Options { MinLeafSize = leaf, MinRoomSize = Math.Max(3, leaf - 4) }).Grid;
        }
        grid.PlaceSpawnAndExit(new GridPoint(1, 1));

        // sprinkle treasure and monsters deterministically on floor cells
        var rng = new Mathematics.FastRandom((ulong)(uint)r.Seed * 31 + 99);
        int floor = grid.Count(Tiles.Floor);
        int monsters = Math.Max(1, floor * Math.Clamp(r.Difficulty, 1, 5) / 120), treasure = Math.Max(1, floor / 150);
        Scatter(Tiles.Enemy, monsters); Scatter(Tiles.Treasure, treasure);
        return grid;

        void Scatter(int tile, int count)
        {
            for (int i = 0, guard = 0; i < count && guard < count * 50; guard++)
            {
                int x = rng.Next(1, r.Width - 1), y = rng.Next(1, r.Height - 1);
                if (grid[x, y] != Tiles.Floor) continue;
                grid[x, y] = tile; i++;
            }
        }
    }
}
