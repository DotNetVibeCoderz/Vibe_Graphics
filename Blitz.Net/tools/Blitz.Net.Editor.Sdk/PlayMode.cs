using Blitz.Net.Assets;
using Blitz.Net.Editor.Nodes;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>
/// The game that play mode runs: it hosts a <em>clone</em> of the edited scene, made by serializing the document
/// and instantiating the JSON. Nothing the game does can touch the edited nodes, so stopping simply drops this
/// game and the edit state is exactly what it was before Play.
/// </summary>
public sealed class PlayGame : Game
{
    private readonly string _sceneJson;
    private readonly string? _assetRoot;

    private readonly AssetManager? _sceneAssets;

    /// <param name="sceneJson">The scene to run.</param>
    /// <param name="assetRoot">Project folder added to <see cref="Game.Assets"/>.</param>
    /// <param name="settings">Game settings.</param>
    /// <param name="sceneAssets">Optional asset manager used to build the scene (the editor passes the document's, so in-memory assets resolve too).</param>
    public PlayGame(string sceneJson, string? assetRoot, GameSettings? settings = null, AssetManager? sceneAssets = null) : base(settings)
    {
        _sceneAssets = sceneAssets;
        EditorNodes.Register();
        _sceneJson = sceneJson;
        _assetRoot = assetRoot;
        if (assetRoot != null) Assets.AddDirectory(assetRoot);
    }

    /// <summary>Clones <paramref name="doc"/> into a new game sized by the project settings.</summary>
    public static PlayGame FromDocument(SceneDocument doc, ProjectSettings? settings = null)
    {
        var s = settings ?? new ProjectSettings();
        var gs = new GameSettings
        {
            Title = doc.DisplayName,
            Width = s.Width,
            Height = s.Height,
            ClearColor = s.ClearColor != null ? Color.FromHex(s.ClearColor) : new Color(24, 26, 36),
        };
        return new PlayGame(PackedScene.Serialize(doc.Root, indented: false), doc.AssetRoot, gs, doc.Assets);
    }

    /// <summary>The serialized scene this game was cloned from.</summary>
    public string SourceJson => _sceneJson;
    public string? AssetRoot => _assetRoot;

    /// <summary>Raised once after the scene is built, before the first update (plugins can add debug nodes).</summary>
    public event Action<PlayGame>? SceneCreated;

    /// <summary>
    /// The running scene. The tree is driven by this class (not through <see cref="Game.Scene"/>) so that an
    /// exception thrown by game code faults the session instead of taking the editor down.
    /// </summary>
    public SceneTree? Tree { get; private set; }

    /// <summary>Set when game code threw; the game stops updating.</summary>
    public Exception? Fault { get; private set; }

    /// <summary>Raised once when game code throws.</summary>
    public event Action<PlayGame, Exception>? Faulted;

    /// <summary>Builds the scene now (normally done on the first tick). Throws if the scene cannot be instantiated.</summary>
    public void EnsureStarted()
    {
        if (Tree != null) return;
        var root = new PackedScene(_sceneJson).Instantiate(_sceneAssets ?? Assets);
        Tree = new SceneTree(root);
        SceneCreated?.Invoke(this);
    }

    protected override void Initialize() => Guard(EnsureStarted);

    protected override void FixedUpdate(in GameTime time)
    {
        if (Fault != null || Tree == null) return;
        var t = time;
        Guard(() => Tree.FixedUpdate(t));
    }

    protected override void Update(in GameTime time)
    {
        if (Fault != null || Tree == null) return;
        var t = time;
        Guard(() => Tree.Update(t));
    }

    protected override void Draw(in GameTime time)
    {
        Framebuffer.Clear(Settings.ClearColor);
        if (Tree == null) return;
        var t = time;
        Guard(() => Tree.Draw(this, t));
    }

    private void Guard(Action a)
    {
        if (Fault != null) return;
        try { a(); }
        catch (Exception ex)
        {
            Fault = ex;
            Paused = true;
            Faulted?.Invoke(this, ex);
        }
    }

    /// <summary>Advances exactly one fixed-rate frame even while <see cref="Game.Paused"/> (frame step).</summary>
    public void Step(double seconds = 1.0 / 60)
    {
        bool paused = Paused;
        Paused = false;
        Tick(seconds);
        Paused = paused;
    }
}
