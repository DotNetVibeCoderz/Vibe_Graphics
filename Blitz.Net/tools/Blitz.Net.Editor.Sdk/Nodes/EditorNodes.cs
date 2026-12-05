using Blitz.Net.Animation;
using Blitz.Net.Graphics.Lighting;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Editor.Nodes;

/// <summary>
/// Editor registrations for the core's serializable content nodes (<see cref="TileMapNode"/>, <see cref="LightNode2D"/>,
/// <see cref="LightingEnvironment2D"/>, <see cref="AnimationPlayer"/>, <see cref="AnimatedSprite2D"/>,
/// <see cref="Skeleton2D"/>): inspector hints, viewport bounds, and the obsolete interim type names
/// (<c>TileMapLayer2D</c>, <c>PointLightNode2D</c>) so scenes written by early editor builds keep loading.
/// </summary>
/// <remarks>
/// Games no longer need this: the core registers its node types itself. Calling <see cref="Register"/> is only
/// required to load scenes that still use the old <c>TileMapLayer2D</c> / <c>PointLightNode2D</c> names.
/// </remarks>
public static class EditorNodes
{
    private static bool _registered;

    /// <summary>Scene keys holding structured data that dedicated editors (tile palette, timeline, graphs) edit.</summary>
    private static FieldHint Hidden(string key) => new(key, FieldKind.Json, null) { Hidden = true };

    public static void Register()
    {
        if (_registered) return;
        _registered = true;
#pragma warning disable CS0618 // the obsolete aliases are registered on purpose
        NodeRegistry.Register("TileMapLayer2D", static () => new TileMapLayer2D());
        NodeRegistry.Register("PointLightNode2D", static () => new PointLightNode2D());
#pragma warning restore CS0618
        EditorOps.RegisterBounds<TileMapNode>(TileMapBounds);

        InspectorSchema.Register<TileMapNode>(
            new FieldHint("tileset", FieldKind.AssetPath, "\"\"", "Tile set") { Extensions = [".png"] },
            new FieldHint("tileSize", FieldKind.Vector2, "[16,16]", "Tile size", Step: 1f),
            new FieldHint("parallax", FieldKind.Vector2, "[1,1]", Step: 0.05f),
            new FieldHint("stream", FieldKind.Bool, "false", "Stream around camera"),
            Hidden("chunks"), Hidden("tileDefs"), Hidden("terrains"), Hidden("cells"), Hidden("tiles"));
        InspectorSchema.Register<LightNode2D>(
            new FieldHint("color", FieldKind.Color, "\"#FFFFFFFF\""),
            new FieldHint("intensity", FieldKind.Float, "1", Step: 0.05f),
            new FieldHint("radius", FieldKind.Float, "160", Step: 1f),
            new FieldHint("falloff", FieldKind.Float, "2", Step: 0.1f),
            new FieldHint("flicker", FieldKind.Float, "0", Step: 0.02f),
            new FieldHint("shadows", FieldKind.Bool, "true", "Cast shadows"));
        InspectorSchema.Register<LightingEnvironment2D>(
            new FieldHint("ambient", FieldKind.Color, "\"#28283CFF\""),
            new FieldHint("ambientIntensity", FieldKind.Float, "1", "Ambient intensity", Step: 0.05f),
            new FieldHint("enabled", FieldKind.Bool, "true"));
        InspectorSchema.Register<AnimationPlayer>(
            new FieldHint("autoplay", FieldKind.String, "\"\""),
            new FieldHint("speed", FieldKind.Float, "1", Step: 0.05f),
            Hidden("clips"));
        InspectorSchema.Register<AnimatedSprite2D>(
            new FieldHint("texture", FieldKind.AssetPath, "\"\"", "Sheet") { Extensions = [".png"] },
            new FieldHint("frameSize", FieldKind.Vector2, "[16,16]", "Frame size", Step: 1f),
            new FieldHint("autoplay", FieldKind.String, "\"\""),
            new FieldHint("centered", FieldKind.Bool, "true"),
            new FieldHint("offset", FieldKind.Vector2, "[0,0]", Step: 1f),
            new FieldHint("flipH", FieldKind.Bool, "false", "Flip H"),
            new FieldHint("flipV", FieldKind.Bool, "false", "Flip V"),
            Hidden("animations"), Hidden("stateMachine"));
        InspectorSchema.Register<Skeleton2D>(
            new FieldHint("texture", FieldKind.AssetPath, "\"\"", "Sheet") { Extensions = [".png"] },
            new FieldHint("drawBones", FieldKind.Bool, "false", "Draw bones"),
            new FieldHint("flipH", FieldKind.Bool, "false", "Flip H"),
            Hidden("bones"));
    }

    private static Mathematics.Rect? TileMapBounds(TileMapNode node)
    {
        var used = node.Map.GetUsedCellBounds();
        if (used.IsEmpty) return null;
        var p = node.GlobalPosition;
        return new Mathematics.Rect(p.X + used.X * node.Map.TileWidth, p.Y + used.Y * node.Map.TileHeight,
            used.Width * node.Map.TileWidth, used.Height * node.Map.TileHeight);
    }
}

/// <summary>Former interim tile layer. It is now the core <see cref="TileMapNode"/>; this alias keeps old scenes and code working.</summary>
[Obsolete("Use Blitz.Net.Tilemaps.TileMapNode, which now saves with the scene.")]
public class TileMapLayer2D : TileMapNode
{
    public TileMapLayer2D(string? name = null) : base(name) { }
}

/// <summary>Former interim point light. It is now the core <see cref="LightNode2D"/>; this alias keeps old scenes and code working.</summary>
[Obsolete("Use Blitz.Net.Scene.LightNode2D, which now saves with the scene.")]
public class PointLightNode2D : LightNode2D
{
    public PointLightNode2D(string? name = null) : base(new PointLight2D(), name) => CreateLightingIfMissing = true;

    /// <summary>The light as a <see cref="PointLight2D"/>.</summary>
    public PointLight2D Point => (PointLight2D)Light;
}
