using Blitz.Net.Assets;
using Blitz.Net.Diagnostics;
using Blitz.Net.Scene;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding.Plugins;

/// <summary>
/// The <see cref="IModPluginLoader"/> for <see cref="ModManager"/>: loads a mod's <c>entryPoints.plugin</c> assembly
/// into a collectible context and runs its <see cref="IGamePlugin"/>s. Install it with
/// <see cref="PluginModManagerExtensions.UseAssemblyPlugins"/>.
/// <para><b>Trust:</b> .NET cannot sandbox an assembly. A plugin can do anything the game process can (files, network,
/// reflection), so only load plugins from sources the player trusts, and consider requiring signatures
/// (<see cref="ModSignaturePolicy.RequireSignatures"/>). Scripted mods are the sandboxed alternative.</para>
/// <para><b>Platforms:</b> JIT only. In Native AOT builds and the browser <see cref="IsSupported"/> is false and plugin
/// mods fail with <see cref="ModCodes.PluginUnsupported"/>.</para>
/// </summary>
public sealed class AssemblyPluginLoader : IModPluginLoader
{
    /// <inheritdoc/>
    public bool IsSupported => PluginHost.IsSupported;

    /// <summary>Plugins currently loaded, by mod id.</summary>
    public IReadOnlyDictionary<string, AssemblyPluginHandle> Loaded => _loaded;
    private readonly Dictionary<string, AssemblyPluginHandle> _loaded = new(StringComparer.Ordinal);

    /// <summary>Weak references to contexts unloaded so far (diagnostics: they should all die).</summary>
    public List<WeakReference> UnloadedContexts { get; } = [];

    /// <inheritdoc/>
    public IModPluginHandle Load(ModHostContext context)
    {
        var mod = context.Mod;
        var path = mod.Manifest.EntryPoints.Plugin ?? throw new InvalidOperationException($"Mod '{mod.Id}' has no plugin entry point.");
        var loaded = PluginHost.LoadFromMod<IGamePlugin>(mod.Source, path, mod.Manifest.EntryPoints.PluginType, "mod:" + mod.Id);
        var handle = new AssemblyPluginHandle(this, loaded, new PluginContext(context));
        try
        {
            foreach (var p in loaded.Instances) p.OnLoad(handle.Context);
        }
        catch
        {
            handle.Context.RunCleanups();
            loaded.Unload();
            throw;
        }
        _loaded[mod.Id] = handle;
        return handle;
    }

    internal void Forget(AssemblyPluginHandle handle)
    {
        foreach (var (k, v) in _loaded.ToArray()) if (v == handle) _loaded.Remove(k);
        UnloadedContexts.Add(handle.Plugin.ContextReference);
    }
}

/// <summary>A loaded mod plugin.</summary>
public sealed class AssemblyPluginHandle : IModPluginHandle
{
    private readonly AssemblyPluginLoader _owner;
    private bool _enabled, _unloaded;

    internal AssemblyPluginHandle(AssemblyPluginLoader owner, LoadedPlugin<IGamePlugin> plugin, PluginContext context)
    {
        _owner = owner; Plugin = plugin; Context = context;
    }

    /// <summary>The loaded assembly and instances.</summary>
    public LoadedPlugin<IGamePlugin> Plugin { get; }
    internal PluginContext Context { get; }
    /// <inheritdoc/>
    public string Description => $"{Plugin.AssemblyName}: {Plugin.Instances.Count} plugin(s)";

    /// <inheritdoc/>
    public void Enable()
    {
        if (_enabled || _unloaded) return;
        foreach (var p in Plugin.Instances) p.OnEnable();
        _enabled = true;
    }

    /// <inheritdoc/>
    public void Disable()
    {
        if (!_enabled || _unloaded) return;
        _enabled = false;
        foreach (var p in Plugin.Instances) p.OnDisable();
    }

    /// <inheritdoc/>
    public void Unload()
    {
        if (_unloaded) return;
        Disable();
        _unloaded = true;
        try
        {
            foreach (var p in Plugin.Instances) p.OnUnload();
        }
        finally
        {
            Context.RunCleanups();
            Plugin.Unload();
            _owner.Forget(this);
        }
    }
}

internal sealed class PluginContext(ModHostContext host) : IPluginContext
{
    private readonly List<Action> _cleanups = [];

    public ModInfo Mod => host.Mod;
    public ModManager Manager => host.Manager;
    public Game? Game => host.Game;
    public SceneTree? Scene => host.Scene;
    public AssetManager? Assets => host.Assets;

    public void RegisterModApiNode(INodeDefinition definition, string? permission = null)
    {
        ModApi.Register(definition, permission);
        var id = definition.Info.TypeId;
        _cleanups.Add(() => ModApi.Unregister(id));
    }

    public void OnUnload(Action cleanup) => _cleanups.Add(cleanup);

    public void Log(string message) => Diagnostics.Log.Info($"[{host.Mod.Id}] {message}", "mods");

    internal void RunCleanups()
    {
        for (int i = _cleanups.Count - 1; i >= 0; i--)
        {
            try { _cleanups[i](); }
            catch (Exception ex) { Diagnostics.Log.Warn($"[{host.Mod.Id}] plugin cleanup threw: {ex.Message}", "mods"); }
        }
        _cleanups.Clear();
    }
}

/// <summary>Wires assembly plugins into a <see cref="ModManager"/>.</summary>
public static class PluginModManagerExtensions
{
    /// <summary>Sets <see cref="ModManager.PluginLoader"/> to a new <see cref="AssemblyPluginLoader"/> (only where supported).</summary>
    public static ModManager UseAssemblyPlugins(this ModManager manager)
    {
        if (PluginHost.IsSupported) manager.PluginLoader = new AssemblyPluginLoader();
        return manager;
    }
}

/// <summary>
/// Loads editor extensions shipped as mods (<c>entryPoints.editorPlugin</c>) with the same collectible loader. Generic
/// over the plugin interface so this assembly does not depend on the editor; the editor calls, for example:
/// <code>
/// var loaded = EditorExtensionLoader.LoadFromFolder&lt;IEditorPlugin&gt;(Path.Combine(project, "mods"), EditorPlugins.Register);
/// // later: foreach (var p in loaded) { foreach (var i in p.Instances) EditorPlugins.Unregister(i); p.Unload(); }
/// </code>
/// The editor's own assemblies (Blitz.Net.*, Avalonia) are shared, so the interface types match.
/// </summary>
public static class EditorExtensionLoader
{
    /// <summary>Loads the editor plugin of every mod in <paramref name="modsFolder"/> that declares one, and passes each instance to <paramref name="register"/>.</summary>
    public static IReadOnlyList<LoadedPlugin<TPlugin>> LoadFromFolder<TPlugin>(string modsFolder, Action<TPlugin> register, List<ModDiagnostic>? diagnostics = null) where TPlugin : class
    {
        diagnostics ??= [];
        var candidates = new FolderModProvider(modsFolder).DiscoverAsync(diagnostics).GetAwaiter().GetResult();
        return Load(candidates, register, diagnostics);
    }

    /// <summary>Loads the editor plugins of the given mods. Failures are reported, not thrown.</summary>
    public static IReadOnlyList<LoadedPlugin<TPlugin>> Load<TPlugin>(IEnumerable<ModCandidate> mods, Action<TPlugin> register, List<ModDiagnostic> diagnostics) where TPlugin : class
    {
        var result = new List<LoadedPlugin<TPlugin>>();
        foreach (var c in mods)
        {
            if (c.Manifest.EntryPoints.EditorPlugin is not { } path) continue;
            try
            {
                var loaded = PluginHost.LoadFromMod<TPlugin>(c.Source, path, null, "editor:" + c.Manifest.Id);
                foreach (var i in loaded.Instances) register(i);
                result.Add(loaded);
            }
            catch (Exception ex)
            {
                diagnostics.Add(new ModDiagnostic(ModSeverity.Error, ModCodes.PluginFailed, c.Manifest.Id, $"editor plugin '{path}' failed to load: {ex.Message}"));
            }
        }
        return result;
    }
}
