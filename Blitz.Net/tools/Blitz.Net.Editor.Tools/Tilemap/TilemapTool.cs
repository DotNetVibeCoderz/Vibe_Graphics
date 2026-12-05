using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;
using Blitz.Net.Scene;
using Blitz.Net.Tilemaps;

namespace Blitz.Net.Editor.Tools.Tilemap;

/// <summary>
/// Tile editing state shared by the <see cref="TilemapTool"/> and the <see cref="TilePalettePanel"/>: the brush, the
/// stamp picked in the palette, the tile whose properties are shown, and the active terrain.
/// </summary>
public sealed class TileEditorState
{
    private TileBrush _brush = TileBrush.Pencil;
    private TileStamp _stamp = TileStamp.Single(1);
    private int _terrain;

    public TileBrush Brush { get => _brush; set { if (_brush == value) return; _brush = value; Changed?.Invoke(); } }

    /// <summary>The tiles painted by pencil, rectangle, line and fill.</summary>
    public TileStamp Stamp { get => _stamp; set { _stamp = value; Changed?.Invoke(); } }

    /// <summary>Top-left tile of the stamp: the tile whose flags and properties the palette edits.</summary>
    public ushort SelectedTile => Stamp.Ids.Length > 0 ? Stamp.Ids[0] : (ushort)0;

    /// <summary>Index into <see cref="TileMapNode.Terrains"/> used by the terrain brush.</summary>
    public int TerrainIndex { get => _terrain; set { _terrain = value; Changed?.Invoke(); } }

    public event Action? Changed;

    /// <summary>The tile map the tools act on: the primary selection when it is a <see cref="TileMapNode"/>.</summary>
    public static TileMapNode? Target(EditorContext ctx) => ctx.Selection.Primary as TileMapNode;

    /// <summary>Cell under a world position, in the map's own cell coordinates.</summary>
    public static (int X, int Y) CellAt(TileMapNode node, Vector2 world)
    {
        var local = world - node.GlobalPosition;
        return ((int)MathF.Floor(local.X / node.Map.TileWidth), (int)MathF.Floor(local.Y / node.Map.TileHeight));
    }
}

/// <summary>
/// Paints the selected <see cref="TileMapNode"/> in the viewport with the palette's brush. Left button paints, right
/// button erases with the same shape, Ctrl+click picks the tile under the cursor. Every stroke becomes one
/// <see cref="TileStrokeCommand"/> holding only the changed cells.
/// </summary>
public sealed class TilemapTool(TileEditorState state) : IEditorTool
{
    public const string ToolId = "tilemap";
    private static readonly Color GridColor = new(94, 230, 208, 40), Amber = new(255, 196, 0), Coral = new(255, 107, 129), Cyan = new(94, 230, 208);

    private TileStroke? _stroke;
    private TileMapNode? _node;
    private (int X, int Y) _start, _last, _hover;
    private bool _erase, _hasHover;
    private TileBrush _strokeBrush;

    public string Id => ToolId;
    public string Title => "Tile brush";
    public string? Shortcut => "T";
    public string? IconPath => Ui.Icons.Pencil;
    public TileEditorState State => state;

    public void Activate(EditorContext context)
    {
        context.Host?.ShowPanel(TilePalettePanel.PanelId);
        if (TileEditorState.Target(context) == null && context.SceneRoot?.FindChild<TileMapNode>() is { } first) context.Selection.Set(first);
        context.Host?.SetStatus("Tile brush: left paints, right erases, Ctrl+click picks a tile.");
    }

    public void Deactivate(EditorContext context) => Cancel();

    private void Cancel()
    {
        _stroke?.Revert();
        _stroke = null;
        _node = null;
    }

    public bool OnPointerPressed(EditorContext ctx, in ToolPointer p)
    {
        if (ctx.Document is null || TileEditorState.Target(ctx) is not { } node) return false;
        if (p.Button is not (ToolButton.Left or ToolButton.Right)) return false;
        var cell = TileEditorState.CellAt(node, p.World);
        if (p.Control || state.Brush == TileBrush.Picker)
        {
            ushort id = node.Map.GetTile(cell.X, cell.Y);
            if (id != 0) { state.Stamp = TileStamp.Single(id); if (state.Brush == TileBrush.Picker) state.Brush = TileBrush.Pencil; }
            return true;
        }
        if (EditorOps.IsLocked(node))
        {
            ctx.Host?.SetStatus($"{node.Name} is locked. Unlock it in the Tiles panel's layer list to paint.");
            return true;
        }
        _node = node;
        _stroke = new TileStroke(node.Map);
        _erase = p.Button == ToolButton.Right || state.Brush == TileBrush.Eraser;
        _strokeBrush = state.Brush;
        _start = _last = cell;
        Paint(cell);
        return true;
    }

    public bool OnPointerMoved(EditorContext ctx, in ToolPointer p)
    {
        if (TileEditorState.Target(ctx) is { } target) { _hover = TileEditorState.CellAt(target, p.World); _hasHover = true; }
        else _hasHover = false;
        if (_stroke == null || _node == null) return false;
        var cell = TileEditorState.CellAt(_node, p.World);
        if (cell == _last) return true;
        switch (_strokeBrush)
        {
            case TileBrush.Rectangle or TileBrush.Line:
                _stroke.Revert();
                _last = cell;
                Paint(cell);
                break;
            case TileBrush.Fill:
                break;
            default:
                foreach (var c in TileBrushes.Line(_last.X, _last.Y, cell.X, cell.Y).Skip(1)) Paint(c);
                _last = cell;
                break;
        }
        return true;
    }

    private void Paint((int X, int Y) cell)
    {
        var s = _stroke!;
        var stamp = state.Stamp;
        switch (_strokeBrush)
        {
            case TileBrush.Rectangle:
                TileBrushes.Area(s, TileBrushes.Rect(_start.X, _start.Y, cell.X, cell.Y), stamp, _start.X, _start.Y, _erase);
                break;
            case TileBrush.Line:
                foreach (var c in TileBrushes.Line(_start.X, _start.Y, cell.X, cell.Y))
                    if (_erase) s.Set(c.X, c.Y, 0); else TileBrushes.Stamp(s, stamp, c.X, c.Y);
                break;
            case TileBrush.Fill:
                TileBrushes.Area(s, TileBrushes.FloodRegion(s.Map, cell.X, cell.Y), stamp, cell.X, cell.Y, _erase);
                break;
            case TileBrush.Terrain:
                if (_node!.Terrains.Count == 0) return;
                var terrain = _node.Terrains[Math.Clamp(state.TerrainIndex, 0, _node.Terrains.Count - 1)];
                TileBrushes.PaintTerrain(s, terrain, [cell], _erase);
                break;
            case TileBrush.Eraser:
                TileBrushes.Area(s, TileBrushes.Rect(cell.X, cell.Y, cell.X + stamp.Width - 1, cell.Y + stamp.Height - 1), stamp, cell.X, cell.Y, true);
                break;
            default:
                if (_erase) TileBrushes.Area(s, TileBrushes.Rect(cell.X, cell.Y, cell.X + stamp.Width - 1, cell.Y + stamp.Height - 1), stamp, cell.X, cell.Y, true);
                else TileBrushes.Stamp(s, stamp, cell.X, cell.Y);
                break;
        }
    }

    public bool OnPointerReleased(EditorContext ctx, in ToolPointer p)
    {
        if (_stroke == null || _node == null || ctx.Document is not { } doc) return false;
        var changes = _stroke.Changes();
        string name = _erase ? "Erase tiles" : _strokeBrush switch
        {
            TileBrush.Fill => "Fill tiles",
            TileBrush.Rectangle => "Paint rectangle",
            TileBrush.Line => "Paint line",
            TileBrush.Terrain => "Paint terrain",
            _ => "Paint tiles",
        };
        if (changes.Length > 0)
        {
            doc.Undo.Push(new TileStrokeCommand(doc, _node, changes, name));
            doc.NotifyChanged(SceneChangeKind.Properties, _node);
        }
        _stroke = null;
        _node = null;
        return true;
    }

    public void DrawOverlay(EditorContext ctx, SpriteBatch b)
    {
        if (ctx.Viewport is not { } vp || TileEditorState.Target(ctx) is not { } node) return;
        int tw = node.Map.TileWidth, th = node.Map.TileHeight;
        var origin = node.GlobalPosition;
        float zoom = vp.Camera.Zoom;
        var size = vp.Size;

        // Grid at tile size, aligned to the layer.
        if (tw * zoom >= 6)
        {
            var w0 = vp.ScreenToWorld(Vector2.Zero) - origin;
            var w1 = vp.ScreenToWorld(size) - origin;
            for (int x = (int)MathF.Floor(w0.X / tw); x <= (int)MathF.Ceiling(w1.X / tw); x++)
            {
                float sx = MathF.Round(vp.WorldToScreen(origin + new Vector2(x * tw, 0)).X);
                b.FillRect(new Rect(sx, 0, 1, size.Y), GridColor);
            }
            for (int y = (int)MathF.Floor(w0.Y / th); y <= (int)MathF.Ceiling(w1.Y / th); y++)
            {
                float sy = MathF.Round(vp.WorldToScreen(origin + new Vector2(0, y * th)).Y);
                b.FillRect(new Rect(0, sy, size.X, 1), GridColor);
            }
        }

        // Used area of the layer.
        var used = node.Map.GetUsedCellBounds();
        if (!used.IsEmpty) b.DrawRect(CellRect(vp, node, used.X, used.Y, used.Width, used.Height), new Color(94, 230, 208, 120));

        if (!_hasHover) return;
        var brush = state.Brush;
        var stamp = state.Stamp;
        if (_stroke == null && brush is TileBrush.Pencil or TileBrush.Rectangle or TileBrush.Line or TileBrush.Fill)
        {
            // Ghost of the stamp under the cursor.
            for (int j = 0; j < stamp.Height; j++)
            for (int i = 0; i < stamp.Width; i++)
            {
                ushort id = stamp.Ids[j * stamp.Width + i];
                if (node.Map.TileSet.Get(id) is not { } def) continue;
                b.Draw(def.Region, CellRect(vp, node, _hover.X + i, _hover.Y + j, 1, 1), new Color(255, 255, 255, 150));
            }
        }
        var (cw, ch) = brush is TileBrush.Pencil or TileBrush.Eraser ? (stamp.Width, stamp.Height) : (1, 1);
        var color = brush == TileBrush.Eraser ? Coral : brush == TileBrush.Picker ? Cyan : Amber;
        var r = CellRect(vp, node, _hover.X, _hover.Y, cw, ch);
        b.DrawRect(r, color, 2);
        string label = $"{_hover.X},{_hover.Y}  {node.Name} · {brush}";
        if (brush == TileBrush.Terrain && node.Terrains.Count > 0) label += " · " + node.Terrains[Math.Clamp(state.TerrainIndex, 0, node.Terrains.Count - 1)].Name;
        var ts = BitmapFont.Default.MeasureString(label);
        var at = new Vector2(MathF.Round(r.X), MathF.Round(r.Bottom) + 5);
        b.FillRect(new Rect(at.X, at.Y, ts.X + 8, ts.Y + 4), new Color(16, 13, 36, 220));
        b.DrawString(label, at + new Vector2(4, 2), color);
    }

    private static Rect CellRect(IEditorViewport vp, TileMapNode node, int x, int y, int w, int h)
    {
        var a = vp.WorldToScreen(node.GlobalPosition + new Vector2(x * node.Map.TileWidth, y * node.Map.TileHeight));
        var c = vp.WorldToScreen(node.GlobalPosition + new Vector2((x + w) * node.Map.TileWidth, (y + h) * node.Map.TileHeight));
        return new Rect(MathF.Round(a.X), MathF.Round(a.Y), MathF.Round(c.X - a.X), MathF.Round(c.Y - a.Y));
    }
}
