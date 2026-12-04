using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;

namespace Blitz.Net.Tilemaps;

/// <summary>
/// Puts a <see cref="TileMap"/> in the scene tree. Draws only chunks visible to the game camera and, when
/// <see cref="StreamAroundCamera"/> is set, streams chunks in and out around it (infinite worlds).
/// The node's position offsets the map; rotation and scale are not applied (tile maps are axis-aligned).
/// </summary>
public class TileMapNode : Node2D
{
    public TileMapNode(TileMap map, string? name = null) : base(name) => Map = map;

    public TileMap Map { get; }
    public bool StreamAroundCamera { get; set; }
    public int LoadRadius { get; set; } = 2;
    public int UnloadRadius { get; set; } = 4;
    public int MaxChunksPerFrame { get; set; } = 2;
    /// <summary>Scroll factor relative to the camera for parallax layers (1 = moves with the world).</summary>
    public Vector2 Parallax { get; set; } = Vector2.One;

    private double _time;

    protected override void OnUpdate(in GameTime time)
    {
        _time = time.Total;
        if (StreamAroundCamera && Tree?.Game is { } game)
            Map.Stream(game.Camera.Position - GlobalPosition, LoadRadius, UnloadRadius, MaxChunksPerFrame);
    }

    public override void Draw(SpriteBatch batch)
    {
        if (Tree?.Game is not { } game) return;
        var view = game.Camera.VisibleBounds;
        Vector2 offset = GlobalPosition;
        if (Parallax != Vector2.One)
            offset += game.Camera.Position * (Vector2.One - Parallax);
        Map.Draw(batch, view, offset, EffectiveModulate, _time);
    }

    public override Rect? GetBounds() => null;
}
