using System.Numerics;
using System.Text;
using Blitz.Net.AI.Llm;
using Blitz.Net.Graphics;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// A village square with three NPCs that talk through <see cref="DialogueSystem"/>. With an LLM provider set in
/// the environment (BLITZ_LLM_*), each NPC answers in character with an emotion and an optional action; without
/// one (always the case in the browser) every NPC falls back to a scripted keyword dialogue tree. The request
/// runs as a Task that is polled each frame, so the game never waits on the network.
/// </summary>
public sealed class NpcDialogueDemo : DemoGame
{
    private const int Cols = 40, Rows = 23, Cell = SampleArt.Tile;

    private sealed class Npc
    {
        public required string Name;
        public required string Title;
        public required Vector2 Pos;
        public required Color Tint;
        public required Color Accent;
        public required string[] Presets;
        public float Hop;     // reaction animation
        public float Shake;
    }

    private readonly record struct House(Rect Wall, Color WallColor, Color Roof, string Sign);

    private TileMap _map = null!;
    private DialogueSystem _dialogue = null!;
    private string _providerBadge = "";
    private bool _online;
    private readonly List<Npc> _npcs = [];
    private readonly List<House> _houses = [];
    private readonly List<(Vector2 Pos, float R)> _trees = [];
    private Dictionary<string, TextureRegion[]> _hero = null!;

    private Vector2 _player = new(320, 262);
    private Vector2 _playerVel;
    private bool _playerFlip;

    // conversation
    private Npc? _near, _talking;
    private int _openFrames;
    private readonly StringBuilder _input = new();
    private string _inputText = "";
    private string _lastAsked = "";
    private Task<NpcReply>? _pending;
    private float _thinkTime;
    private NpcReply? _reply;
    private Npc? _replyNpc;
    private readonly List<string> _lines = [];
    private int _replyChars;
    private float _shown;
    private string _replyNote = "";

    public NpcDialogueDemo() : base("NPC Dialogue") { }

    // ------------------------------------------------------------------ setup

    protected override void Initialize()
    {
        // Provider from BLITZ_LLM_PROVIDER / _ENDPOINT / _API_KEY / _MODEL; null means scripted offline replies.
        // Only the provider name and model are ever shown; the key never leaves the client.
        var client = LlmClientFactory.FromEnvironment();
        _dialogue = new DialogueSystem(client);
        _online = client != null;
        _providerBadge = client != null ? Ascii(client.Provider.ToUpperInvariant() + "  " + client.Model) : "OFFLINE REPLIES";
        _dialogue.World.Set("place", "the village square of Brindlemoor");
        _dialogue.World.Set("time_of_day", "late afternoon");
        _dialogue.World.Set("weather", "clear, a light breeze");

        AddMara(); AddElda(); AddBram();

        _map = new TileMap(SampleArt.CreateTileSet(), 32);
        var rng = new FastRandom(3);
        for (int y = 0; y < Rows; y++)
        for (int x = 0; x < Cols; x++)
        {
            bool road = y is 11 or 12 || (x is 19 or 20 && y > 12) || (x is 8 or 20 or 32 && y is 9 or 10);
            bool pond = x >= 26 && x <= 33 && y >= 17 && y <= 21 && !(x is 26 or 33 && y is 17 or 21);
            ushort id = pond ? SampleArt.Tiles.Water : road ? SampleArt.Tiles.Sand : rng.NextBool(0.1f) ? SampleArt.Tiles.MeadowFlower : SampleArt.Tiles.Meadow;
            _map.SetTile(x, y, id);
        }

        _houses.Add(new House(new Rect(56, 88, 160, 56), new Color(232, 214, 176), new Color(170, 64, 52), "INN"));
        _houses.Add(new House(new Rect(264, 96, 112, 48), new Color(214, 226, 190), new Color(70, 130, 80), "HERBS"));
        _houses.Add(new House(new Rect(440, 88, 144, 56), new Color(170, 170, 184), new Color(70, 76, 100), "FORGE"));
        Span<Vector2> trees = [new(24, 212), new(44, 318), new(120, 300), new(236, 312), new(610, 220), new(612, 318), new(400, 324), new(560, 260), new(250, 40), new(400, 36)];
        foreach (var t in trees) _trees.Add((t, 13));

        _hero = SampleArt.Hero();
        Camera.Position = new Vector2(320, 184);
        HudLines.Add("WASD: walk   E: talk   Esc: leave");
    }

    private void AddMara()
    {
        var persona = new NpcPersona
        {
            Name = "Mara", Role = "innkeeper of the Rusty Mug", Personality = "warm, motherly and a little nosy",
            SpeakingStyle = "short sentences, calls everyone 'dear'",
            Facts = { "The old mill burned down last week and nobody knows who did it.", "A stranger in a red cloak rented the attic three nights ago and pays in old silver.", "A room and a hot meal cost 5 gold a night." },
            Actions = { "rent_room", "give_quest" }, MaxSentences = 2,
        };
        var tree = new DialogueTree();
        var start = tree.Node("start", "Welcome to the Rusty Mug, dear! Warm stew and a soft bed, if you need them.", "happy");
        tree.Node("news", "The old mill burned down last week, dear. Nobody saw a thing... or so they say.", "sad");
        tree.Node("stranger", "The one in the red cloak? Rented my attic three nights ago. Pays in old silver and never smiles.", "suspicious", "give_quest");
        tree.Node("room", "Five gold a night, dear, hot meal included. I'll air out the blue room for you.", "happy", "rent_room");
        tree.Node("bye", "Off you go then, dear. Mind the puddles!", "happy");
        Topics(start, tree, ("news", ["news", "rumor", "rumour", "happen", "mill"]), ("stranger", ["stranger", "cloak", "attic", "who"]),
            ("room", ["room", "rent", "bed", "sleep", "stay", "price"]), ("bye", ["bye", "farewell", "later"]));
        tree.DefaultLines.Clear();
        tree.DefaultLines.AddRange(["Oh, I wouldn't know about that, dear.", "Ask me about the mill, or my attic guest. Now there's a tale."]);
        _dialogue.Add(persona, tree);
        _npcs.Add(new Npc { Name = "Mara", Title = "innkeeper", Pos = new(136, 168), Tint = new Color(255, 200, 220), Accent = new Color(255, 140, 170),
            Presets = ["Any news?", "Who is the stranger?", "Can I rent a room?"] });
    }

    private void AddElda()
    {
        var persona = new NpcPersona
        {
            Name = "Elda", Role = "the village herbalist", Personality = "gentle and dreamy, but frightened of the forest",
            SpeakingStyle = "soft, talks about plants as if they were people",
            Facts = { "Moonpetal flowers only bloom by the pond after dusk.", "Wolves have been seen at the forest edge for a week.", "Her willow-bark tea cures fevers; a cup costs 2 gold." },
            Actions = { "give_item", "give_quest" }, MaxSentences = 2,
        };
        var tree = new DialogueTree();
        var start = tree.Node("start", "Oh! Hello. The mint was just telling me someone kind would visit today.", "surprised");
        tree.Node("plants", "Moonpetals, mostly. They only open by the pond after dusk, shy little things.", "happy");
        tree.Node("forest", "Please don't go there. Wolves have prowled the forest edge all week.", "afraid", "give_quest");
        tree.Node("heal", "Willow-bark tea, two gold a cup. It chases fevers right out. Here, take one.", "happy", "give_item");
        tree.Node("bye", "Walk softly, and say hello to the clover for me.", "happy");
        Topics(start, tree, ("plants", ["grow", "plant", "flower", "herb", "moonpetal"]), ("forest", ["forest", "safe", "wolf", "wolves", "woods"]),
            ("heal", ["heal", "hurt", "sick", "tea", "potion", "fever"]), ("bye", ["bye", "farewell", "later"]));
        tree.DefaultLines.Clear();
        tree.DefaultLines.AddRange(["Hmm, the nettles might know. I'm afraid I don't.", "Ask me about my herbs, or the forest. Not the forest, really."]);
        _dialogue.Add(persona, tree);
        _npcs.Add(new Npc { Name = "Elda", Title = "herbalist", Pos = new(320, 168), Tint = new Color(190, 240, 180), Accent = new Color(120, 220, 120),
            Presets = ["What grows here?", "Is the forest safe?", "Can you heal me?"] });
    }

    private void AddBram()
    {
        var persona = new NpcPersona
        {
            Name = "Bram", Role = "the blacksmith", Personality = "gruff and proud of his craft, soft-hearted underneath",
            SpeakingStyle = "blunt, few words, grumbles",
            Facts = { "Iron ore shipments from the northern mine stopped a week ago.", "He forged the mayor's ceremonial sword.", "A good sword costs 30 gold, a shield 20." },
            Actions = { "open_shop", "give_quest" }, MaxSentences = 2,
        };
        var tree = new DialogueTree();
        var start = tree.Node("start", "Hmph. Mind the sparks.", "neutral");
        tree.Node("shop", "Swords, thirty gold. Shields, twenty. Best steel this side of the river.", "neutral", "open_shop");
        tree.Node("grumpy", "No ore from the northern mine for a week. Can't forge with wishes.", "angry");
        tree.Node("work", "Find out why the ore stopped coming and I'll make it worth your while.", "suspicious", "give_quest");
        tree.Node("bye", "Aye. Don't break anything.", "neutral");
        Topics(start, tree, ("shop", ["sell", "buy", "sword", "shield", "price", "shop", "weapon"]), ("grumpy", ["grump", "angry", "mad", "wrong", "ore", "mood"]),
            ("work", ["work", "job", "quest", "help", "task"]), ("bye", ["bye", "farewell", "later"]));
        tree.DefaultLines.Clear();
        tree.DefaultLines.AddRange(["Don't know. Don't care.", "Ask about my wares, or make yourself useful."]);
        _dialogue.Add(persona, tree);
        _npcs.Add(new Npc { Name = "Bram", Title = "blacksmith", Pos = new(512, 168), Tint = new Color(210, 180, 160), Accent = new Color(255, 150, 70),
            Presets = ["What do you sell?", "Why so grumpy?", "Any work for me?"] });
    }

    /// <summary>Every topic is reachable from the greeting and from anywhere else (global options).</summary>
    private static void Topics(DialogueTree.DialogueNode start, DialogueTree tree, params (string Id, string[] Keywords)[] topics)
    {
        foreach (var (id, kws) in topics)
        {
            start.Option(id, kws); // a first question can jump straight to a topic
            tree.Global(id, kws);  // and every topic stays reachable afterwards
        }
    }

    // ------------------------------------------------------------------ update

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        foreach (var n in _npcs) { n.Hop = MathF.Max(0, n.Hop - dt * 3); n.Shake = MathF.Max(0, n.Shake - dt * 2); }

        if (_talking == null)
        {
            var move = Input.MoveVector();
            _playerVel = MathB.Damp(_playerVel, move * 95f, 14f, dt);
            var next = _player + new Vector2(_playerVel.X * dt, 0);
            if (Free(next)) _player = next;
            next = _player + new Vector2(0, _playerVel.Y * dt);
            if (Free(next)) _player = next;
            if (MathF.Abs(_playerVel.X) > 5) _playerFlip = _playerVel.X < 0;

            _near = null;
            float best = 40f * 40f;
            foreach (var n in _npcs)
            {
                float d = Vector2.DistanceSquared(n.Pos, _player);
                if (d < best) { best = d; _near = n; }
            }
            if (_near != null && Input.IsPressed(Keys.E))
            {
                _talking = _near;
                _openFrames = 2; // the 'e' that opened the chat must not land in the text box
                _input.Clear(); _inputText = "";
                _playerVel = Vector2.Zero;
                _playerFlip = _talking.Pos.X < _player.X;
            }
        }
        else UpdateConversation(dt);

        // Poll the request; never wait on it.
        if (_pending != null)
        {
            _thinkTime += dt;
            if (_pending.IsCompleted && _thinkTime > 0.45f)
            {
                NpcReply r = _pending.IsCompletedSuccessfully ? _pending.Result
                    : new NpcReply { Text = "...", Emotion = "neutral", FromFallback = true, Error = "failed" };
                _pending = null;
                ShowReply(r);
            }
        }
        if (_reply != null) _shown = MathF.Min(_replyChars, _shown + dt * 48f);
    }

    private void UpdateConversation(float dt)
    {
        var npc = _talking!;
        if (Input.IsPressed(Keys.Escape)) { _talking = null; _input.Clear(); _inputText = ""; return; }

        string typed = Input.TextInput;
        if (_openFrames > 0) { _openFrames--; typed = ""; }
        bool busy = _pending != null;

        // Preset questions: number keys while the text box is empty.
        if (_input.Length == 0 && !busy)
        {
            for (int i = 0; i < npc.Presets.Length; i++)
                if (Input.IsPressed((Keys)((int)Keys.D1 + i)) || Input.IsPressed((Keys)((int)Keys.NumPad1 + i))) { Ask(npc, npc.Presets[i]); return; }
        }

        bool changed = false;
        foreach (char c in typed)
        {
            if (c < 32 || c > 126 || _input.Length >= 64) continue; // the bitmap font is ASCII only
            _input.Append(c); changed = true;
        }
        if (Input.IsPressed(Keys.Backspace) && _input.Length > 0) { _input.Length--; changed = true; }
        if (changed) _inputText = _input.ToString();
        if (Input.IsPressed(Keys.Enter) && _input.Length > 0 && !busy)
        {
            string line = _inputText.Trim();
            _input.Clear(); _inputText = "";
            if (line.Length > 0) Ask(npc, line);
        }
    }

    private void Ask(Npc npc, string line)
    {
        _lastAsked = line;
        _thinkTime = 0;
        _reply = null;
        _replyNpc = npc;
        _pending = _dialogue.TalkAsync(npc.Name, line); // async: polled in Update
    }

    private void ShowReply(NpcReply r)
    {
        _reply = r;
        Wrap(Ascii(r.Text), 34, _lines);
        _replyChars = 0;
        foreach (var l in _lines) _replyChars += l.Length;
        _shown = 0;
        _replyNote = !_online ? "scripted (offline)" : r.FromFallback ? "provider error: scripted" : "live reply";
        if (r.Action != null) _replyNote = "action: " + Ascii(r.Action);
        if (_replyNpc != null)
        {
            if (r.Emotion is "happy" or "surprised") _replyNpc.Hop = 1;
            if (r.Emotion is "angry" or "afraid") _replyNpc.Shake = 1;
        }
    }

    private bool Free(Vector2 p)
    {
        if (p.X < 8 || p.X > Cols * Cell - 8 || p.Y < 40 || p.Y > Rows * Cell - 10) return false;
        foreach (var h in _houses)
            if (p.X > h.Wall.X - 4 && p.X < h.Wall.Right + 4 && p.Y > h.Wall.Y - 40 && p.Y < h.Wall.Bottom + 6) return false;
        foreach (var (t, r) in _trees) if (Vector2.DistanceSquared(p, t + new Vector2(0, 6)) < r * r) return false;
        foreach (var n in _npcs) if (Vector2.DistanceSquared(p, n.Pos) < 14 * 14) return false;
        var c = _map.WorldToCell(p);
        return _map.GetTile(c.X, c.Y) != SampleArt.Tiles.Water;
    }

    // ------------------------------------------------------------------ text helpers

    /// <summary>Maps typographic punctuation to ASCII and drops anything else the bitmap font cannot draw.</summary>
    private static string Ascii(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            switch (c)
            {
                case '‘' or '’' or '‛' or '′': sb.Append('\''); break;
                case '“' or '”' or '„' or '″': sb.Append('"'); break;
                case '–' or '—' or '−': sb.Append('-'); break;
                case '…': sb.Append("..."); break;
                case '\n' or '\r' or '\t' or ' ': sb.Append(' '); break;
                default: if (c >= 32 && c <= 126) sb.Append(c); break;
            }
        }
        return sb.ToString().Trim();
    }

    private static void Wrap(string text, int maxChars, List<string> lines)
    {
        lines.Clear();
        int start = 0;
        while (start < text.Length)
        {
            while (start < text.Length && text[start] == ' ') start++;
            if (start >= text.Length) break;
            int end = Math.Min(text.Length, start + maxChars);
            if (end < text.Length)
            {
                int space = text.LastIndexOf(' ', end, end - start);
                if (space > start) end = space;
            }
            lines.Add(text[start..end].TrimEnd());
            start = end;
            if (lines.Count == 7 && start < text.Length) { lines[6] = lines[6].Length > maxChars - 3 ? lines[6][..(maxChars - 3)] + "..." : lines[6] + "..."; break; }
        }
    }

    // ------------------------------------------------------------------ draw

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(new Color(40, 90, 50));
        var b = Batch;
        var font = BitmapFont.Default;
        float t = (float)time.Total;
        b.Begin(Framebuffer, Camera.GetViewMatrix());
        _map.Draw(b, Camera.VisibleBounds, Vector2.Zero, Color.White, time.Total);

        foreach (var h in _houses) DrawHouse(b, font, h, t);

        // Depth sort is simple here: everything below the houses' fronts, ordered by y.
        foreach (var (p, r) in _trees) if (p.Y < 150) DrawTree(b, p, r);
        DrawLamp(b, new Vector2(232, 186), t);
        DrawLamp(b, new Vector2(408, 186), t);
        foreach (var n in _npcs) DrawNpc(b, font, n, t);
        DrawPlayer(b, t);
        foreach (var (p, r) in _trees) if (p.Y >= 150) DrawTree(b, p, r);
        var speaking = _pending != null || _reply != null ? _replyNpc : null;
        foreach (var n in _npcs) if (n != speaking) DrawNameTag(b, font, n);

        // "E: talk" prompt
        if (_talking == null && _near != null)
        {
            var p = _near.Pos + new Vector2(0, -66);
            float bob = MathF.Sin(t * 5) * 1.5f;
            string label = "E  Talk";
            float w = label.Length * font.Advance + 10;
            var r = new Rect(MathF.Round(p.X - w / 2), MathF.Round(p.Y - 8 + bob), w, 17);
            b.FillRect(r, new Color(14, 16, 26, 220));
            b.FillRect(new Rect(r.X, r.Y, 15, 17), Color.Blitz);
            b.DrawString(font, "E", new Vector2(r.X + 4, r.Y - 1), new Color(20, 16, 8));
            b.DrawString(font, "Talk", new Vector2(r.X + 22, r.Y - 1), Color.White);
        }

        // speech bubble or thinking bubble
        var speaker = _pending != null ? _replyNpc : _reply != null ? _replyNpc : null;
        if (speaker != null) DrawBubble(b, font, speaker, t);
        b.End();

        DrawPanel(font, t);
        ShowHud = _talking == null; // the dialogue panel lists the controls; keep the top clear for long replies
        DrawHud();
    }

    private void DrawHouse(SpriteBatch b, BitmapFont font, House h, float t)
    {
        var w = h.Wall;
        var outline = SampleArt.Outline;
        b.FillRect(new Rect(w.X + 4, w.Bottom - 4, w.Width, 8), new Color(0, 0, 0, 60)); // shadow
        b.FillRect(new Rect(w.X - 1, w.Y - 1, w.Width + 2, w.Height + 2), outline);
        b.FillRect(w, h.WallColor);
        for (float y = w.Y + 8; y < w.Bottom; y += 8) b.FillRect(new Rect(w.X, y, w.Width, 1), h.WallColor * 0.88f);
        // roof
        float rt = w.Y - 40;
        b.FillQuad(new Vector2(w.X - 10, w.Y + 2), new Vector2(w.Right + 10, w.Y + 2), new Vector2(w.Right - 14, rt), new Vector2(w.X + 14, rt), outline);
        b.FillQuad(new Vector2(w.X - 8, w.Y), new Vector2(w.Right + 8, w.Y), new Vector2(w.Right - 15, rt + 2), new Vector2(w.X + 15, rt + 2), h.Roof);
        for (float y = rt + 10; y < w.Y; y += 8) b.FillRect(new Rect(w.X - 4 + (y - rt) * 0.3f, y, w.Width + 8 - (y - rt) * 0.6f, 2), h.Roof * 0.8f);
        // door
        float cx = w.X + w.Width / 2;
        b.FillRect(new Rect(cx - 10, w.Bottom - 30, 20, 30), outline);
        b.FillRect(new Rect(cx - 8, w.Bottom - 28, 16, 28), new Color(120, 74, 44));
        b.FillCircle(new Vector2(cx + 4, w.Bottom - 14), 1.5f, Color.Yellow);
        // windows with a warm glow
        for (int s = -1; s <= 1; s += 2)
        {
            var wc = new Vector2(cx + s * (w.Width / 2 - 26), w.Y + 22);
            b.FillRect(new Rect(wc.X - 9, wc.Y - 8, 18, 16), outline);
            b.FillRect(new Rect(wc.X - 7, wc.Y - 6, 14, 12), new Color(255, 214, 120));
            b.FillRect(new Rect(wc.X - 0.5f, wc.Y - 6, 1, 12), outline);
            b.FillRect(new Rect(wc.X - 7, wc.Y - 0.5f, 14, 1), outline);
        }
        // sign
        float sw = h.Sign.Length * font.Advance + 8;
        var sr = new Rect(MathF.Round(cx - sw / 2), rt + 8, sw, 16);
        b.FillRect(sr.Inflate(1), outline);
        b.FillRect(sr, new Color(110, 70, 40));
        b.DrawString(font, h.Sign, new Vector2(sr.X + 4, sr.Y - 1), new Color(255, 230, 170));
        if (h.Sign == "FORGE")
        {
            // glowing coals by the door
            var coal = new Vector2(w.Right - 18, w.Bottom + 10);
            b.FillRect(new Rect(coal.X - 9, coal.Y - 4, 18, 8), new Color(60, 60, 70));
            b.Blend = BlendMode.Additive;
            float f = 0.8f + MathF.Sin(t * 13) * 0.1f + MathF.Sin(t * 7.3f) * 0.1f;
            b.FillCircle(coal, 14 * f, new Color(255, 110, 30, 60));
            b.FillCircle(coal, 6 * f, new Color(255, 190, 80, 150));
            b.Blend = BlendMode.Alpha;
        }
    }

    private static void DrawTree(SpriteBatch b, Vector2 p, float r)
    {
        b.FillCircle(p + new Vector2(0, r * 0.9f), r * 0.8f, new Color(0, 0, 0, 60));
        b.FillRect(new Rect(p.X - 3, p.Y, 6, r), new Color(100, 64, 40));
        b.FillCircle(p, r + 1, SampleArt.Outline);
        b.FillCircle(p, r, new Color(46, 120, 60));
        b.FillCircle(p + new Vector2(-3, -4), r * 0.6f, new Color(70, 156, 74));
        b.FillCircle(p + new Vector2(-5, -6), r * 0.25f, new Color(110, 190, 100));
    }

    private static void DrawLamp(SpriteBatch b, Vector2 p, float t)
    {
        b.FillRect(new Rect(p.X - 1.5f, p.Y - 30, 3, 30), SampleArt.Outline);
        b.FillRect(new Rect(p.X - 5, p.Y - 38, 10, 9), SampleArt.Outline);
        b.FillRect(new Rect(p.X - 3.5f, p.Y - 36.5f, 7, 6), new Color(255, 220, 130));
        b.Blend = BlendMode.Additive;
        b.FillCircle(new Vector2(p.X, p.Y - 33), 7 + MathF.Sin(t * 3) * 0.6f, new Color(255, 200, 100, 50));
        b.Blend = BlendMode.Alpha;
    }

    private void DrawNpc(SpriteBatch b, BitmapFont font, Npc n, float t)
    {
        var idle = _hero["idle"];
        var pos = n.Pos + new Vector2(MathF.Sin(t * 60) * 2 * n.Shake, -MathF.Abs(MathF.Sin(n.Hop * MathF.PI * 2)) * 6 * n.Hop);
        b.FillCircle(n.Pos + new Vector2(0, 6), 7, new Color(0, 0, 0, 70));
        bool faceLeft = _player.X < n.Pos.X;
        b.Draw(idle[(int)(t * 2 + n.Pos.X) % idle.Length], pos, n.Tint, 0, new Vector2(16, 26), 1f, faceLeft ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
    }

    private static void DrawNameTag(SpriteBatch b, BitmapFont font, Npc n)
    {
        float w = n.Name.Length * font.Advance + 6;
        var tl = new Vector2(MathF.Round(n.Pos.X - w / 2), n.Pos.Y - 48);
        b.FillRect(new Rect(tl.X, tl.Y, w, 15), new Color(12, 14, 24, 190));
        b.FillRect(new Rect(tl.X, tl.Y + 14, w, 1), n.Accent);
        b.DrawString(font, n.Name, tl + new Vector2(3, -2), Color.White);
    }

    private void DrawPlayer(SpriteBatch b, float t)
    {
        bool moving = _playerVel.LengthSquared() > 100;
        var frames = moving ? _hero["run"] : _hero["idle"];
        b.FillCircle(_player + new Vector2(0, 6), 7, new Color(0, 0, 0, 70));
        b.Draw(frames[(int)(t * (moving ? 12 : 2)) % frames.Length], _player, Color.White, 0, new Vector2(16, 26), 1f,
            _playerFlip ? SpriteEffects.FlipHorizontally : SpriteEffects.None);
    }

    private void DrawBubble(SpriteBatch b, BitmapFont font, Npc n, float t)
    {
        bool thinking = _pending != null;
        int lines = thinking ? 1 : Math.Max(1, _lines.Count);
        int longest = 3;
        if (!thinking) foreach (var l in _lines) longest = Math.Max(longest, l.Length);
        float w = thinking ? 44 : longest * font.Advance + 16 + 26; // room for the emotion face
        float h = lines * 16 + 10;
        var anchor = n.Pos + new Vector2(0, -32);
        float x = Math.Clamp(anchor.X - w / 2, 4, Cols * Cell - w - 4), y = MathF.Max(4, anchor.Y - 8 - h);
        var r = new Rect(MathF.Round(x), MathF.Round(y), w, h);
        var border = n.Accent;
        // tail
        b.FillTriangle(new Vector2(anchor.X - 7, r.Bottom - 1), new Vector2(anchor.X + 7, r.Bottom - 1), new Vector2(anchor.X, r.Bottom + 8), border);
        b.FillRect(r.Inflate(2), border);
        b.FillRect(r, new Color(252, 250, 244));
        b.FillTriangle(new Vector2(anchor.X - 5, r.Bottom - 1), new Vector2(anchor.X + 5, r.Bottom - 1), new Vector2(anchor.X, r.Bottom + 5), new Color(252, 250, 244));
        if (thinking)
        {
            for (int i = 0; i < 3; i++)
            {
                float k = MathF.Max(0, MathF.Sin(t * 6 - i * 0.8f));
                b.FillCircle(new Vector2(r.X + 12 + i * 10, r.Y + r.Height / 2 - k * 2.5f), 3, new Color(80, 84, 110, (int)(140 + 115 * k)));
            }
            return;
        }
        // typewriter: reveal character by character across the wrapped lines
        int remaining = (int)_shown;
        var ink = new Color(30, 30, 44);
        for (int i = 0; i < _lines.Count && remaining > 0; i++)
        {
            var line = _lines[i];
            int n2 = Math.Min(line.Length, remaining);
            b.DrawString(font, line.AsSpan(0, n2), new Vector2(r.X + 8, r.Y + 3 + i * 16), ink);
            remaining -= n2;
        }
        if (_shown < _replyChars && ((int)(t * 8) & 1) == 0)
            b.FillRect(new Rect(r.Right - 30, r.Bottom - 7, 5, 2), ink);
        DrawEmotion(b, new Vector2(r.Right - 13, r.Y + 13), _reply!.Emotion, t);
    }

    private static Color EmotionColor(string e) => e switch
    {
        "happy" => new Color(255, 205, 60),
        "sad" => new Color(110, 160, 240),
        "angry" => new Color(240, 90, 70),
        "afraid" => new Color(190, 160, 240),
        "surprised" => new Color(255, 160, 60),
        "suspicious" => new Color(150, 200, 110),
        _ => new Color(190, 190, 200),
    };

    /// <summary>A tiny procedural emoji, so emotions read at a glance without any art.</summary>
    private static void DrawEmotion(SpriteBatch b, Vector2 c, string e, float t)
    {
        var ink = SampleArt.Outline;
        float bob = MathF.Sin(t * 4) * 0.8f;
        c.Y += bob;
        b.FillCircle(c, 9, ink);
        b.FillCircle(c, 8, EmotionColor(e));
        Vector2 le = c + new Vector2(-3, -2), re = c + new Vector2(3, -2);
        switch (e)
        {
            case "happy":
                b.FillCircle(le, 1.2f, ink); b.FillCircle(re, 1.2f, ink);
                b.DrawLine(c + new Vector2(-4, 2), c + new Vector2(-2, 4), ink, 1.3f); b.DrawLine(c + new Vector2(-2, 4), c + new Vector2(2, 4), ink, 1.3f); b.DrawLine(c + new Vector2(2, 4), c + new Vector2(4, 2), ink, 1.3f);
                break;
            case "sad":
                b.FillCircle(le, 1.2f, ink); b.FillCircle(re, 1.2f, ink);
                b.DrawLine(c + new Vector2(-4, 5), c + new Vector2(-2, 3), ink, 1.3f); b.DrawLine(c + new Vector2(-2, 3), c + new Vector2(2, 3), ink, 1.3f); b.DrawLine(c + new Vector2(2, 3), c + new Vector2(4, 5), ink, 1.3f);
                b.FillCircle(c + new Vector2(5, 1), 1.3f, new Color(80, 170, 255));
                break;
            case "angry":
                b.DrawLine(c + new Vector2(-5, -5), c + new Vector2(-1, -3), ink, 1.4f); b.DrawLine(c + new Vector2(5, -5), c + new Vector2(1, -3), ink, 1.4f);
                b.FillCircle(le + new Vector2(0, 1), 1.1f, ink); b.FillCircle(re + new Vector2(0, 1), 1.1f, ink);
                b.DrawLine(c + new Vector2(-3, 4), c + new Vector2(3, 4), ink, 1.4f);
                break;
            case "afraid":
                b.FillCircle(le, 1.6f, Color.White); b.FillCircle(re, 1.6f, Color.White); b.FillCircle(le, 0.8f, ink); b.FillCircle(re, 0.8f, ink);
                b.DrawLine(c + new Vector2(-4, 4), c + new Vector2(-2, 3), ink); b.DrawLine(c + new Vector2(-2, 3), c + new Vector2(0, 4), ink);
                b.DrawLine(c + new Vector2(0, 4), c + new Vector2(2, 3), ink); b.DrawLine(c + new Vector2(2, 3), c + new Vector2(4, 4), ink);
                break;
            case "surprised":
                b.FillCircle(le, 1.4f, ink); b.FillCircle(re, 1.4f, ink);
                b.FillCircle(c + new Vector2(0, 4), 2.2f, ink);
                break;
            case "suspicious":
                b.DrawLine(le + new Vector2(-1.5f, 0), le + new Vector2(1.5f, 0), ink, 1.3f); b.FillCircle(re, 1.2f, ink);
                b.DrawLine(re + new Vector2(-2, -2.5f), re + new Vector2(2, -3.5f), ink, 1.2f);
                b.DrawLine(c + new Vector2(-1, 4), c + new Vector2(4, 3), ink, 1.3f);
                break;
            default:
                b.FillCircle(le, 1.2f, ink); b.FillCircle(re, 1.2f, ink);
                b.DrawLine(c + new Vector2(-3, 4), c + new Vector2(3, 4), ink, 1.3f);
                break;
        }
    }

    private void DrawPanel(BitmapFont font, float t)
    {
        var b = Batch;
        b.Begin(Framebuffer);
        // provider badge, top-right (always visible so you know which mode you are in)
        float bw = _providerBadge.Length * font.Advance + 22;
        var br = new Rect(Width - bw - 6, 6, bw, 19);
        b.FillRect(br, new Color(12, 14, 24, 220));
        var dot = _online ? new Color(90, 230, 120) : new Color(255, 180, 60);
        b.FillCircle(new Vector2(br.X + 9, br.Y + 9.5f), 3.5f, dot);
        b.DrawString(font, _providerBadge, new Vector2(br.X + 17, br.Y), _online ? new Color(200, 255, 210) : new Color(255, 220, 160));

        if (_talking == null) { b.End(); return; }
        var n = _talking;
        var p = new Rect(6, Height - 82, Width - 12, 76);
        b.FillRect(p.Inflate(1), n.Accent);
        b.FillRect(p, new Color(14, 16, 28, 245));
        // portrait
        var pr = new Rect(p.X + 6, p.Y + 6, 64, 64);
        b.FillRect(pr, new Color(34, 38, 58));
        var idle = _hero["idle"];
        b.Draw(idle[(int)(t * 2) % idle.Length], new Vector2(pr.X + 32, pr.Y + 66), n.Tint, 0, new Vector2(16, 31), 2f);
        if (_reply != null && _replyNpc == n) DrawEmotion(b, new Vector2(pr.Right - 9, pr.Y + 9), _reply.Emotion, t);

        float x = pr.Right + 10, y = p.Y + 3;
        b.DrawString(font, n.Name, new Vector2(x, y), n.Accent);
        b.DrawString(font, n.Title, new Vector2(x + 48, y), new Color(150, 156, 184));
        if (_pending != null) b.DrawString(font, "thinking...", new Vector2(p.Right - 100, y), new Color(150, 200, 255));
        else if (_reply != null && _replyNpc == n)
        {
            float nw = _replyNote.Length * font.Advance;
            b.DrawString(font, _replyNote, new Vector2(p.Right - nw - 8, y), _reply.Action != null ? Color.Blitz : new Color(150, 156, 184));
        }

        // text box
        y += 20;
        var ib = new Rect(x, y, p.Right - x - 8, 18);
        b.FillRect(ib, new Color(30, 34, 52));
        b.FillRect(new Rect(ib.X, ib.Bottom - 1, ib.Width, 1), _pending != null ? new Color(60, 64, 86) : n.Accent);
        b.DrawString(font, ">", new Vector2(ib.X + 4, ib.Y), n.Accent);
        if (_inputText.Length == 0)
            b.DrawString(font, _lastAsked.Length > 0 && _pending != null ? _lastAsked : "Type a question, Enter to send", new Vector2(ib.X + 16, ib.Y), new Color(110, 116, 146));
        else
        {
            int maxChars = (int)((ib.Width - 24) / font.Advance);
            var span = _inputText.AsSpan(Math.Max(0, _inputText.Length - maxChars));
            b.DrawString(font, span, new Vector2(ib.X + 16, ib.Y), Color.White);
            if (((int)(t * 2.5f) & 1) == 0) b.FillRect(new Rect(ib.X + 16 + span.Length * font.Advance + 1, ib.Y + 3, 2, 12), Color.White);
        }

        // presets
        y += 24;
        float px = x;
        for (int i = 0; i < n.Presets.Length; i++)
        {
            string q = n.Presets[i];
            float qw = q.Length * font.Advance + 24;
            bool enabled = _input.Length == 0 && _pending == null;
            b.FillRect(new Rect(px, y, 15, 17), enabled ? n.Accent : new Color(60, 64, 86));
            b.DrawString(font, i == 0 ? "1" : i == 1 ? "2" : "3", new Vector2(px + 4, y - 1), new Color(20, 16, 8));
            b.DrawString(font, q, new Vector2(px + 19, y - 1), enabled ? Color.White : new Color(110, 116, 146));
            px += qw + 6;
        }
        b.DrawString(font, "Esc", new Vector2(p.Right - 30, y - 1), new Color(110, 116, 146));
        b.End();
    }
}
