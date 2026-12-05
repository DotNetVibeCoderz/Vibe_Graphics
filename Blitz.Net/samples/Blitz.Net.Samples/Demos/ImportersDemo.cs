using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Assets;
using Blitz.Net.Audio;
using Blitz.Net.Audio.Codecs;
using Blitz.Net.Graphics;
using Blitz.Net.Importers;
using Blitz.Net.Importers.Aseprite;
using Blitz.Net.Importers.Skeletal;
using Blitz.Net.Importers.Tiled;
using Blitz.Net.Input;
using Blitz.Net.Mathematics;
using Blitz.Net.Samples.Shared;
using Blitz.Net.Scene;

namespace Blitz.Net.Samples.Demos;

/// <summary>
/// Content importers end to end: a Tiled level (.tmj + external tileset, image layers, object spawns), an Aseprite
/// character (.aseprite binary, tags and per-frame durations), a Spine knight and a DragonBones owl-bot on the shared
/// rig runtime, and OGG music streamed from a ring buffer. Every asset is a real file embedded in the samples.
/// </summary>
public sealed class ImportersDemo : DemoGame, IAudioDemo
{
    private static readonly Color Ink = new(22, 19, 46), Panel = new(34, 30, 68), PanelHi = new(44, 39, 87), Line = new(58, 52, 104);
    private static readonly Color Amber = new(255, 196, 0), Cyan = new(94, 230, 208), Text = new(236, 234, 247), Muted = new(156, 151, 196);
    private static readonly string[] Tabs = ["TILED", "ASEPRITE", "SPINE", "DRAGONBONES", "OGG STREAM"];

    private AssetManager _assets = null!;
    private TiledMapNode _level = null!;
    private AsepriteSprite _heroSprite = null!;
    private AnimatedSprite2D _hero = null!;
    private RigSkeleton _knight = null!, _owl = null!;
    private AnimationPlayer _knightPlayer = null!, _owlPlayer = null!;
    private readonly List<(AnimatedSprite2D Sprite, float MinX, float MaxX, float Speed)> _slimes = [];
    private readonly List<TiledObjectNode> _debugNodes = [];
    private readonly List<(Vector2 Pos, string Text, float Age, Color Color)> _popups = [];
    private Vector2[] _owlPath = [];
    private Vector2 _owlOrigin;
    private StreamingClip? _music;
    private VoiceHandle _musicVoice;
    private readonly float[] _scope = new float[256];
    private int _focus;
    private int _heroTag, _knightAnim, _owlAnim;
    private float _heroDir = 1, _knightDir = 1;
    private int _footsteps, _beeps;
    private bool _debug;
    private Vector2 _camPos = new(320, 184);
    private float _camZoom = 1;

    public ImportersDemo() : base("Importers") { }

    public AudioMixer Mixer { get; } = new();

    protected override void Initialize()
    {
        _assets = new AssetManager()
            .AddSource(new EmbeddedSource(typeof(ImportersDemo).Assembly, "Imported"))
            .RegisterImporters()
            .RegisterAudioCodecs(Mixer.SampleRate);

        // --- Aseprite: the hero sprite and its tags.
        _heroSprite = _assets.Load<AsepriteSprite>("hero.aseprite");

        // --- Spine + DragonBones rigs.
        var knightData = _assets.Load<RigData>("knight.json");
        var owlData = _assets.Load<RigData>("owlbot_ske.json");

        // --- Tiled: spawn everything from the object layer through per-class factories.
        var options = new TiledSceneOptions()
            .On("player", (obj, _) =>
            {
                _hero = _heroSprite.CreateSprite(obj.Properties.GetString("animation"), "Hero");
                _hero.Scale = new Vector2(2);
                _hero.Position = obj.Position - new Vector2(0, 28);
                return _hero;
            })
            .On("spine", (obj, _) =>
            {
                _knight = new RigSkeleton(knightData, obj.Properties.GetString("skin"), "Knight") { Position = obj.Position };
                _knightPlayer = _knight.CreatePlayer(obj.Properties.GetString("animation"));
                _knightAnim = 1;
                _knight.EventFired += e =>
                {
                    if (e.Name == "footstep") { _footsteps++; _popups.Add((_knight.GetBonePosition("shin-front") + new Vector2(0, 22), "tap", 0, Muted)); }
                    else _popups.Add((_knight.GetBonePosition("sword") + new Vector2(30, -6), e.String ?? e.Name, 0, Amber));
                };
                return _knight;
            })
            .On("dragonbones", (obj, _) =>
            {
                _owl = new RigSkeleton(owlData, null, "OwlBot") { Position = obj.Position, Scale = new Vector2(0.9f) };
                _owlPlayer = _owl.CreatePlayer(obj.Properties.GetString("animation"));
                _owlOrigin = obj.Position;
                _owl.EventFired += e => { _beeps++; _popups.Add((_owl.GetBonePosition("antenna") + new Vector2(0, -16), e.Name + "!", 0, Cyan)); };
                return _owl;
            })
            .On("coin", (obj, _) =>
            {
                var coin = new AnimatedSprite2D("Coin") { Position = obj.Position };
                coin.Animator.Add(new SpriteAnimation("spin", SampleArt.Coin(), 12));
                coin.Play("spin");
                coin.Animator.NormalizedTime = (obj.X * 0.37f) % 1f;
                return coin;
            })
            .On("slime", (obj, _) =>
            {
                var color = obj.Properties.GetColor("color", Color.Green);
                var slime = new AnimatedSprite2D("Slime") { Position = new Vector2(obj.X + obj.Width / 2, obj.Y + obj.Height - 13), Scale = new Vector2(1.5f) };
                slime.Animator.Add(new SpriteAnimation("hop", SampleArt.Slime(color), 6));
                slime.Play("hop");
                _slimes.Add((slime, obj.X + 12, obj.X + obj.Width - 12, obj.Properties.GetFloat("speed", 20)));
                return slime;
            });
        options.FallbackFactory = (obj, ctx) =>
        {
            var node = ctx.CreateDefault(obj);
            if (node is TiledObjectNode t) { _debugNodes.Add(t); if (obj.Name == "OwlPath") _owlPath = [.. obj.Points.Select(p => p + obj.Position)]; }
            return node;
        };
        options.On("zone", (obj, ctx) => options.FallbackFactory!(obj, ctx)).On("path", (obj, ctx) => options.FallbackFactory!(obj, ctx));

        Scene = new SceneTree();
        _level = Scene.Root.AddChild(_assets.Load<TiledImport>("level.tmj").BuildScene(options));
        _owlOrigin = _owl.Position;

        // --- Music: kept compressed in memory, decoded into a ring buffer while it plays.
        _music = _assets.Load<EncodedAudio>("music.ogg").CreateStream(Mixer.SampleRate, loop: true);
        Mixer.Music.Volume = 0.6f;
        _musicVoice = Mixer.PlayMusic(_music, 0.8f);
        Camera.Position = _camPos;
    }

    protected override void Update(in GameTime time)
    {
        float dt = time.Delta;
        for (int i = 0; i < 5; i++) if (Input.IsPressed((Keys)((int)Keys.D1 + i))) _focus = i;
        if (Input.IsPressed(Keys.D)) { _debug = !_debug; foreach (var n in _debugNodes) n.DebugDraw = _debug; _knight.DrawBones = _owl.DrawBones = _debug; }
        if (Input.IsPressed(Keys.S)) _knight.SetSkin(_knight.Skin?.Name == "gold" ? "default" : "gold");
        if (Input.IsPressed(Keys.M)) ToggleMusic();
        if (Input.IsPressed(Keys.Space)) CycleAnimation();

        // Hero: patrol the left meadow, flipping at the ends.
        if (_hero.Animator.Current?.Name is "run" or "moonwalk")
        {
            float dir = _hero.Animator.Current.Name == "moonwalk" ? -_heroDir : _heroDir;
            _hero.Position += new Vector2(dir * 70 * dt, 0);
            if (_hero.Position.X > 250) _heroDir = _hero.Animator.Current.Name == "moonwalk" ? 1 : -1;
            if (_hero.Position.X < 130) _heroDir = _hero.Animator.Current.Name == "moonwalk" ? -1 : 1;
            _hero.FlipH = _heroDir < 0;
        }
        // Knight walks between the ladder and the pillar.
        if (_knightPlayer.Current?.Name == "walk")
        {
            _knight.Position += new Vector2(_knightDir * 38 * dt, 0);
            if (_knight.Position.X > 540) _knightDir = -1;
            if (_knight.Position.X < 430) _knightDir = 1;
            _knight.FlipH = _knightDir < 0;
        }
        // Owl follows the polyline from the map, bobbing back and forth.
        if (_owlPath.Length > 1)
        {
            float t = (float)(time.Total * 0.12 % 2.0);
            float u = t < 1 ? t : 2 - t;
            float seg = u * (_owlPath.Length - 1);
            int i0 = Math.Min((int)seg, _owlPath.Length - 2);
            var target = Vector2.Lerp(_owlPath[i0], _owlPath[i0 + 1], seg - i0) + new Vector2(0, 10);
            _owl.FlipH = target.X < _owl.Position.X - 0.01f;
            _owl.Position = _owlPlayer.Current?.Name == "fly" ? target : _owlOrigin + new Vector2(0, 34);
        }
        foreach (var (s, min, max, speed) in _slimes)
        {
            float dir = s.FlipH ? -1 : 1;
            s.Position += new Vector2(dir * speed * dt, 0);
            if (s.Position.X > max) s.FlipH = true;
            if (s.Position.X < min) s.FlipH = false;
        }
        for (int i = _popups.Count - 1; i >= 0; i--)
        {
            var p = _popups[i];
            p.Age += dt; p.Pos.Y -= 18 * dt;
            if (p.Age > 1.1f) _popups.RemoveAt(i); else _popups[i] = p;
        }

        // Camera eases towards the focused showcase.
        (Vector2 pos, float zoom) = _focus switch
        {
            1 => (_hero.Position + new Vector2(0, -10), 2.4f),
            2 => (_knight.Position + new Vector2(0, -50), 2.2f),
            3 => (_owl.Position + new Vector2(0, -36), 2.6f),
            _ => (new Vector2(320, 184), 1f),
        };
        float k = 1 - MathF.Exp(-dt * 5);
        _camZoom += (zoom - _camZoom) * k;
        _camPos += (pos - _camPos) * k;
        var half = new Vector2(Width, Height) / (2 * _camZoom);
        Camera.Zoom = _camZoom;
        Camera.Position = Vector2.Clamp(_camPos, half, new Vector2(640, 368) - half);

        BuildHud();
    }

    private void ToggleMusic()
    {
        if (Mixer.IsPlaying(_musicVoice.Id)) { Mixer.StopMusic(0.6f); return; }
        _music?.Dispose();
        _music = _assets.Load<EncodedAudio>("music.ogg").CreateStream(Mixer.SampleRate, loop: true);
        _musicVoice = Mixer.PlayMusic(_music, 0.6f);
    }

    private void CycleAnimation()
    {
        switch (_focus)
        {
            case 1:
            {
                var tags = _heroSprite.Animations.Keys.ToArray();
                _heroTag = (Array.IndexOf(tags, _hero.Animator.Current?.Name) + 1) % tags.Length;
                _hero.Play(tags[_heroTag], restart: true);
                break;
            }
            case 3:
            {
                var anims = _owl.Data.Animations.Keys.ToArray();
                _owlAnim = (_owlAnim + 1) % anims.Length;
                _owlPlayer.Play(anims[_owlAnim]);
                break;
            }
            default:
            {
                var anims = _knight.Data.Animations.Keys.ToArray();
                _knightAnim = (_knightAnim + 1) % anims.Length;
                _knightPlayer.Play(anims[_knightAnim]);
                break;
            }
        }
    }

    private void BuildHud()
    {
        HudLines.Clear();
        var map = _level.Map;
        switch (_focus)
        {
            case 0:
                HudLines.Add($"level.tmj {map.Width}x{map.Height}  \"{map.Properties.GetString("title")}\"");
                HudLines.Add($"{_level.Import.TileLayers.Count} tile + {map.AllLayers().Count(l => l is TiledImageLayer)} image layers, 1 group");
                HudLines.Add($"{_level.ObjectNodes.Count} objects -> nodes, {_level.Import.TileSet.Count} tiles");
                break;
            case 1:
            {
                var doc = _heroSprite.Document!;
                var a = _hero.Animator;
                HudLines.Add($"hero.aseprite  {doc.Frames.Count} frames, {doc.Layers.Count} layers ({doc.Layers.Count(l => !l.IsVisible)} hidden), {doc.Tags.Count} tags");
                HudLines.Add($"tag: {a.Current?.Name}  frame {a.FrameIndex + 1}/{a.Current?.Frames.Length}  {a.Current?.Durations[a.FrameIndex] * 1000:0} ms  {a.Current?.Loop}");
                HudLines.Add("Space: next tag   slices: " + string.Join(", ", _heroSprite.Slices.Keys));
                break;
            }
            case 2:
                HudLines.Add($"knight.json  Spine {_knight.Data.Version}  {_knight.Data.Bones.Count} bones, {_knight.Data.Slots.Count} slots");
                HudLines.Add($"anim: {_knightPlayer.Current?.Name} {_knightPlayer.Time:0.00}/{_knightPlayer.Current?.Length:0.00}s  skin: {_knight.Skin?.Name ?? "default"}  footsteps: {_footsteps}");
                HudLines.Add("Space: next animation   S: toggle gold skin");
                break;
            case 3:
                HudLines.Add($"owlbot_ske.json  DragonBones {_owl.Data.Version}  {_owl.Data.Bones.Count} bones, {_owl.Data.Slots.Count} slots");
                HudLines.Add($"anim: {_owlPlayer.Current?.Name} {_owlPlayer.Time:0.00}/{_owlPlayer.Current?.Length:0.00}s  beeps: {_beeps}");
                HudLines.Add("Space: fly / perch (blink, z-order swap, events)");
                break;
            default:
                var m = _music;
                HudLines.Add($"music.ogg  {m?.Format} {m?.SourceSampleRate / 1000.0:0.#} kHz -> {Mixer.SampleRate / 1000} kHz  {(m?.IsThreaded == true ? "decoder thread" : "pumped")}");
                HudLines.Add($"at {m?.Position:0.0}/{m?.Duration:0.0}s  buffered {m?.BufferedSeconds:0.00}/{m?.CapacitySeconds:0.0}s  underruns {m?.Underruns}");
                HudLines.Add(Mixer.IsPlaying(_musicVoice.Id) ? "M: stop music" : "M: start music");
                break;
        }
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Ink);
        base.Draw(time);

        // World-space overlays: labels over each showcase and event popups.
        Batch.Begin(Framebuffer, Camera.GetViewMatrix());
        var font = BitmapFont.Default;
        if (_focus == 0)
        {
            Label(font, "ASEPRITE", _hero.Position + new Vector2(0, -44), _focus == 1);
            Label(font, "SPINE", _knight.Position + new Vector2(0, -118), _focus == 2);
            Label(font, "DRAGONBONES", _owl.Position + new Vector2(0, -78), _focus == 3);
        }
        foreach (var (pos, text, age, color) in _popups)
        {
            float a = 1 - age / 1.1f;
            var size = font.MeasureString(text);
            Batch.DrawString(font, text, pos - size / 2, color.WithAlpha(a));
        }
        Batch.End();

        DrawHud();
        DrawTabs();
    }

    private void Label(BitmapFont font, string text, Vector2 anchor, bool active)
    {
        var size = font.MeasureString(text);
        var r = new Rect(anchor.X - size.X / 2 - 4, anchor.Y - size.Y - 3, size.X + 8, size.Y + 4);
        Batch.FillRect(r, Panel.WithAlpha(0.85f));
        Batch.FillRect(new Rect(r.X, r.Bottom - 1, r.Width, 1), active ? Amber : Cyan);
        Batch.DrawString(font, text, new Vector2(r.X + 4, r.Y + 2), Text);
        Batch.FillTriangle(new(anchor.X - 3, r.Bottom), new(anchor.X + 3, r.Bottom), new(anchor.X, r.Bottom + 4), active ? Amber : Cyan);
    }

    private void DrawTabs()
    {
        var font = BitmapFont.Default;
        Batch.Begin(Framebuffer);
        float barH = 22, y = Height - barH;
        Batch.FillRect(new Rect(0, y, Width, barH), Ink.WithAlpha(0.92f));
        Batch.FillRect(new Rect(0, y, Width, 1), Line);
        float x = 6;
        for (int i = 0; i < Tabs.Length; i++)
        {
            string label = $"{i + 1} {Tabs[i]}";
            float w = font.MeasureString(label).X + 14;
            bool on = i == _focus;
            Batch.FillRect(new Rect(x, y + 4, w, barH - 8), on ? PanelHi : Panel);
            if (on) Batch.FillRect(new Rect(x, y + barH - 5, w, 2), Amber);
            Batch.DrawString(font, label, new Vector2(x + 7, y + 7), on ? Amber : Muted);
            x += w + 4;
        }
        // Live music meter: the master scope as tiny bars, plus buffer fill.
        int n = Mixer.Scope.CopyLatest(_scope);
        float bx = Width - 118, bw = 3;
        for (int i = 0; i < 24; i++)
        {
            float peak = 0;
            for (int j = 0; j < 10 && i * 10 + j < n; j++) peak = MathF.Max(peak, MathF.Abs(_scope[i * 10 + j]));
            float h = 2 + MathF.Min(1, peak * 2.5f) * 12;
            Batch.FillRect(new Rect(bx + i * (bw + 1), y + barH / 2 + 6 - h, bw, h), i % 2 == 0 ? Cyan : Cyan.WithAlpha(0.7f));
        }
        if (_music is { } m)
        {
            float fill = (float)(m.BufferedSeconds / m.CapacitySeconds);
            Batch.FillRect(new Rect(bx - 8, y + 5, 3, barH - 10), Line);
            Batch.FillRect(new Rect(bx - 8, y + 5 + (barH - 10) * (1 - fill), 3, (barH - 10) * fill), Amber);
        }
        Batch.End();
    }

    public override void Dispose()
    {
        Mixer.StopAll();
        _music?.Dispose();
        base.Dispose();
    }
}
