using Blitz.Net.Assets;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding.Plugins;

/// <summary>
/// A plugin in a mod's assembly: trusted C# code with the game's full rights. The loader creates one instance per
/// public, non-abstract implementing type (with a parameterless constructor) and drives the lifecycle:
/// <list type="number">
/// <item><see cref="OnLoad"/>: once, after the assembly loads and mod content is mounted. Register things here.</item>
/// <item><see cref="OnEnable"/>: the mod becomes active.</item>
/// <item><see cref="OnDisable"/>: the mod is turned off or reloaded.</item>
/// <item><see cref="OnUnload"/>: last call before the assembly is unloaded. Drop every reference the game holds to
/// your objects (events, statics, caches), or the load context cannot be collected.</item>
/// </list>
/// </summary>
public interface IGamePlugin
{
    /// <summary>Called once after loading.</summary>
    void OnLoad(IPluginContext context);
    /// <summary>Called when the mod becomes active.</summary>
    void OnEnable();
    /// <summary>Called when the mod is deactivated.</summary>
    void OnDisable();
    /// <summary>Called before the assembly unloads.</summary>
    void OnUnload();
}

/// <summary>Services for a plugin. Registrations made through it are undone automatically on unload.</summary>
public interface IPluginContext
{
    /// <summary>The mod the plugin belongs to.</summary>
    ModInfo Mod { get; }
    /// <summary>The manager.</summary>
    ModManager Manager { get; }
    /// <summary>The running game, if any.</summary>
    Game? Game { get; }
    /// <summary>The scene tree, if any.</summary>
    SceneTree? Scene { get; }
    /// <summary>The asset manager with mods mounted, if any.</summary>
    AssetManager? Assets { get; }

    /// <summary>
    /// Exposes a visual-script node to scripted mods (see <see cref="ModApi.Register"/>); it is unregistered when the
    /// plugin unloads, which also releases the delegate so the load context can be collected.
    /// </summary>
    void RegisterModApiNode(INodeDefinition definition, string? permission = null);

    /// <summary>Runs <paramref name="cleanup"/> on unload (after <see cref="IGamePlugin.OnUnload"/>), in reverse order of registration.</summary>
    void OnUnload(Action cleanup);

    /// <summary>Writes to the engine log under the "mods" category.</summary>
    void Log(string message);
}
