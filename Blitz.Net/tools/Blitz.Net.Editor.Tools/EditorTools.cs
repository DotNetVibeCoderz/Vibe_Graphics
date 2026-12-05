using Blitz.Net.Editor.Nodes;
using Blitz.Net.Editor.Tools.Animation;
using Blitz.Net.Editor.Tools.Bones;
using Blitz.Net.Editor.Tools.StateMachine;
using Blitz.Net.Editor.Tools.Tilemap;

namespace Blitz.Net.Editor.Tools;

/// <summary>
/// The content editors plugin. The editor calls <see cref="Register"/> once at startup; it adds the tile brush tool,
/// the Tiles palette, the Animation timeline, the Sprite Frames editor, the State Machine graph and the bone posing
/// tool through the public SDK (<see cref="EditorPlugins"/>).
/// <code>
/// Blitz.Net.Editor.Tools.EditorTools.Register();
/// </code>
/// </summary>
public static class EditorTools
{
    private static bool _registered;

    /// <summary>Shared tile brush state (palette ↔ tool).</summary>
    public static TileEditorState Tiles { get; } = new();

    /// <summary>Shared animation state (timeline ↔ bone tool): the edited player, clip and playhead.</summary>
    public static AnimationSession Animation { get; } = new();

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        EditorNodes.Register();
        EditorPlugins.Register(new TilemapTool(Tiles));
        EditorPlugins.Register(new BonePoseTool(Animation));
        EditorPlugins.Register(new TilePalettePanel(Tiles));
        EditorPlugins.Register(new TimelinePanel(Animation));
        EditorPlugins.Register(new SpriteFramesPanel());
        EditorPlugins.Register(new StateMachinePanel());
    }
}
