using System.Numerics;
using Avalonia.Controls;
using Blitz.Net.Graphics;
using Blitz.Net.Scene;

namespace Blitz.Net.Editor;

/// <summary>The four dock areas of the editor window.</summary>
public enum DockArea
{
    /// <summary>Left column: scene tree, asset browser.</summary>
    Left,
    /// <summary>Centre: viewport, game view, document-like panels (timelines, graphs).</summary>
    Center,
    /// <summary>Right column: inspector.</summary>
    Right,
    /// <summary>Bottom strip: console, profiler, frame debugger.</summary>
    Bottom,
}

/// <summary>
/// A dockable panel. The editor calls <see cref="CreateControl"/> once, the first time the panel is shown, and
/// keeps the control alive while it moves between dock areas. Register with <see cref="EditorPlugins.Register(IEditorPanel)"/>.
/// </summary>
public interface IEditorPanel
{
    /// <summary>Stable id, used in the saved layout (for example "tilemap.palette").</summary>
    string Id { get; }
    /// <summary>Tab title.</summary>
    string Title { get; }
    /// <summary>Where the panel docks the first time (the user can move it; the layout file remembers).</summary>
    DockArea DefaultDock { get; }
    /// <summary>Builds the panel's UI. Subscribe to <see cref="EditorContext"/> events here.</summary>
    Control CreateControl(EditorContext context);
}

/// <summary>Mouse button that triggered a <see cref="ToolPointer"/> event.</summary>
public enum ToolButton : byte { None, Left, Middle, Right }

/// <summary>Keyboard modifiers held during a pointer event.</summary>
[Flags]
public enum ToolModifiers : byte { None = 0, Shift = 1, Control = 2, Alt = 4 }

/// <summary>A pointer event in the scene viewport, in both screen (viewport pixel) and world coordinates.</summary>
public readonly record struct ToolPointer(Vector2 Screen, Vector2 World, ToolButton Button, ToolModifiers Modifiers, int ClickCount = 1)
{
    public bool Shift => (Modifiers & ToolModifiers.Shift) != 0;
    public bool Control => (Modifiers & ToolModifiers.Control) != 0;
    public bool Alt => (Modifiers & ToolModifiers.Alt) != 0;
}

/// <summary>
/// A viewport tool (select, move, tile brush, bone pose...). Exactly one tool is active. The viewport routes
/// left/right pointer events to it (middle button and space-drag always pan the camera) and calls
/// <see cref="DrawOverlay"/> every frame after the scene is drawn.
/// </summary>
public interface IEditorTool
{
    string Id { get; }
    string Title { get; }
    /// <summary>Single key that activates the tool (for example "W"), or null.</summary>
    string? Shortcut { get; }
    /// <summary>SVG path data for the toolbar icon (24×24 box), or null for a text button.</summary>
    string? IconPath { get; }
    void Activate(EditorContext context);
    void Deactivate(EditorContext context);
    /// <summary>Return true when the event was consumed.</summary>
    bool OnPointerPressed(EditorContext context, in ToolPointer pointer);
    bool OnPointerMoved(EditorContext context, in ToolPointer pointer);
    bool OnPointerReleased(EditorContext context, in ToolPointer pointer);
    /// <summary>
    /// Draws handles in screen space. The batch targets the viewport framebuffer with an identity transform; use
    /// <see cref="IEditorViewport.WorldToScreen"/> to place things.
    /// </summary>
    void DrawOverlay(EditorContext context, SpriteBatch batch);
}

/// <summary>
/// Adds UI to the inspector for nodes it recognises (a TileMap palette, an animation preview...). Extensions are
/// shown above the generic property list, ordered by <see cref="Order"/>.
/// </summary>
public interface IInspectorExtension
{
    bool CanInspect(Node node);
    /// <summary>Lower comes first.</summary>
    int Order => 0;
    /// <summary>When true for a node, the generic property list is hidden.</summary>
    bool ReplacesDefault => false;
    /// <summary>Builds the editor for <paramref name="node"/>. Edits should go through <see cref="EditorContext.Execute"/>.</summary>
    Control CreateEditor(Node node, EditorContext context);
}

/// <summary>A plugin bundle: registers panels, tools, inspectors and node types in one place.</summary>
public interface IEditorPlugin
{
    string Name { get; }
    /// <summary>Called once when the editor starts (or immediately if it already has).</summary>
    void Initialize(EditorContext context);
}

/// <summary>
/// The editor's extension registry. Register before or after the main window opens; the window listens to
/// <see cref="Changed"/> and adds new panels and tools live.
/// <code>
/// EditorPlugins.Register(new TilePalettePanel());
/// EditorPlugins.Register(new TileBrushTool());
/// EditorPlugins.Register(new TileMapInspector());
/// </code>
/// </summary>
public static class EditorPlugins
{
    private static readonly List<IEditorPanel> PanelList = [];
    private static readonly List<IEditorTool> ToolList = [];
    private static readonly List<IInspectorExtension> InspectorList = [];
    private static readonly List<IEditorPlugin> PluginList = [];
    private static EditorContext? _context;

    public static IReadOnlyList<IEditorPanel> Panels => PanelList;
    public static IReadOnlyList<IEditorTool> Tools => ToolList;
    public static IReadOnlyList<IInspectorExtension> Inspectors => InspectorList;
    public static IReadOnlyList<IEditorPlugin> Plugins => PluginList;

    /// <summary>Raised after anything is registered or removed.</summary>
    public static event Action? Changed;

    public static void Register(IEditorPanel panel)
    {
        PanelList.RemoveAll(p => p.Id == panel.Id);
        PanelList.Add(panel);
        Changed?.Invoke();
    }

    public static void Register(IEditorTool tool)
    {
        ToolList.RemoveAll(t => t.Id == tool.Id);
        ToolList.Add(tool);
        Changed?.Invoke();
    }

    public static void Register(IInspectorExtension inspector)
    {
        InspectorList.Add(inspector);
        InspectorList.Sort((a, b) => a.Order.CompareTo(b.Order));
        Changed?.Invoke();
    }

    public static void Register(IEditorPlugin plugin)
    {
        PluginList.Add(plugin);
        if (_context != null) plugin.Initialize(_context);
        Changed?.Invoke();
    }

    public static bool Unregister(object extension)
    {
        bool removed = extension switch
        {
            IEditorPanel p => PanelList.Remove(p),
            IEditorTool t => ToolList.Remove(t),
            IInspectorExtension i => InspectorList.Remove(i),
            IEditorPlugin g => PluginList.Remove(g),
            _ => false,
        };
        if (removed) Changed?.Invoke();
        return removed;
    }

    public static IEditorTool? FindTool(string id) => ToolList.Find(t => t.Id == id);
    public static IEditorPanel? FindPanel(string id) => PanelList.Find(p => p.Id == id);

    /// <summary>Called by the editor host once its context exists; initializes plugins registered so far.</summary>
    public static void Attach(EditorContext context)
    {
        _context = context;
        foreach (var p in PluginList.ToArray()) p.Initialize(context);
    }
}
