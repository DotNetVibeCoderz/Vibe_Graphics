using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.RL;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Reinforcement learning, live: a PPO agent (RLNet, through Blitz.Net.RL) learns to collect coins and avoid spikes
/// in eight headless arenas while six showcase arenas play its current policy at watchable speed. The curve on the
/// right is reward per episode; T speeds training up, P swaps in a policy trained offline and embedded in the
/// samples (an RLNet checkpoint), B sends playtesting bots through the arena and draws their coverage heatmap.
/// </summary>
public sealed class RlAgentsDemo : DemoGame
{
    private const int Arenas = 6, Cell = 16, ArenaPx = CoinArena.N * Cell;
    private const float DecisionSeconds = 0.13f;
    private const int ChartW = 196, ChartH = 96;
    private static readonly Vector2 ChartPos = new(434, 66);

    private static readonly Color Ink = Color.FromHex("#16132E"), Panel = Color.FromHex("#221E44"), PanelHi = Color.FromHex("#2C2757"),
        Line = Color.FromHex("#3A3468"), Amber = Color.FromHex("#FFC400"), Cyan = Color.FromHex("#5EE6D0"),
        Text = Color.FromHex("#ECEAF7"), Muted = Color.FromHex("#9C97C4"), Coral = Color.FromHex("#FF6B81");

    private RlTrainingSession _session = null!;
    private RlPolicy? _pretrained;
    private int _seed = 1;
    private bool _turbo, _paused, _usePretrained;
    private double _stepsPerSecond;
    private long _lastSteps;
    private float _rateTimer;

    private readonly Showcase[] _show = new Showcase[Arenas];
    private readonly float[] _obs = new float[CoinArena.Obs];
    private readonly float[] _chartRaw = new float[ChartW], _chartAvg = new float[ChartW];
    private int _chartPoints = -1, _chartEpisodes = -1;
    private PlaytestReport? _playtest;
    private Texture2D? _heatmap;
    private TextureRegion[] _coin = null!, _slime = null!;
    private int _hudTick;

    public RlAgentsDemo() : base("RL Agents") { }

    /// <summary>One showcase arena: an environment, smooth movement between cells and a few effects.</summary>
    private sealed class Showcase
    {
        public readonly CoinArena Arena = new();
        public Vector2 From, To;
        public float Timer, Return, LastReturn = float.NaN, DeathTimer, CoinFlash;
        public int Steps, Episode, Facing = 1;
        public Vector2 FlashAt;
    }

    protected override void Initialize()
    {
        _coin = SampleArt.Coin();
        _slime = SampleArt.Slime(Cyan);
        try { _pretrained = RlArenaPretrained.Load(); } catch (Exception) { _pretrained = null; }
        StartTraining();
        for (int i = 0; i < Arenas; i++)
        {
            _show[i] = new Showcase { Episode = i };
            ResetShowcase(_show[i]);
        }
    }

    private void StartTraining()
    {
        _session = new RlTrainingSession(() => new CoinArena(), CoinArena.Spec, new RlTrainingOptions
        {
            Copies = 8, Seed = _seed, MaxSteps = 160_000, WindowSize = 40, Environment = CoinArena.EnvironmentOptions,
        });
        _lastSteps = 0; _chartEpisodes = -1; _playtest = null; _heatmap = null;
    }

    private RlPolicy CurrentPolicy => _usePretrained && _pretrained != null ? _pretrained : _session.Policy;

    private void ResetShowcase(Showcase s)
    {
        s.Arena.Reset(10_000 + s.Episode * 31 + _seed * 7);
        s.From = s.To = new Vector2(s.Arena.X, s.Arena.Y);
        s.Timer = 0; s.Return = 0; s.Steps = 0; s.DeathTimer = 0;
    }

    protected override void Update(in GameTime time)
    {
        if (Input.IsPressed(Keys.T)) _turbo = !_turbo;
        if (Input.IsPressed(Keys.Space)) _paused = !_paused;
        if (Input.IsPressed(Keys.P) && _pretrained != null) _usePretrained = !_usePretrained;
        if (Input.IsPressed(Keys.R)) { _seed++; StartTraining(); foreach (var s in _show) ResetShowcase(s); }
        if (Input.IsPressed(Keys.B)) RunPlaytest();

        // Training: a fixed slice per frame at 1x (slow enough to watch), a time budget in turbo.
        if (!_paused && !(_usePretrained && _pretrained != null))
        {
            if (_turbo) _session.StepFor(TimeSpan.FromMilliseconds(9), maxTransitions: 4096);
            else _session.Step(48);
        }
        _rateTimer += time.Delta;
        if (_rateTimer >= 0.5f)
        {
            _stepsPerSecond = (_session.TotalSteps - _lastSteps) / _rateTimer;
            _lastSteps = _session.TotalSteps; _rateTimer = 0;
        }

        foreach (var s in _show) StepShowcase(s, time.Delta);
        UpdateChart();

        if (_hudTick++ % 6 == 0)
        {
            HudLines.Clear();
            HudLines.Add(_usePretrained && _pretrained != null
                ? "PRETRAINED policy (embedded .rlnet)   T P B R Space"
                : $"LEARNING  PPO x8 arenas  {(_paused ? "PAUSED" : _turbo ? "TURBO" : "1x")}   T P B R Space");
        }
    }

    private void StepShowcase(Showcase s, float dt)
    {
        s.CoinFlash = MathF.Max(0, s.CoinFlash - dt);
        if (s.DeathTimer > 0)
        {
            s.DeathTimer -= dt;
            if (s.DeathTimer <= 0) { s.Episode += Arenas; ResetShowcase(s); }
            return;
        }
        s.Timer += dt;
        if (s.Timer < DecisionSeconds) return;
        s.Timer -= DecisionSeconds;

        var a = s.Arena;
        a.BuildObservation(_obs);
        int action = CurrentPolicy.Act(_obs); // deterministic: the policy's best guess, no exploration
        if (action == 1) s.Facing = 1; else if (action == 3) s.Facing = -1;
        int coins = a.Coins;
        a.ApplyAction(action);
        a.Advance(DecisionSeconds);
        s.Return += a.CollectReward();
        s.Steps++;
        s.From = s.To; s.To = new Vector2(a.X, a.Y);
        if (a.Coins > coins) { s.CoinFlash = 0.35f; s.FlashAt = s.To; }
        if (a.Dead || s.Steps >= CoinArena.EnvironmentOptions.MaxEpisodeSteps)
        {
            s.LastReturn = s.Return;
            s.DeathTimer = a.Dead ? 0.6f : 0.25f;
        }
    }

    private void RunPlaytest()
    {
        _playtest = PlaytestBot.Run(() => new CoinArena(), CurrentPolicy, new PlaytestOptions
        {
            Episodes = 30, Seed = 500, Bounds = new Rect(0, 0, CoinArena.N, CoinArena.N), CellSize = 1,
            StuckRadius = 1.1f, StuckDecisions = 12, Environment = CoinArena.EnvironmentOptions,
        });
        _heatmap = _playtest.RenderHeatmap(6);
    }

    /// <summary>Downsamples every episode's return to one value per chart column, plus a trailing average.</summary>
    private void UpdateChart()
    {
        var returns = _session.EpisodeReturns;
        int n = returns.Count;
        if (n == _chartEpisodes) return;
        _chartEpisodes = n;
        _chartPoints = Math.Min(n, ChartW);
        const int window = 30;
        for (int c = 0; c < _chartPoints; c++)
        {
            int i = n <= ChartW ? c : (int)((long)c * (n - 1) / (ChartW - 1));
            _chartRaw[c] = returns[i];
            float sum = 0; int k = 0;
            for (int j = Math.Max(0, i - window + 1); j <= i; j++) { sum += returns[j]; k++; }
            _chartAvg[c] = sum / k;
        }
    }

    // ------------------------------------------------------------------ draw

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Ink);
        var b = Batch;
        var font = BitmapFont.Default;
        b.Begin(Framebuffer);
        for (int i = 0; i < Arenas; i++)
            DrawArena(b, font, _show[i], new Vector2(12 + i % 3 * (ArenaPx + 10), 52 + i / 3 * (ArenaPx + 24)), (float)time.Total);
        DrawPanel(b, font);
        b.End();
        DrawHud();
    }

    private void DrawArena(SpriteBatch b, BitmapFont font, Showcase s, Vector2 o, float t)
    {
        var a = s.Arena;
        b.FillRect(new Rect(o.X - 3, o.Y - 3, ArenaPx + 6, ArenaPx + 6), Line);
        for (int y = 0; y < CoinArena.N; y++)
        for (int x = 0; x < CoinArena.N; x++)
            b.FillRect(new Rect(o.X + x * Cell, o.Y + y * Cell, Cell, Cell), (x + y) % 2 == 0 ? Panel : PanelHi);

        foreach (var (hx, hy) in a.Spikes)
        {
            var p = o + new Vector2(hx * Cell, hy * Cell);
            b.FillTriangle(p + new Vector2(2, 14), p + new Vector2(5, 4), p + new Vector2(8, 14), Coral);
            b.FillTriangle(p + new Vector2(8, 14), p + new Vector2(11, 3), p + new Vector2(14, 14), Coral);
            b.FillRect(new Rect(p.X + 1, p.Y + 13, 14, 2), new Color(120, 40, 60));
        }

        var coinFrame = _coin[(int)(t * 10) % _coin.Length];
        b.Draw(coinFrame, o + new Vector2(a.CoinX * Cell + 2, a.CoinY * Cell + 2), Color.White, 0, Vector2.Zero, new Vector2(0.75f), SpriteEffects.None);
        if (s.CoinFlash > 0)
        {
            float k = s.CoinFlash / 0.35f;
            b.DrawCircle(o + s.FlashAt * Cell + new Vector2(Cell / 2f), (1 - k) * 14 + 4, Amber.WithAlpha(k), 1.5f);
        }

        float lerp = Math.Clamp(s.Timer / DecisionSeconds, 0, 1);
        var pos = Vector2.Lerp(s.From, s.To, s.DeathTimer > 0 ? 1 : lerp * lerp * (3 - 2 * lerp));
        var frame = _slime[(int)(t * 8) % _slime.Length];
        var tint = s.DeathTimer > 0 && a.Dead ? Coral : Color.White;
        b.Draw(frame, o + pos * Cell + new Vector2(Cell / 2f, Cell - 1), tint, 0, new Vector2(12, 18), new Vector2(0.62f),
            s.Facing < 0 ? SpriteEffects.FlipHorizontally : SpriteEffects.None);

        // caption: coins this episode and the last episode's return
        string last = float.IsNaN(s.LastReturn) ? "--" : s.LastReturn.ToString("0.0");
        b.DrawString(font, $"{a.Coins} coins", o + new Vector2(0, ArenaPx + 5), Text);
        b.DrawString(font, last, o + new Vector2(ArenaPx - font.MeasureString(last).X, ArenaPx + 5), Muted);
    }

    private void DrawPanel(SpriteBatch b, BitmapFont font)
    {
        float x = ChartPos.X, y = ChartPos.Y;
        b.DrawString(font, "REWARD PER EPISODE", new Vector2(x, y - 16), Amber);
        b.FillRect(new Rect(x - 2, y - 2, ChartW + 4, ChartH + 4), Line);
        b.FillRect(new Rect(x, y, ChartW, ChartH), Panel);

        const float min = -2f, max = 22f;
        float Y(float v) => y + ChartH - (Math.Clamp(v, min, max) - min) / (max - min) * ChartH;
        foreach (var g in new[] { 0f, 10f, 20f })
        {
            b.FillRect(new Rect(x, Y(g), ChartW, 1), PanelHi);
            b.DrawString(font, g.ToString("0"), new Vector2(x + 2, Y(g) - 11), Muted.WithAlpha(0.6f));
        }
        for (int c = 0; c < _chartPoints; c++)
            b.FillRect(new Rect(x + c, Y(_chartRaw[c]), 1, 1), Cyan.WithAlpha(0.45f));
        for (int c = 1; c < _chartPoints; c++)
            b.DrawLine(new Vector2(x + c - 1, Y(_chartAvg[c - 1])), new Vector2(x + c, Y(_chartAvg[c])), Amber, 2f);
        if (_chartPoints == 0) b.DrawString(font, "waiting for the first episode", new Vector2(x + 8, y + ChartH / 2f - 4), Muted);

        float sy = y + ChartH + 8;
        string avg = float.IsNaN(_session.AverageReturn) ? "--" : _session.AverageReturn.ToString("0.00");
        string best = float.IsNaN(_session.BestAverageReturn) ? "--" : _session.BestAverageReturn.ToString("0.00");
        Stat(b, font, "episodes", _session.Episodes.ToString("N0"), sy);
        Stat(b, font, "steps", (_session.TotalSteps / 1000.0).ToString("0.0") + "k", sy + 13);
        Stat(b, font, "avg return", avg, sy + 26, Amber);
        Stat(b, font, "best avg", best, sy + 39);
        Stat(b, font, "speed", (_stepsPerSecond / 1000).ToString("0.0") + "k/s", sy + 52);

        float py = sy + 72;
        b.DrawString(font, "PLAYTEST BOTS", new Vector2(x, py), Amber);
        if (_playtest == null || _heatmap == null)
            b.DrawString(font, "press B to send 30 bots", new Vector2(x, py + 14), Muted);
        else
        {
            b.Draw(_heatmap, new Vector2(x, py + 14), Color.White);
            float tx = x + _heatmap.Width + 8;
            b.DrawString(font, $"{_playtest.Completed}/{_playtest.Episodes} done", new Vector2(tx, py + 14), Text);
            b.DrawString(font, $"cover {_playtest.Coverage:P0}", new Vector2(tx, py + 27), Muted);
            b.DrawString(font, $"stuck {_playtest.StuckPoints.Count}", new Vector2(tx, py + 40), _playtest.StuckPoints.Count > 0 ? Coral : Muted);
        }
    }

    private static void Stat(SpriteBatch b, BitmapFont font, string label, string value, float y, Color? valueColor = null)
    {
        b.DrawString(font, label, new Vector2(ChartPos.X, y), Muted);
        b.DrawString(font, value, new Vector2(ChartPos.X + ChartW - font.MeasureString(value).X, y), valueColor ?? Text);
    }
}

/// <summary>
/// The arena the agents learn in, as an <see cref="IBlitzEnvironment"/>: an 8×8 grid, one coin at a time and three
/// spikes. Observations are relative (coin and nearest-spike offsets, blocked directions, own position), so the
/// same policy works in any layout. +1 per coin, -1 and the episode ends on a spike, a small step cost and a
/// shaping bonus for moving towards the coin. It also implements <see cref="IPlaytestProbe"/> (level complete = 10 coins).
/// </summary>
public sealed class CoinArena : IBlitzEnvironment, IPlaytestProbe
{
    public const int N = 8, Obs = 10, Hazards = 3;

    /// <summary>The network the demo trains and the embedded checkpoint uses.</summary>
    public static readonly PolicySpec Spec = new(Obs, 4) { HiddenSizes = [24, 24], LearningRate = 1e-3f, RolloutLength = 1024, MinibatchSize = 128, Epochs = 4 };
    public static readonly BlitzEnvironmentOptions EnvironmentOptions = new() { MaxEpisodeSteps = 100 };

    public int X, Y, CoinX, CoinY, Coins;
    public bool Dead;
    public readonly (int X, int Y)[] Spikes = new (int, int)[Hazards];
    private int _pending = -1;
    private float _reward;
    private FastRandom _rng;

    public string Name => "CoinArena";
    public int ObservationSize => Obs;
    public int ActionCount => 4;
    public IReadOnlyList<string>? ActionLabels => ["Up", "Right", "Down", "Left"];
    public bool IsTerminal => Dead;
    public Vector2 AgentPosition => new(X + 0.5f, Y + 0.5f);
    public bool LevelCompleted => Coins >= 10;

    private bool Hazard(int x, int y) { foreach (var s in Spikes) if (s.X == x && s.Y == y) return true; return false; }
    private static bool Inside(int x, int y) => x >= 0 && y >= 0 && x < N && y < N;

    public void Reset(int seed)
    {
        _rng = new FastRandom((ulong)seed * 2654435761UL + 7);
        X = _rng.Next(N); Y = _rng.Next(N); Coins = 0; Dead = false; _reward = 0; _pending = -1;
        for (int i = 0; i < Hazards; i++)
        {
            int hx, hy;
            do { hx = _rng.Next(N); hy = _rng.Next(N); } while ((hx == X && hy == Y) || Hazard(hx, hy));
            Spikes[i] = (hx, hy);
        }
        SpawnCoin();
    }

    private void SpawnCoin()
    {
        do { CoinX = _rng.Next(N); CoinY = _rng.Next(N); } while ((CoinX == X && CoinY == Y) || Hazard(CoinX, CoinY));
    }

    public void BuildObservation(Span<float> o)
    {
        const float k = 1f / (N - 1);
        o[0] = (CoinX - X) * k; o[1] = (CoinY - Y) * k;
        o[2] = Blocked(X, Y - 1); o[3] = Blocked(X + 1, Y); o[4] = Blocked(X, Y + 1); o[5] = Blocked(X - 1, Y);
        int best = int.MaxValue; float hx = 0, hy = 0;
        foreach (var s in Spikes)
        {
            int d = Math.Abs(s.X - X) + Math.Abs(s.Y - Y);
            if (d < best) { best = d; hx = (s.X - X) * k; hy = (s.Y - Y) * k; }
        }
        o[6] = hx; o[7] = hy;
        o[8] = X * k * 2 - 1; o[9] = Y * k * 2 - 1;
    }

    private float Blocked(int x, int y) => Inside(x, y) && !Hazard(x, y) ? 0f : 1f;

    public void ApplyAction(int action) => _pending = action;

    public void Advance(float deltaSeconds)
    {
        if (_pending < 0) return;
        int dx = _pending == 1 ? 1 : _pending == 3 ? -1 : 0, dy = _pending == 2 ? 1 : _pending == 0 ? -1 : 0;
        _pending = -1;
        int before = Math.Abs(CoinX - X) + Math.Abs(CoinY - Y);
        _reward -= 0.01f;
        if (!Inside(X + dx, Y + dy)) { _reward -= 0.05f; return; } // bumped the wall
        X += dx; Y += dy;
        if (Hazard(X, Y)) { _reward -= 1f; Dead = true; return; }
        if (X == CoinX && Y == CoinY) { _reward += 1f; Coins++; SpawnCoin(); return; }
        _reward += Math.Abs(CoinX - X) + Math.Abs(CoinY - Y) < before ? 0.03f : -0.03f;
    }

    public float CollectReward() { float r = _reward; _reward = 0; return r; }
}
