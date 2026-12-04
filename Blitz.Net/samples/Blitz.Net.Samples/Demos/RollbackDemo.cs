using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Networking;
using Blitz.Net.Samples.Shared;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// GGPO-style rollback netcode, visualised. Two peers run the same deterministic air-hockey duel in one process and
/// talk through a <see cref="LoopbackNetwork"/> with adjustable latency, jitter and loss. Each side predicts the other
/// player's input, and when the real input arrives late and differs, it rolls back and resimulates. Left is peer A's
/// view (you, WASD), right is peer B's view (an AI player). Pure managed code, so it runs in the browser too.
/// </summary>
public sealed class RollbackDemo : DemoGame
{
    // ------------------------------------------------------------------ the deterministic game

    /// <summary>One player's input for one frame: a button bitmask (no floats, no padding: compared bytewise).</summary>
    public struct DuelInput
    {
        public byte Buttons;
        public const byte Up = 1, Down = 2, Left = 4, Right = 8;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Body { public int X, Y, VX, VY; }

    /// <summary>The whole simulation state: one blittable struct, so save/load is a single copy.</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct DuelState
    {
        public FastRandom Rng;
        public int Frame, Score1, Score2, Serve, ServeDir;
        public Body P1, P2, Puck;
    }

    // Fixed point: 1 pixel = 256 units. Integer math keeps every peer bit-identical.
    private const int FP = 256;
    private const int ArenaW = 288 * FP, ArenaH = 160 * FP;
    private const int PaddleR = 13 * FP, PuckR = 7 * FP;
    private const int GoalTop = 52 * FP, GoalBottom = 108 * FP;
    private const int PaddleAccel = 150, MaxPuckSpeed = 7 * FP;

    private sealed class DuelGame : IRollbackGame<DuelInput>
    {
        public DuelState S;
        // Checksum of the state after each simulated frame (overwritten when a rollback resimulates it).
        public readonly ulong[] History = new ulong[256];
        public readonly int[] HistoryFrame = new int[256];

        public DuelGame()
        {
            S.Rng = new FastRandom(2026);
            S.P1 = new Body { X = 40 * FP, Y = ArenaH / 2 };
            S.P2 = new Body { X = ArenaW - 40 * FP, Y = ArenaH / 2 };
            S.Puck = new Body { X = ArenaW / 2, Y = ArenaH / 2 };
            S.Serve = 60;
            S.ServeDir = 1;
            Array.Fill(HistoryFrame, -1);
        }

        public void SaveState(StateBuffer state) => state.Write(in S);
        public void LoadState(StateBuffer state) => S = state.Read<DuelState>();

        public ulong Checksum() => StateBuffer.Fnv1a(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref S, 1)));

        public void AdvanceFrame(ReadOnlySpan<DuelInput> inputs)
        {
            int frame = S.Frame;
            MovePaddle(ref S.P1, inputs[0].Buttons, PaddleR, ArenaW / 2 - PaddleR);
            MovePaddle(ref S.P2, inputs[1].Buttons, ArenaW / 2 + PaddleR, ArenaW - PaddleR);

            if (S.Serve > 0)
            {
                if (--S.Serve == 0)
                {
                    // Serve towards the player who conceded, with a random angle from the in-state RNG.
                    S.Puck.VX = S.ServeDir * (3 * FP + S.Rng.Next(0, FP));
                    S.Puck.VY = S.Rng.Next(-2 * FP, 2 * FP);
                }
            }
            else MovePuck();

            Collide(in S.P1);
            Collide(in S.P2);
            S.Frame++;
            History[frame & 255] = Checksum();
            HistoryFrame[frame & 255] = frame;
        }

        private static void MovePaddle(ref Body b, byte buttons, int minX, int maxX)
        {
            int ax = ((buttons & DuelInput.Right) != 0 ? 1 : 0) - ((buttons & DuelInput.Left) != 0 ? 1 : 0);
            int ay = ((buttons & DuelInput.Down) != 0 ? 1 : 0) - ((buttons & DuelInput.Up) != 0 ? 1 : 0);
            b.VX = (b.VX + ax * PaddleAccel) * 220 / 256;
            b.VY = (b.VY + ay * PaddleAccel) * 220 / 256;
            b.X = Math.Clamp(b.X + b.VX, minX, maxX);
            b.Y = Math.Clamp(b.Y + b.VY, PaddleR, ArenaH - PaddleR);
        }

        private void MovePuck()
        {
            ref var p = ref S.Puck;
            p.VX = p.VX * 254 / 256;
            p.VY = p.VY * 254 / 256;
            p.X += p.VX;
            p.Y += p.VY;
            if (p.Y < PuckR) { p.Y = PuckR; p.VY = -p.VY; }
            if (p.Y > ArenaH - PuckR) { p.Y = ArenaH - PuckR; p.VY = -p.VY; }
            bool inMouth = p.Y > GoalTop + PuckR / 2 && p.Y < GoalBottom - PuckR / 2;
            if (p.X < PuckR && !inMouth) { p.X = PuckR; p.VX = -p.VX; }
            if (p.X > ArenaW - PuckR && !inMouth) { p.X = ArenaW - PuckR; p.VX = -p.VX; }
            if (p.X < -PuckR) Goal(scorer: 2);
            else if (p.X > ArenaW + PuckR) Goal(scorer: 1);
        }

        private void Goal(int scorer)
        {
            if (scorer == 1) S.Score1++; else S.Score2++;
            S.Puck = new Body { X = ArenaW / 2, Y = ArenaH / 2 };
            S.Serve = 50;
            S.ServeDir = scorer == 1 ? 1 : -1;
        }

        private void Collide(in Body pad)
        {
            ref var p = ref S.Puck;
            long dx = p.X - pad.X, dy = p.Y - pad.Y;
            const long reach = PaddleR + PuckR;
            long d2 = dx * dx + dy * dy;
            if (d2 >= reach * reach || d2 == 0) return;
            long d = ISqrt(d2);
            int nx = (int)(dx * FP / d), ny = (int)(dy * FP / d); // unit normal, fixed point
            p.X = pad.X + (int)(nx * reach / FP);
            p.Y = pad.Y + (int)(ny * reach / FP);
            int vn = ((p.VX - pad.VX) * nx + (p.VY - pad.VY) * ny) / FP;
            if (vn < 0)
            {
                int j = -vn * 17 / 10;    // restitution 0.7
                p.VX += j * nx / FP;
                p.VY += j * ny / FP;
            }
            long s2 = (long)p.VX * p.VX + (long)p.VY * p.VY;
            if (s2 > (long)MaxPuckSpeed * MaxPuckSpeed)
            {
                long s = ISqrt(s2);
                p.VX = (int)(p.VX * MaxPuckSpeed / s);
                p.VY = (int)(p.VY * MaxPuckSpeed / s);
            }
        }

        /// <summary>Integer square root (exact floor), so collision normals are identical on every machine.</summary>
        private static long ISqrt(long v)
        {
            long r = (long)Math.Sqrt(v);
            while (r * r > v) r--;
            while ((r + 1) * (r + 1) <= v) r++;
            return Math.Max(r, 1);
        }
    }

    /// <summary>Simple AI: attack the puck when it is in our half, otherwise guard the goal. Reads only game state.</summary>
    private static DuelInput Ai(in DuelState s, int player, int sloppiness)
    {
        var me = player == 0 ? s.P1 : s.P2;
        int side = player == 0 ? -1 : 1;
        bool mine = player == 0 ? s.Puck.X < ArenaW / 2 : s.Puck.X > ArenaW / 2;
        int tx, ty;
        if (mine && s.Serve == 0)
        {
            tx = s.Puck.X + side * 12 * FP;  // get behind the puck, then push through it
            ty = s.Puck.Y;
        }
        else
        {
            tx = player == 0 ? 34 * FP : ArenaW - 34 * FP;
            ty = Math.Clamp(s.Puck.Y, GoalTop, GoalBottom);
        }
        int dead = (3 + sloppiness) * FP;
        byte b = 0;
        if (tx - me.X > dead) b |= DuelInput.Right;
        if (me.X - tx > dead) b |= DuelInput.Left;
        if (ty - me.Y > dead) b |= DuelInput.Down;
        if (me.Y - ty > dead) b |= DuelInput.Up;
        return new DuelInput { Buttons = b };
    }

    // ------------------------------------------------------------------ peers

    private sealed class Peer
    {
        public readonly DuelGame Game = new();
        public RollbackSession<DuelInput> Session = null!;
        public LoopbackTransport Transport = null!;
        public readonly float[] ResimFlash = new float[128];
        public readonly int[] WindowRollbacks = new int[60];
        public readonly int[] WindowMax = new int[60];
        public int RollbacksPerSecond, MaxRollbackWindow, LastRollbackLength, Desyncs;
        public float Flash;
        public readonly Vector2[] Trail = new Vector2[10];
        public int TrailHead;
    }

    private static readonly (string Name, double Latency, double Jitter, float Loss)[] Presets =
    [
        ("LAN", 0.002, 0.001, 0f),
        ("BROADBAND", 0.025, 0.008, 0.01f),
        ("WI-FI", 0.050, 0.025, 0.04f),
        ("MOBILE 4G", 0.080, 0.040, 0.06f),
        ("AWFUL", 0.120, 0.060, 0.15f),
    ];

    private static readonly Color PeerAColor = new(84, 150, 255);
    private static readonly Color PeerBColor = new(240, 76, 96);
    private static readonly Color PanelFill = new(15, 17, 29, 235);
    private static readonly Color PanelEdge = new(44, 48, 72);
    private static readonly Color Dim = new(120, 126, 156);
    private static readonly Color Ink = new(226, 230, 245);
    private static readonly Color Confirmed = new(60, 200, 120);
    private static readonly Color Predicted = new(255, 196, 0);
    private static readonly Color Resim = new(255, 70, 90);

    private const int InputDelay = 2;
    private const int TimelineFrames = 50;

    private LoopbackNetwork _net = null!;
    private readonly Peer[] _peers = [new(), new()];
    private int _preset = 2;
    private double _latency, _jitter;
    private float _loss;
    private long _tick;
    private int _idleTicks = 1000;
    private bool _autopilot = true;
    private int _syncFrame = -1;
    private bool _syncOk = true;
    private int _mismatches;
    private readonly char[] _text = new char[96];
    private int _len;

    public RollbackDemo() : base("Rollback Netcode") { }

    protected override void Initialize()
    {
        ApplyPreset(_preset);
        StartMatch();
    }

    private void ApplyPreset(int i)
    {
        _preset = i;
        (_, _latency, _jitter, _loss) = Presets[i];
    }

    private void UpdateConditions()
    {
        if (_net != null) _net.Conditions = new LoopbackConditions(_latency, _jitter, _loss);
    }

    private void StartMatch()
    {
        _net = new LoopbackNetwork(new LoopbackConditions(_latency, _jitter, _loss), seed: 7);
        _peers[0] = new Peer();
        _peers[1] = new Peer();
        for (int i = 0; i < 2; i++)
        {
            var p = _peers[i];
            p.Transport = _net.CreateEndpoint();
        }
        for (int i = 0; i < 2; i++)
        {
            var p = _peers[i];
            p.Session = new RollbackSession<DuelInput>(p.Game, p.Transport, new RollbackOptions
            {
                PlayerCount = 2, LocalPlayer = i, InputDelay = InputDelay, MaxPredictionFrames = 12, ChecksumInterval = 30,
                PeerTimeoutTicks = 0,
            });
            p.Session.AddRemotePlayer(1 - i, _peers[1 - i].Transport.LocalAddress);
            p.Session.RolledBack += r => OnRollback(p, r);
            p.Session.DesyncDetected += _ => p.Desyncs++;
        }
        _tick = 0;
        _syncFrame = -1;
        _syncOk = true;
        _mismatches = 0;
    }

    private void OnRollback(Peer p, RollbackInfo r)
    {
        int slot = (int)(_tick % 60);
        p.WindowRollbacks[slot]++;
        p.WindowMax[slot] = Math.Max(p.WindowMax[slot], r.ResimulatedFrames);
        p.LastRollbackLength = r.ResimulatedFrames;
        p.Flash = 1f;
        for (int f = r.FromFrame; f < r.ToFrame; f++) p.ResimFlash[f & 127] = 1f;
    }

    protected override void FixedUpdate(in GameTime time)
    {
        _tick++;
        _net.Advance(time.Delta);

        // Player 1 (peer A): WASD, or an autopilot after a few idle seconds so the gallery never sits still.
        byte keys = 0;
        if (Input.IsDown(Keys.W)) keys |= DuelInput.Up;
        if (Input.IsDown(Keys.S)) keys |= DuelInput.Down;
        if (Input.IsDown(Keys.A)) keys |= DuelInput.Left;
        if (Input.IsDown(Keys.D)) keys |= DuelInput.Right;
        _idleTicks = keys != 0 ? 0 : _idleTicks + 1;
        _autopilot = _idleTicks > 180;
        var inputA = _autopilot ? Ai(in _peers[0].Game.S, 0, 3) : new DuelInput { Buttons = keys };
        var inputB = Ai(in _peers[1].Game.S, 1, 0);

        Step(_peers[0], inputA);
        Step(_peers[1], inputB);

        foreach (var p in _peers)
        {
            // Sliding one-second window of rollback stats.
            int slot = (int)((_tick + 1) % 60);
            int sum = 0, max = 0;
            for (int i = 0; i < 60; i++) { sum += p.WindowRollbacks[i]; max = Math.Max(max, p.WindowMax[i]); }
            p.RollbacksPerSecond = sum;
            p.MaxRollbackWindow = max;
            p.WindowRollbacks[slot] = 0;
            p.WindowMax[slot] = 0;

            var g = p.Game.S.Puck;
            p.Trail[p.TrailHead] = new Vector2(g.X / (float)FP, g.Y / (float)FP);
            p.TrailHead = (p.TrailHead + 1) % p.Trail.Length;
        }
        CompareChecksums();
    }

    private void Step(Peer p, DuelInput input)
    {
        var s = p.Session;
        // Time sync: the peer that runs ahead idles now and then so neither side has to roll back much more.
        if (s.RecommendedWaitFrames > 0 && _tick % 4 == 0)
        {
            s.Poll();
            s.SendKeepAlive();
        }
        else s.Tick(input);
    }

    /// <summary>Compares both peers' checksums for the newest frame that is final (confirmed) on both sides.</summary>
    private void CompareChecksums()
    {
        var a = _peers[0]; var b = _peers[1];
        int f = Math.Min(Math.Min(a.Session.ConfirmedFrame, b.Session.ConfirmedFrame),
                         Math.Min(a.Session.CurrentFrame, b.Session.CurrentFrame) - 1);
        if (f < 0 || f <= _syncFrame) return;
        int slot = f & 255;
        if (a.Game.HistoryFrame[slot] != f || b.Game.HistoryFrame[slot] != f) return;
        _syncFrame = f;
        _syncOk = a.Game.History[slot] == b.Game.History[slot];
        if (!_syncOk) _mismatches++;
    }

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        bool changed = false;
        if (Input.IsPressed(Keys.P)) { ApplyPreset((_preset + 1) % Presets.Length); changed = true; }
        if (Input.IsPressed(Keys.D1)) { _latency = Math.Max(0, _latency - 0.01); changed = true; _preset = -1; }
        if (Input.IsPressed(Keys.D2)) { _latency = Math.Min(0.2, _latency + 0.01); changed = true; _preset = -1; }
        if (Input.IsPressed(Keys.D3)) { _jitter = Math.Max(0, _jitter - 0.005); changed = true; _preset = -1; }
        if (Input.IsPressed(Keys.D4)) { _jitter = Math.Min(0.1, _jitter + 0.005); changed = true; _preset = -1; }
        if (Input.IsPressed(Keys.D5)) { _loss = MathF.Max(0, _loss - 0.01f); changed = true; _preset = -1; }
        if (Input.IsPressed(Keys.D6)) { _loss = MathF.Min(0.5f, _loss + 0.01f); changed = true; _preset = -1; }
        if (changed) UpdateConditions();
        if (Input.IsPressed(Keys.R)) StartMatch();

        foreach (var p in _peers)
        {
            p.Flash = MathF.Max(0, p.Flash - dt * 2.5f);
            for (int i = 0; i < p.ResimFlash.Length; i++) p.ResimFlash[i] = MathF.Max(0, p.ResimFlash[i] - dt * 1.5f);
        }
    }

    // ------------------------------------------------------------------ drawing

    protected override void Draw(in GameTime time)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        for (int i = 0; i < 18; i++)
            b.FillRect(new Rect(0, i * 20, Width, 20), Color.Lerp(new Color(13, 14, 26), new Color(18, 16, 32), i / 17f));
        for (int x = 0; x < Width; x += 32) b.FillRect(new Rect(x, 0, 1, Height), new Color(255, 255, 255, 6));
        for (int y = 0; y < Height; y += 32) b.FillRect(new Rect(0, y, Width, 1), new Color(255, 255, 255, 6));

        // Preset chip (top right).
        var chip = new Rect(400, 8, 232, 22);
        b.FillRect(chip, new Color(22, 24, 40));
        b.DrawRect(chip, PanelEdge);
        b.DrawString("NETWORK:", new Vector2(chip.X + 8, chip.Y + 3), Dim);
        var name = _preset >= 0 ? Presets[_preset].Name : "CUSTOM";
        b.DrawString(name, new Vector2(chip.X + 80, chip.Y + 3), Color.Blitz);
        b.DrawString("[P]", new Vector2(chip.Right - 30, chip.Y + 3), Dim);

        DrawPeer(b, 0, new Rect(8, 36, 308, 222), (float)time.Total);
        DrawPeer(b, 1, new Rect(324, 36, 308, 222), (float)time.Total);
        DrawNetworkPanel(b, new Rect(8, 264, 624, 72));

        b.FillRect(new Rect(0, 340, Width, 20), new Color(8, 9, 16, 230));
        b.FillRect(new Rect(0, 340, Width, 1), PanelEdge);
        b.DrawString("WASD: move   P: preset   1/2: latency   3/4: jitter   5/6: loss   R: reset", new Vector2(12, 341), Dim);
        b.End();

        HudLines.Clear();
        DrawHud();
    }

    private void DrawPeer(SpriteBatch b, int index, Rect r, float time)
    {
        var p = _peers[index];
        var s = p.Session;
        var color = index == 0 ? PeerAColor : PeerBColor;
        b.FillRect(r, PanelFill);
        b.DrawRect(r, Color.Lerp(PanelEdge, Resim, p.Flash * 0.9f), 1f + p.Flash * 1.5f);
        b.FillRect(new Rect(r.X, r.Y, 3, 17), color);
        b.DrawString(index == 0 ? "PEER A" : "PEER B", new Vector2(r.X + 8, r.Y + 2), color);
        var who = index == 0 ? (_autopilot ? "auto (press WASD)" : "you, WASD") : "AI player";
        b.DrawString(who, new Vector2(r.X + 64, r.Y + 2), Dim);
        var frameText = T("f ").T(s.CurrentFrame).Flush();
        b.DrawString(frameText, new Vector2(r.Right - 8 - frameText.Length * 8, r.Y + 2), Ink);

        // Arena.
        var g = p.Game.S;
        float ox = r.X + 10, oy = r.Y + 20;
        float aw = ArenaW / (float)FP, ah = ArenaH / (float)FP;
        b.FillRect(new Rect(ox, oy, aw, ah), new Color(19, 23, 40));
        b.DrawRect(new Rect(ox - 1, oy - 1, aw + 2, ah + 2), new Color(70, 76, 110));
        b.FillRect(new Rect(ox + aw / 2, oy, 1, ah), new Color(255, 255, 255, 30));
        b.DrawCircle(new Vector2(ox + aw / 2, oy + ah / 2), 22, new Color(255, 255, 255, 30));
        float gt = GoalTop / (float)FP, gb = GoalBottom / (float)FP;
        b.FillRect(new Rect(ox - 3, oy + gt, 3, gb - gt), PeerAColor);
        b.FillRect(new Rect(ox + aw, oy + gt, 3, gb - gt), PeerBColor);

        // Score.
        var score = T(g.Score1).T("  ").T(g.Score2).Flush();
        b.DrawString(score, new Vector2(ox + aw / 2 - score.Length * 8, oy + 4), new Color(255, 255, 255, 70), 2f);

        // Puck trail and puck.
        b.Blend = BlendMode.Additive;
        for (int i = 0; i < p.Trail.Length; i++)
        {
            var tp = p.Trail[(p.TrailHead - 1 - i + p.Trail.Length) % p.Trail.Length];
            if (tp == default) continue;
            float k = 1f - i / (float)p.Trail.Length;
            b.FillCircle(new Vector2(ox + tp.X, oy + tp.Y), 6f * k, new Color(255, 230, 150).WithAlpha((byte)(70 * k)));
        }
        b.Blend = BlendMode.Alpha;
        var puck = new Vector2(ox + g.Puck.X / (float)FP, oy + g.Puck.Y / (float)FP);
        b.FillCircle(puck, PuckR / (float)FP, new Color(250, 246, 230));

        // Paddles. The remote paddle is drawn with a pulsing amber ring while its input is still predicted.
        int remote = 1 - index;
        int predictedFrames = Math.Max(0, s.CurrentFrame - 1 - s.GetConfirmedFrame(remote));
        DrawPaddle(b, new Vector2(ox + g.P1.X / (float)FP, oy + g.P1.Y / (float)FP), PeerAColor, remote == 0 && predictedFrames > 0, time);
        DrawPaddle(b, new Vector2(ox + g.P2.X / (float)FP, oy + g.P2.Y / (float)FP), PeerBColor, remote == 1 && predictedFrames > 0, time);

        if (g.Serve > 0)
        {
            const string ready = "SERVE";
            b.DrawStringShadowed(BitmapFont.Default, ready, new Vector2(ox + aw / 2 - ready.Length * 4, oy + ah - 22), Color.Blitz);
        }
        if (p.Flash > 0.05f)
        {
            var rb = T("ROLLBACK ").T(p.LastRollbackLength).T("f").Flush();
            b.DrawStringShadowed(BitmapFont.Default, rb, new Vector2(ox + aw - 6 - rb.Length * 8, oy + ah - 20), Resim.WithAlpha(p.Flash));
        }

        // Stats row.
        float sy = oy + ah + 4;
        var stats = T("rb/s ").T(p.RollbacksPerSecond).T("  max ").T(p.MaxRollbackWindow).T("f  pred ").T(predictedFrames).T("f").Flush();
        b.DrawString(stats, new Vector2(r.X + 10, sy), Ink);

        // Timeline of the last frames: confirmed, predicted, and recently resimulated.
        float tx = r.X + 10, ty = sy + 21, cw = 288f / TimelineFrames;
        int last = s.CurrentFrame - 1, confirmed = s.ConfirmedFrame;
        for (int i = 0; i < TimelineFrames; i++)
        {
            int f = last - TimelineFrames + 1 + i;
            if (f < 0) continue;
            var c = f <= confirmed ? Confirmed * 0.8f : Predicted;
            float flash = p.ResimFlash[f & 127];
            if (flash > 0) c = Color.Lerp(c, Resim, flash);
            b.FillRect(new Rect(tx + i * cw, ty, cw - 1, 9), c.WithAlpha((byte)255));
        }
    }

    private static void DrawPaddle(SpriteBatch b, Vector2 at, Color color, bool predicted, float time)
    {
        b.Blend = BlendMode.Additive;
        b.FillCircle(at, 20, color.WithAlpha((byte)40));
        b.Blend = BlendMode.Alpha;
        b.FillCircle(at, PaddleR / (float)FP, color * 0.6f);
        b.FillCircle(at, PaddleR / (float)FP - 3, color);
        b.FillCircle(at, 4, new Color(255, 255, 255, 200));
        if (predicted)
        {
            float pulse = 0.5f + 0.5f * MathF.Sin(time * 14f);
            b.DrawCircle(at, PaddleR / (float)FP + 4 + pulse * 2, Predicted.WithAlpha((byte)(140 + pulse * 100)), 1.5f);
        }
    }

    private void DrawNetworkPanel(SpriteBatch b, Rect r)
    {
        b.FillRect(r, PanelFill);
        b.DrawRect(r, PanelEdge);
        b.FillRect(new Rect(r.X, r.Y, 3, 17), Color.Blitz);
        float x = r.X + 10, y = r.Y + 2;
        b.DrawString("LINK", new Vector2(x, y), Color.Blitz);
        b.DrawString(T("latency ").T((int)Math.Round(_latency * 1000)).T(" ms   jitter ").T((int)Math.Round(_jitter * 1000))
            .T(" ms   loss ").T((int)MathF.Round(_loss * 100)).T("%").Flush(), new Vector2(x + 48, y), Ink);

        // Expected round trip: two one-way latencies plus the average jitter on each leg.
        int ping = (int)Math.Round((_latency * 2 + _jitter) * 1000);
        b.DrawString(T("ping ~").T(ping).T(" ms   sent ").T((int)_net.PacketsSent).T("   lost ").T((int)_net.PacketsDropped)
            .T("   delay ").T(InputDelay).T("f").Flush(), new Vector2(x, y + 17), Ink);

        // Legend.
        float ly = y + 36;
        Legend(b, x, ly, Confirmed * 0.8f, "confirmed");
        Legend(b, x + 112, ly, Predicted, "predicted");
        Legend(b, x + 224, ly, Resim, "resimulated");

        // Checksum badge: a drawn tick or cross (the bitmap font is ASCII only).
        var badge = new Rect(r.Right - 158, r.Y + 6, 150, r.Height - 12);
        var ok = _syncOk && _mismatches == 0 && _peers[0].Desyncs == 0 && _peers[1].Desyncs == 0;
        var bc = ok ? Confirmed : Resim;
        b.FillRect(badge, bc.WithAlpha((byte)28));
        b.DrawRect(badge, bc * 0.8f);
        var c = new Vector2(badge.X + 22, badge.Y + badge.Height / 2);
        b.FillCircle(c, 13, bc);
        var dark = new Color(10, 12, 20);
        if (ok)
        {
            b.DrawLine(c + new Vector2(-6, 0), c + new Vector2(-2, 5), dark, 3f);
            b.DrawLine(c + new Vector2(-2, 5), c + new Vector2(7, -5), dark, 3f);
        }
        else
        {
            b.DrawLine(c + new Vector2(-5, -5), c + new Vector2(5, 5), dark, 3f);
            b.DrawLine(c + new Vector2(5, -5), c + new Vector2(-5, 5), dark, 3f);
        }
        b.DrawString(ok ? "IN SYNC" : "DESYNC", new Vector2(badge.X + 42, badge.Y + 6), bc);
        b.DrawString(T("checksum f").T(Math.Max(0, _syncFrame)).Flush(), new Vector2(badge.X + 42, badge.Y + 26), Dim);
    }

    private static void Legend(SpriteBatch b, float x, float y, Color c, string label)
    {
        b.FillRect(new Rect(x, y + 4, 9, 9), c.WithAlpha((byte)255));
        b.DrawString(label, new Vector2(x + 14, y), Dim);
    }

    // Allocation-free text: append into a reused buffer, then Flush() returns a span valid until the next append.
    private RollbackDemo T(string s) { s.AsSpan().CopyTo(_text.AsSpan(_len)); _len += s.Length; return this; }
    private RollbackDemo T(int v) { v.TryFormat(_text.AsSpan(_len), out int n, default, CultureInfo.InvariantCulture); _len += n; return this; }
    private ReadOnlySpan<char> Flush() { var s = _text.AsSpan(0, _len); _len = 0; return s; }
}
