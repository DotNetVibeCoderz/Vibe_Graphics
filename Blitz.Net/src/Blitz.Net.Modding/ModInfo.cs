using Blitz.Net.Assets;
using Blitz.Net.Scene;

namespace Blitz.Net.Modding;

/// <summary>Where a mod stands after the last <see cref="ModManager.Apply"/>.</summary>
public enum ModState : byte
{
    /// <summary>Discovered, not enabled.</summary>
    Disabled,
    /// <summary>Enabled, waiting for <see cref="ModManager.Apply"/>.</summary>
    Pending,
    /// <summary>Loaded: content mounted, scripts and plugin running.</summary>
    Active,
    /// <summary>Enabled but could not load (see its diagnostics).</summary>
    Failed,
    /// <summary>Loaded, then disabled at run time for a fault or an exceeded budget.</summary>
    Faulted,
}

/// <summary>One discovered mod and its live state.</summary>
public sealed class ModInfo
{
    internal ModInfo(ModCandidate candidate) { Candidate = candidate; }

    /// <summary>What the provider found.</summary>
    public ModCandidate Candidate { get; internal set; }
    /// <summary>The manifest.</summary>
    public ModManifest Manifest => Candidate.Manifest;
    /// <summary>The id.</summary>
    public string Id => Candidate.Manifest.Id;
    /// <summary>The files.</summary>
    public IModContentSource Source => Candidate.Source;
    /// <summary>Where it came from.</summary>
    public ModOrigin Origin => Candidate.Origin;
    /// <summary>True when the user enabled it.</summary>
    public bool Enabled { get; internal set; }
    /// <summary>Live state.</summary>
    public ModState State { get; internal set; }
    /// <summary>Findings about this mod from the last apply (and faults since).</summary>
    public List<ModDiagnostic> Diagnostics { get; } = [];
    /// <summary>The signature check, once applied.</summary>
    public ModSignatureResult? Signature { get; internal set; }
    /// <summary>Permissions granted (requested ∩ grantable).</summary>
    public IReadOnlySet<string> Granted { get; internal set; } = new HashSet<string>();
    /// <summary>The script sandbox, when the mod has scripts and is active.</summary>
    public ModSandbox? Sandbox { get; internal set; }
    /// <summary>The loaded plugin, when the mod has one and is active.</summary>
    public IModPluginHandle? Plugin { get; internal set; }
    /// <summary>Position in the resolved load order (-1 when not loaded).</summary>
    public int LoadIndex { get; internal set; } = -1;
    /// <summary>
    /// The fault that last disabled the mod at run time, kept across <see cref="ModManager.Apply"/> so a UI can say why a
    /// mod is off; cleared when the user enables it again.
    /// </summary>
    public ModDiagnostic? LastFault { get; internal set; }
    /// <summary>The first error, if any (for one-line UI).</summary>
    public ModDiagnostic? FirstError => Diagnostics.FirstOrDefault(d => d.IsError);
    internal Dictionary<string, DateTime?>? Stamps;

    /// <inheritdoc/>
    public override string ToString() => $"{Manifest} [{State}]";
}

/// <summary>What a plugin is given when it loads.</summary>
/// <param name="Manager">The mod manager.</param>
/// <param name="Mod">The plugin's mod.</param>
/// <param name="Game">The running game, if any.</param>
/// <param name="Scene">The scene tree, if any.</param>
/// <param name="Assets">The asset manager (with mods mounted), if any.</param>
public sealed record ModHostContext(ModManager Manager, ModInfo Mod, Game? Game, SceneTree? Scene, AssetManager? Assets);

/// <summary>A loaded assembly plugin (implemented by Blitz.Net.Modding.Plugins).</summary>
public interface IModPluginHandle
{
    /// <summary>Display text ("MyMod.dll: 2 plugins").</summary>
    string Description { get; }
    /// <summary>Calls OnEnable.</summary>
    void Enable();
    /// <summary>Calls OnDisable.</summary>
    void Disable();
    /// <summary>Calls OnUnload and unloads the assembly load context.</summary>
    void Unload();
}

/// <summary>
/// Loads assembly plugins for <see cref="ModManager"/>. The modding core stays Native AOT safe by not loading
/// assemblies itself; <c>Blitz.Net.Modding.Plugins</c> provides the JIT-only implementation.
/// </summary>
public interface IModPluginLoader
{
    /// <summary>False on platforms that cannot load assemblies (Native AOT, the browser).</summary>
    bool IsSupported { get; }
    /// <summary>Loads and initializes (OnLoad) the mod's plugin; throws on failure.</summary>
    IModPluginHandle Load(ModHostContext context);
}
