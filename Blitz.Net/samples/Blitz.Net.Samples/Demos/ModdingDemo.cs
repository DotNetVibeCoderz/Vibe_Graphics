using System.Numerics;
using System.Text.Json;
using Blitz.Net.Assets;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Modding;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A tiny arena game made moddable with Blitz.Net.Modding. Its enemies, items and sprites come from data files
/// (<c>data/enemies.json</c>, <c>data/items.json</c>, <c>textures/*.png</c>) loaded through the asset manager, so mods
/// change the game simply by layering files over them. Four mods ship embedded in the sample (Assets/Mods):
/// <list type="bullet">
/// <item><b>elite-goblins</b>: a data mod. New goblin and slime sprites plus merge patches that rebalance enemies and items.</item>
/// <item><b>wisp-swarm</b>: a scripted mod. A visual-script graph spawns wisps through the game's mod API and makes them
/// orbit the hero (a new enemy behavior); its own sprite for slimes conflicts with elite-goblins and wins.</item>
/// <item><b>turbo-cheat</b>: after a second its script runs away in an endless loop; the sandbox's budget stops it and
/// disables the mod while the game keeps running.</item>
/// <item><b>player-spy</b>: tries to grab the player node without the <c>scene.query</c> permission and is refused at load.</item>
/// </list>
/// The panel on the right is an in-game mod manager: toggle mods live and see load order, conflicts and errors.
/// </summary>
public sealed class ModdingDemo : DemoGame
{
    private const float PanelX = 392;
    private static readonly Color Ink = Color.FromHex("#16132E"), Panel = Color.FromHex("#221E44"), PanelHi = Color.FromHex("#2C2757"),
        Line = Color.FromHex("#3A3468"), Amber = Color.FromHex("#FFC400"), Cyan = Color.FromHex("#5EE6D0"), Text = Color.FromHex("#ECEAF7"),
        Muted = Color.FromHex("#9C97C4"), Coral = Color.FromHex("#FF6B81"), Floor = Color.FromHex("#1C1838"), FloorAlt = Color.FromHex("#201B40");

    /// <summary>The running demo, for the mod API node implementations (which are static delegates).</summary>
    private static ModdingDemo? _current;

    private readonly ModManager _mods = new(new ModEnvironment { GameId = "modding-demo" }) { SettingsStore = new MemoryModSettingsStore() };
    private readonly List<string> _log = [];
    private Node2D _world = null!;
    private Hero _hero = null!;
    private readonly List<Enemy> _enemies = [];
    private readonly List<Pickup> _items = [];
    private Dictionary<string, EnemyStats> _enemyStats = [];
    private Dictionary<string, ItemStats> _itemStats = [];
    private FastRandom _rng = new(7);
    private bool _dataDirty = true, _statsStale = true;
    private int _score, _kills;
    private float _flash, _toastTime;
    private string _toast = "";

    public ModdingDemo() : base("Modding") { }

    // ------------------------------------------------------------------ the game's mod API

    /// <summary>
    /// The curated API scripted mods get: visual-script nodes in the "game." namespace. Mods never see the scene tree
    /// directly; they ask the game for what it chooses to share.
    /// </summary>
    public static void RegisterModApi()
    {
        ModApi.Register(new VsNodeDefinition(
            new VsNodeInfo("game.player_position", "Player Position", "Game", "Where the hero is (global).", VsNodeKind.Pure),
            s => s.Out("position", VsType.Vector2),
            static (ref VsContext c) => { c.OutV(0, _current?._hero.GlobalPosition ?? Vector2.Zero); return -1; }));

        // Spawning is gated on the "scene.spawn" permission and charged to the mod's spawn and node budgets (Adopt).
        ModApi.Register(new VsNodeDefinition(
            new VsNodeInfo("game.spawn_enemy", "Spawn Enemy", "Game", "Spawns an enemy kind from data/enemies.json; the mod owns it.", VsNodeKind.Impure),
            s => s.ExecIn().In("kind", VsType.String, "goblin").In("position", VsType.Vector2).ExecOut().Out("enemy", VsType.Node),
            static (ref VsContext c) =>
            {
                Enemy? e = null;
                if (ModSandbox.Of(c) is { } sandbox && _current is { } demo && demo.CreateEnemy(c.S(0), c.V(1), scripted: true) is { } made && sandbox.Adopt(made))
                {
                    e = made;
                    demo._enemies.Add(e);
                }
                c.OutN(0, e);
                return 0;
            }), permission: ModPermissions.Spawn);
    }

    // ------------------------------------------------------------------ setup

    protected override void Initialize()
    {
        _current = this;
        Camera.Position = new Vector2(Width / 2f, Height / 2f);
        RegisterModApi();
        Assets.AddSource(BaseGameFiles());

        _world = new Node2D("Arena");
        Scene = new SceneTree(_world);
        Scene.DrawWorld += DrawFloor;
        _hero = _world.AddChild(new Hero { Position = new Vector2(196, 190), ZIndex = 5 });
        _hero.AddToGroup("player");

        _mods.AddEmbedded(typeof(ModdingDemo).Assembly);
        _mods.Attach(this);
        _mods.Applied += _ => _dataDirty = true;
        _mods.FileSystem.Changed += _ => _statsStale = true;   // mod content changed: re-read the data files on next use
        _mods.ModFaulted += (m, d) => { Note($"{m.Id} disabled: {d.Message}", Coral); _toast = $"{m.Manifest.Name} was disabled - the game keeps running"; _toastTime = 3.5f; };
        _mods.Discover();
        _mods.Apply();
        foreach (var m in _mods.Mods)
            if (m.FirstError is { } e) Note($"{m.Id} refused: {e.Message}", Coral);
            else if (m.State == ModState.Active) Note($"{m.Id} {m.Manifest.Version} loaded", Cyan);
    }

    /// <summary>The base game's data and art, as an asset source (a shipped game would read these from disk).</summary>
    private static MemorySource BaseGameFiles()
    {
        var src = new MemorySource();
        src.Add("data/enemies.json", """
            {
              "goblin": { "name": "Goblin", "hp": 30, "speed": 34, "texture": "textures/goblin.png", "count": 4 },
              "slime":  { "name": "Slime",  "hp": 16, "speed": 20, "texture": "textures/slime.png",  "count": 3 },
              "bat":    { "name": "Bat",    "hp": 10, "speed": 56, "texture": "textures/bat.png",    "count": 3 }
            }
            """);
        src.Add("data/items.json", """
            {
              "coin":   { "name": "Coin",   "value": 1,  "color": "#FFC400", "count": 6 },
              "potion": { "name": "Potion", "value": 10, "color": "#FF6B81", "count": 2 }
            }
            """);
        src.Add("textures/goblin.png", Png(Goblin, new() { ['G'] = new(96, 180, 72), ['S'] = new(70, 140, 54), ['W'] = Color.White, ['K'] = new(26, 20, 36), ['T'] = Color.White, ['A'] = new(120, 84, 52), ['H'] = new(96, 180, 72), ['Y'] = new(150, 110, 70) }));
        src.Add("textures/slime.png", Png(Slime, new() { ['G'] = new(70, 200, 190), ['L'] = new(200, 255, 245), ['K'] = new(16, 40, 40), ['D'] = new(40, 140, 140) }));
        src.Add("textures/bat.png", Png(Bat, new() { ['P'] = new(150, 100, 210), ['D'] = new(96, 60, 150), ['K'] = new(20, 10, 30), ['R'] = new(255, 90, 90) }));
        src.Add("textures/hero.png", Png(HeroArt, new() { ['B'] = new(52, 120, 246), ['L'] = new(140, 190, 255), ['S'] = new(255, 205, 160), ['K'] = new(26, 20, 36), ['M'] = new(200, 205, 220), ['H'] = new(120, 64, 40) }));
        return src;
    }

    private static byte[] Png(string[] rows, Dictionary<char, Color> palette)
    {
        var t = new Texture2D(16, 16);
        for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < rows[y].Length; x++)
                if (palette.TryGetValue(rows[y][x], out var c)) t.SetPixel(x, y, c);
        using var ms = new MemoryStream();
        PngCodec.Encode(t, ms);
        return ms.ToArray();
    }

    private static readonly string[] Goblin =
    [
        "................", "................", "....HHHHHHHH....", ".SSHGGGGGGGGHSS.", "..SGWKGGGGWKGS..", "...GGGGGGGGGG...", "...GGKTKKTKGG...", "....GGGGGGGG....",
        "...AAAAAAAAAA...", "..AAYAAAAAAYAA..", "..GAAAAAAAAAAG..", "..GAAAAAAAAAAG..", "...AAAAAAAAAA...", "...AA......AA...", "...KK......KK...", "................",
    ];
    private static readonly string[] Slime =
    [
        "................", "................", "................", "................", "......GGGG......", "....GGGGGGGG....", "...GGLLGGGGGG...", "..GGLLGGGGGGGG..",
        "..GGGGKGGGKGGG..", "..GGGGKGGGKGGG..", ".GGGGGGGGGGGGGG.", ".GGGGGGDDGGGGGG.", ".GGGGGGGGGGGGGG.", "..DDDDDDDDDDDD..", "................", "................",
    ];
    private static readonly string[] Bat =
    [
        "................", "................", "................", "P..............P", "PP....D..D....PP", "PPP...DDDD...PPP", "PPPPPDDDDDDPPPPP", "PPPPDDRDDRDDPPPP",
        ".PPPDDDDDDDDPPP.", "..PP.DDKKDD.PP..", "...P..DDDD..P...", "........D.......", "................", "................", "................", "................",
    ];
    private static readonly string[] HeroArt =
    [
        "......HHHH......", ".....HHHHHH.....", ".....SSSSSS.....", ".....SKSSKS.....", ".....SSSSSS.....", "......SSSS......", "....BBBBBBBB.M..", "...BBBLLBBBBBM..",
        "...SBBLLBBBBSM..", "...SBBBBBBBB.M..", "....BBBBBBBB.M..", "....KKKKKKKK....", "....BB....BB....", "....BB....BB....", "....KK....KK....", "................",
    ];

    // ------------------------------------------------------------------ data (reloaded whenever mods change)

    private sealed record EnemyStats(string Kind, string Name, int Hp, float Speed, string Texture, int Count);
    private sealed record ItemStats(string Kind, string Name, int Value, Color Color, int Count);

    private void LoadStats()
    {
        _statsStale = false;
        _enemyStats = [];
        using (var doc = JsonDocument.Parse(Assets.Load<string>("data/enemies.json")))
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var e = p.Value;
                _enemyStats[p.Name] = new EnemyStats(p.Name, Str(e, "name", p.Name), Int(e, "hp", 10), Int(e, "speed", 30), Str(e, "texture", "textures/goblin.png"), Int(e, "count", 0));
            }
        _itemStats = [];
        using (var doc = JsonDocument.Parse(Assets.Load<string>("data/items.json")))
            foreach (var p in doc.RootElement.EnumerateObject())
            {
                var e = p.Value;
                _itemStats[p.Name] = new ItemStats(p.Name, Str(e, "name", p.Name), Int(e, "value", 1), Color.FromHex(Str(e, "color", "#FFFFFF")), Int(e, "count", 0));
            }
    }

    private void RebuildWorld()
    {
        _dataDirty = false;
        if (_statsStale) LoadStats();
        _hero.Texture = Assets.Load<Texture2D>("textures/hero.png");

        // Base enemies and items are rebuilt from the data; mod-owned enemies live under their mod's sandbox.
        foreach (var e in _enemies.Where(e => !e.Scripted)) e.QueueFree();
        _enemies.RemoveAll(e => !e.Scripted || !e.IsInsideTree);
        foreach (var i in _items) i.QueueFree();
        _items.Clear();
        _rng = new FastRandom(7);
        foreach (var s in _enemyStats.Values)
            for (int i = 0; i < s.Count; i++)
                if (CreateEnemy(s.Kind, EdgePoint(), scripted: false) is { } e) { _world.AddChild(e); _enemies.Add(e); }
        foreach (var s in _itemStats.Values)
            for (int i = 0; i < s.Count; i++)
                _items.Add(_world.AddChild(new Pickup(s) { Position = new Vector2(_rng.NextFloat(30, PanelX - 30), _rng.NextFloat(60, Height - 60)) }));
    }

    private static string Str(JsonElement e, string k, string d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : d;
    private static int Int(JsonElement e, string k, int d) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : d;

    private Enemy? CreateEnemy(string kind, Vector2 position, bool scripted)
    {
        if (_statsStale) LoadStats();   // scripts may spawn while mods are being applied, before the next Update
        if (!_enemyStats.TryGetValue(kind, out var s)) return null;
        var tex = Assets.Exists(s.Texture) ? Assets.Load<Texture2D>(s.Texture) : null;
        return new Enemy(s.Name, s.Hp, s.Speed, tex, scripted) { Position = position, ZIndex = 3 };
    }

    private Vector2 EdgePoint() => (_rng.Next(4)) switch
    {
        0 => new Vector2(_rng.NextFloat(20, PanelX - 20), 40),
        1 => new Vector2(_rng.NextFloat(20, PanelX - 20), Height - 40),
        2 => new Vector2(24, _rng.NextFloat(50, Height - 50)),
        _ => new Vector2(PanelX - 24, _rng.NextFloat(50, Height - 50)),
    };

    // ------------------------------------------------------------------ update

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        if (_dataDirty) RebuildWorld();
        HandleInput();
        _mods.Update(dt);

        // hero: keyboard, or an auto-pilot loop around the arena
        var move = Vector2.Zero;
        if (Input.IsDown(Keys.A) || Input.IsDown(Keys.Left)) move.X -= 1;
        if (Input.IsDown(Keys.D) || Input.IsDown(Keys.Right)) move.X += 1;
        if (Input.IsDown(Keys.W) || Input.IsDown(Keys.Up)) move.Y -= 1;
        if (Input.IsDown(Keys.S) || Input.IsDown(Keys.Down)) move.Y += 1;
        float t = (float)time.Total;
        if (move == Vector2.Zero)
        {
            var target = new Vector2(PanelX / 2 + 120 * MathF.Cos(t * 0.55f), Height / 2 + 26 + 92 * MathF.Sin(t * 0.9f));
            _hero.Position = Vector2.Lerp(_hero.Position, target, 1 - MathF.Exp(-dt * 3));
        }
        else _hero.Position += Vector2.Normalize(move) * 110 * dt;
        _hero.Position = Vector2.Clamp(_hero.Position, new Vector2(16, 40), new Vector2(PanelX - 16, Height - 16));

        // hero swings every 0.5 s
        _hero.Swing -= dt;
        if (_hero.Swing <= 0)
        {
            _hero.Swing = 0.5f;
            foreach (var e in _enemies)
            {
                if (!e.IsInsideTree || e.Dead > 0 || Vector2.Distance(e.GlobalPosition, _hero.GlobalPosition) > 42) continue;
                e.Hp -= 10; e.Hit = 0.15f;
                if (e.Hp <= 0) { e.Dead = 1.6f; _kills++; }
            }
        }
        foreach (var e in _enemies)
        {
            if (!e.IsInsideTree) continue;
            e.Hit = MathF.Max(0, e.Hit - dt);
            if (e.Dead > 0)
            {
                e.Dead -= dt;
                if (e.Dead <= 0) { e.Hp = e.MaxHp; if (!e.Scripted) e.Position = EdgePoint(); }
                continue;
            }
            if (e.Scripted) continue;  // mod scripts move their own enemies
            var to = _hero.GlobalPosition - e.Position;
            float d = to.Length();
            var wobble = new Vector2(MathF.Sin(t * 2.1f + e.Seed), MathF.Cos(t * 1.7f + e.Seed)) * 0.6f;
            if (d > 22) e.Position += (Vector2.Normalize(to) + wobble) * e.Speed * dt;
        }
        _enemies.RemoveAll(e => e.Scripted && !e.IsInsideTree);   // their mod was disabled

        foreach (var i in _items)
        {
            i.Bob += dt;
            if (Vector2.Distance(i.Position, _hero.Position) < 14)
            {
                _score += i.Stats.Value;
                _flash = 0.25f;
                i.Position = new Vector2(_rng.NextFloat(30, PanelX - 30), _rng.NextFloat(60, Height - 60));
            }
        }
        _flash = MathF.Max(0, _flash - dt);
        _toastTime = MathF.Max(0, _toastTime - dt);

        HudLines.Clear();
        HudLines.Add($"score {_score}  kills {_kills}  mods {_mods.LoadOrder.Count}/{_mods.Mods.Count}");
    }

    private void HandleInput()
    {
        int toggle = -1;
        for (int k = 0; k < Math.Min(9, _mods.Mods.Count); k++) if (Input.IsPressed((Keys)((int)Keys.D1 + k))) toggle = k;
        if (Input.IsPressed(MouseButton.Left))
        {
            var p = Input.MousePosition;
            for (int k = 0; k < _mods.Mods.Count; k++) if (RowRect(k).Contains(p)) toggle = k;
        }
        if (toggle >= 0)
        {
            var m = _mods.Mods[toggle];
            _mods.SetEnabled(m.Id, !m.Enabled);
            _mods.Apply();
            Note($"{m.Id} {(m.Enabled ? "enabled" : "disabled")} -> {m.State.ToString().ToUpperInvariant()}", m.State == ModState.Active ? Cyan : m.Enabled ? Coral : Muted);
            if (m.FirstError is { } e) Note(e.Message, Coral);
        }
        if (Input.IsPressed(Keys.R)) { _mods.Apply(); Note("re-applied all mods", Muted); }
    }

    private void Note(string text, Color color)
    {
        _log.Add(text);
        _logColors.Add(color);
        if (_log.Count > 4) { _log.RemoveAt(0); _logColors.RemoveAt(0); }
    }
    private readonly List<Color> _logColors = [];

    // ------------------------------------------------------------------ draw

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Ink);
        Scene!.Draw(this, time);
        Batch.Begin(Framebuffer);
        DrawLegend(Batch);
        DrawToast(Batch);
        DrawManager(Batch);
        Batch.End();
        DrawHud();
    }

    private void DrawFloor(SpriteBatch b)
    {
        for (int y = 0; y < Height; y += 24)
            for (int x = 0; x < (int)PanelX; x += 24)
                b.FillRect(new Rect(x, y, 24, 24), ((x + y) / 24 & 1) == 0 ? Floor : FloorAlt);
        b.DrawRect(new Rect(4, 34, PanelX - 8, Height - 38), Line, 1);
        foreach (var e in _enemies)
            if (e.IsInsideTree && e.Scripted && e.Dead <= 0)
                b.DrawCircle(e.GlobalPosition, 9, new Color(94, 230, 208, 40), 1);
    }

    private void DrawToast(SpriteBatch b)
    {
        if (_toastTime <= 0) return;
        var font = BitmapFont.Default;
        float a = MathF.Min(1, _toastTime / 0.5f);
        var size = font.MeasureString(_toast, 0.6f);
        var r = new Rect(PanelX / 2 - size.X / 2 - 10, 56, size.X + 20, size.Y + 8);
        b.FillRect(r, Ink.WithAlpha(0.9f * a));
        b.DrawRect(r, Coral.WithAlpha(a), 1);
        b.FillRect(new Rect(r.X, r.Y, 3, r.Height), Coral.WithAlpha(a));
        b.DrawString(font, _toast, new Vector2(r.X + 10, r.Y + 4), Text.WithAlpha(a), 0.6f);
    }

    /// <summary>The current enemy and item stats, straight from the (modded) data files.</summary>
    private void DrawLegend(SpriteBatch b)
    {
        var font = BitmapFont.Default;
        float y = Height - 22;
        b.FillRect(new Rect(4, y - 4, PanelX - 8, 26), new Color(22, 19, 46, 225));
        float x = 10;
        foreach (var s in _enemyStats.Values)
        {
            if (Assets.Exists(s.Texture)) b.Draw(Assets.Load<Texture2D>(s.Texture), new Rect(x, y - 1, 16, 16), Color.White);
            string label = $"{s.Name} {s.Hp}hp";
            b.DrawString(font, label, new Vector2(x + 18, y + 2), Text, 0.55f);
            x += 22 + font.MeasureString(label, 0.55f).X + 6;
        }
        foreach (var s in _itemStats.Values)
        {
            b.FillCircle(new Vector2(x + 4, y + 7), 4, s.Color);
            string label = $"+{s.Value}";
            b.DrawString(font, label, new Vector2(x + 11, y + 2), Text, 0.55f);
            x += 16 + font.MeasureString(label, 0.55f).X + 4;
        }
    }

    private static Rect RowRect(int k) => new(PanelX + 6, 30 + k * 40, 640 - PanelX - 12, 36);

    private void DrawManager(SpriteBatch b)
    {
        var font = BitmapFont.Default;
        float w = Width - PanelX;
        b.FillRect(new Rect(PanelX, 0, w, Height), Panel);
        b.FillRect(new Rect(PanelX, 0, 1, Height), Line);
        b.FillRect(new Rect(PanelX, 0, w, 22), PanelHi);
        b.FillRect(new Rect(PanelX, 22, w, 1), Line);
        b.DrawString(font, "MOD MANAGER", new Vector2(PanelX + 8, 5), Amber, 0.66f);
        string count = $"{_mods.LoadOrder.Count} ACTIVE";
        b.DrawString(font, count, new Vector2(Width - 8 - font.MeasureString(count, 0.55f).X, 7), Muted, 0.55f);

        for (int k = 0; k < _mods.Mods.Count; k++)
        {
            var m = _mods.Mods[k];
            var r = RowRect(k);
            bool hover = r.Contains(Input.MousePosition);
            b.FillRect(r, hover ? PanelHi : new Color(30, 26, 60));
            var (badge, color) = m.LastFault != null && m.State is ModState.Disabled or ModState.Faulted ? ("FAULTED", Coral) : m.State switch
            {
                ModState.Active => ("ACTIVE", Amber),
                ModState.Faulted => ("FAULTED", Coral),
                ModState.Failed => ("REFUSED", Coral),
                ModState.Pending => ("PENDING", Muted),
                _ => ("OFF", Muted),
            };
            b.FillRect(new Rect(r.X, r.Y, 2, r.Height), m.State == ModState.Active ? Amber : m.Enabled || m.LastFault != null ? Coral : Line);
            // checkbox
            var box = new Rect(r.X + 8, r.Y + 6, 10, 10);
            b.DrawRect(box, m.Enabled ? Amber : Muted, 1);
            if (m.Enabled) b.FillRect(new Rect(box.X + 2, box.Y + 2, 6, 6), Amber);
            b.DrawString(font, (k + 1).ToString(), new Vector2(r.X + 10, r.Y + 20), Muted, 0.5f);
            b.DrawString(font, m.Manifest.Name, new Vector2(r.X + 24, r.Y + 4), Text, 0.6f);
            float bw = font.MeasureString(badge, 0.5f).X + 8;
            var badgeRect = new Rect(r.Right - bw - 4, r.Y + 4, bw, 11);
            if (m.State == ModState.Active) b.FillRect(badgeRect, Amber);
            else b.DrawRect(badgeRect, color, 1);
            b.DrawString(font, badge, new Vector2(badgeRect.X + 4, badgeRect.Y + 1.5f), m.State == ModState.Active ? Ink : color, 0.5f);

            string detail;
            Color dc = Muted;
            if ((m.FirstError ?? m.LastFault) is { } err) { detail = err.Code + " " + ShortReason(err); dc = Coral; }
            else if (m.State == ModState.Active)
            {
                int slot = IndexOf(_mods.LoadOrder, m) + 1;
                var kind = m.Manifest.EntryPoints.Scripts.Count > 0 ? $"script #{slot}" : $"data #{slot}";
                var perms = m.Manifest.Permissions.Count > 0 ? " [" + string.Join(",", m.Manifest.Permissions) + "]" : "";
                var budget = m.Sandbox is { } sb ? $" {sb.PeakInstructionsPerFrame} ops/f" : "";
                detail = $"v{m.Manifest.Version} {kind}{perms}{budget}";
                dc = Cyan;
            }
            else detail = $"v{m.Manifest.Version} {m.Manifest.Description}";
            b.DrawString(font, Clip(detail, 41), new Vector2(r.X + 24, r.Y + 20), dc, 0.55f);
        }

        float y = 30 + _mods.Mods.Count * 40 + 4;
        Section(b, "LOAD ORDER", ref y);
        var order = _mods.LoadOrder;
        string orderText = order.Count == 0 ? "(no mods active)" : string.Join("  >  ", order.Select((m, i) => $"{i + 1} {m.Id}"));
        foreach (var line in Wrap(orderText, 48)) { b.DrawString(font, line, new Vector2(PanelX + 8, y), Text, 0.5f); y += 10; }
        y += 4;
        Section(b, "CONFLICTS", ref y);
        if (_mods.Conflicts.Count == 0) { b.DrawString(font, "none", new Vector2(PanelX + 8, y), Muted, 0.5f); y += 10; }
        foreach (var c in _mods.Conflicts.Take(2))
        {
            b.DrawString(font, Clip(c.Path, 48), new Vector2(PanelX + 8, y), Amber, 0.5f); y += 10;
            b.DrawString(font, Clip($"{string.Join(" < ", c.Mods)}  ({c.Winner} wins)", 48), new Vector2(PanelX + 14, y), Muted, 0.5f); y += 10;
        }
        y += 4;
        Section(b, "EVENTS", ref y);
        for (int i = _log.Count - 1; i >= 0 && y < Height - 20; i--)
            foreach (var line in Wrap(_log[i], 48).Take(2))
            {
                if (y >= Height - 20) break;
                b.DrawString(font, line, new Vector2(PanelX + 8, y), _logColors[i], 0.5f);
                y += 10;
            }
        b.FillRect(new Rect(PanelX, Height - 14, w, 14), PanelHi);
        b.DrawString(font, "1-4 / click: toggle    R: re-apply", new Vector2(PanelX + 8, Height - 11), Muted, 0.5f);
    }

    private static int IndexOf(IReadOnlyList<ModInfo> list, ModInfo m)
    {
        for (int i = 0; i < list.Count; i++) if (list[i] == m) return i;
        return -1;
    }

    /// <summary>One-line reason for the panel; the full message is in the event log.</summary>
    private static string ShortReason(ModDiagnostic d)
    {
        var msg = d.Message;
        int i = msg.IndexOf("needs permission '", StringComparison.Ordinal);
        if (i >= 0) return "denied: " + msg[(i + 6)..msg.IndexOf('\'', i + 18)] + "'";
        if (d.Code == ModCodes.BudgetExceeded)
        {
            int n = msg.IndexOf("more than ", StringComparison.Ordinal);
            return n >= 0 ? "budget: " + msg[(n + 10)..].Split(' ')[0] + " ops/event exceeded" : "budget exceeded";
        }
        return msg;
    }

    private void Section(SpriteBatch b, string title, ref float y)
    {
        b.DrawString(BitmapFont.Default, title, new Vector2(PanelX + 8, y), Amber, 0.5f);
        b.FillRect(new Rect(PanelX + 8 + BitmapFont.Default.MeasureString(title, 0.5f).X + 6, y + 4, Width - PanelX - 24 - BitmapFont.Default.MeasureString(title, 0.5f).X, 1), Line);
        y += 11;
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..(n - 3)] + "...";

    private static IEnumerable<string> Wrap(string text, int width)
    {
        var line = "";
        foreach (var word in text.Split(' '))
        {
            if (line.Length + word.Length + 1 > width && line.Length > 0) { yield return line; line = ""; }
            line = line.Length == 0 ? word : line + " " + word;
        }
        if (line.Length > 0) yield return line;
    }

    public override void Dispose()
    {
        _mods.Dispose();
        if (_current == this) _current = null;
        base.Dispose();
    }

    // ------------------------------------------------------------------ nodes

    private sealed class Hero : Node2D
    {
        public Texture2D? Texture;
        public float Swing;
        public Hero() : base("Hero") { }
        public override void Draw(SpriteBatch batch)
        {
            var p = GlobalPosition;
            if (Swing > 0.38f) batch.DrawCircle(p, 40, new Color(255, 196, 0, 90), 2);
            if (Texture != null) batch.Draw(Texture, new Rect(p.X - 16, p.Y - 16, 32, 32), Color.White);
        }
    }

    private sealed class Enemy(string name, int hp, float speed, Texture2D? texture, bool scripted) : Node2D(name)
    {
        private static int _seeds;
        public readonly int MaxHp = Math.Max(1, hp);
        public int Hp = Math.Max(1, hp);
        public readonly float Speed = speed;
        public readonly bool Scripted = scripted;
        public readonly float Seed = _seeds++ * 1.7f;
        public float Hit, Dead;

        public override void Draw(SpriteBatch batch)
        {
            if (Dead > 0) return;
            var p = GlobalPosition;
            var tint = Hit > 0 ? new Color(255, 160, 160) : Color.White;
            if (texture != null) batch.Draw(texture, new Rect(p.X - 16, p.Y - 16, 32, 32), tint);
            else batch.FillCircle(p, 10, Coral);
            float f = Hp / (float)MaxHp;
            batch.FillRect(new Rect(p.X - 12, p.Y - 20, 24, 3), new Color(0, 0, 0, 160));
            batch.FillRect(new Rect(p.X - 12, p.Y - 20, 24 * f, 3), MaxHp >= 60 ? Amber : f > 0.5f ? new Color(123, 216, 143) : Coral);
        }
    }

    private sealed class Pickup(ItemStats stats) : Node2D(stats.Name)
    {
        public readonly ItemStats Stats = stats;
        public float Bob;
        public override void Draw(SpriteBatch batch)
        {
            var p = GlobalPosition + new Vector2(0, MathF.Sin(Bob * 3) * 2);
            batch.FillCircle(p, 5, Stats.Color);
            batch.FillCircle(p - new Vector2(1.5f, 1.5f), 1.5f, Color.White);
            batch.DrawString(BitmapFont.Default, "+" + Stats.Value, p + new Vector2(7, -5), Stats.Color, 0.45f);
        }
    }
}
