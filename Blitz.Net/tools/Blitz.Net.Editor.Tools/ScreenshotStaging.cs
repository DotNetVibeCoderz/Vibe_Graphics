using System.Numerics;
using Blitz.Net.Animation;
using Blitz.Net.Editor.Tools.Bones;
using Blitz.Net.Editor.Tools.Tilemap;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Editor.Tools;

/// <summary>
/// Puts the content editors into a representative state for documentation screenshots
/// (<c>Blitz.Net.Editor --screenshot out.png --stage tiles|timeline|statemachine|bones</c>). Works on the sample project.
/// </summary>
public static class ScreenshotStaging
{
    public static async Task ApplyAsync(EditorContext ctx, string stage)
    {
        Node? Find(string name) => ctx.SceneRoot?.FindChildren<Node>().FirstOrDefault(n => n.Name == name);
        switch (stage)
        {
            case "tiles" when Find("Ground") is TileMapNode ground:
                ctx.Selection.Set(ground);
                ctx.Viewport?.ActivateTool(TilemapTool.ToolId);
                EditorTools.Tiles.Brush = TileBrush.Pencil;
                EditorTools.Tiles.Stamp = TileStamp.FromPalette(8, 2, 0, 2, 1);
                await Task.Delay(400);
                if (ctx.Viewport is { } vp && EditorPlugins.FindTool(TilemapTool.ToolId) is { } tool)
                {
                    var world = ground.GlobalPosition + new Vector2(22.5f * 16, 12.5f * 16);
                    tool.OnPointerMoved(ctx, new ToolPointer(vp.WorldToScreen(world), world, ToolButton.None, ToolModifiers.None));
                }
                break;
            case "timeline" when Find("Animator") is AnimationPlayer player:
                ctx.Selection.Set(player);
                await Task.Delay(300);
                EditorTools.Animation.Resolve(ctx);
                EditorTools.Animation.ClipName = "robot_wave";
                EditorTools.Animation.Time = 0.4f;
                EditorTools.Animation.Preview(ctx);
                EditorTools.Animation.NotifyChanged();
                await Task.Delay(500);
                EditorTools.Animation.Time = 0.4f;
                EditorTools.Animation.Preview(ctx);
                EditorTools.Animation.NotifyChanged();
                break;
            case "statemachine" when Find("Slime") is { } slime:
                ctx.Selection.Set(slime);
                break;
            case "bones" when Find("Robot") is Skeleton2D robot:
                ctx.Selection.Set(robot);
                ctx.Viewport?.ActivateTool(BonePoseTool.ToolId);
                if (EditorPlugins.FindTool(BonePoseTool.ToolId) is BonePoseTool bt) bt.Select(robot.Bones.FirstOrDefault(b => b.Name == "ForearmR"));
                break;
        }
        await Task.Delay(300);
    }
}
