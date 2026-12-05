using System.Text;
using Blitz.Net.Assets;
using Blitz.Net.Diagnostics;
using Blitz.Net.ModIo;
using Blitz.Net.Scene;
using Blitz.Net.Steam;
using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding;

/// <summary>Signature requirements.</summary>
public sealed class ModSignaturePolicy
{
    /// <summary>When true, only mods signed by a trusted key load (unsigned, untrusted and unverifiable mods fail).</summary>
    public bool RequireSignatures { get; set; }
    /// <summary>Trusted signers: base64 public keys or fingerprints (<see cref="ModSigningKey.Fingerprint"/>).</summary>
    public HashSet<string> TrustedKeys { get; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Discovers, orders, loads and supervises mods.
/// <list type="number">
/// <item>Add providers (local folders, embedded mods, Steam Workshop, mod.io) and call <see cref="DiscoverAsync"/>.</item>
/// <item>Let the player enable, disable and reorder mods (<see cref="SetEnabled"/>, <see cref="Move"/>); the list is
/// persisted through <see cref="SettingsStore"/>.</item>
/// <item><see cref="Apply"/> resolves dependencies and load order, verifies signatures and permissions, mounts mod
/// content in the <see cref="FileSystem"/> in front of the game's assets, starts sandboxed scripts and loads plugins.</item>
/// <item>Call <see cref="Update"/> every frame: it handles mods that faulted and, with <see cref="HotReload"/>, reloads
/// changed content and scripts.</item>
/// </list>
/// </summary>
public sealed class ModManager : IDisposable
{
    private readonly List<IModProvider> _providers = [];
    private readonly List<ModInfo> _mods = [];
    private readonly List<ModDiagnostic> _discovery = [];
    private ModSettings? _settings;
    private AssetManager? _assets;
    private SceneTree? _scene;
    private Game? _game;
    private bool _pendingRebuild, _mounted;
    private float _hotReloadTimer;

    /// <summary>Creates a manager for the given game environment.</summary>
    public ModManager(ModEnvironment? environment = null)
    {
        Environment = environment ?? new ModEnvironment();
        // Mod scripts are sandboxed; a game script replaced through the VFS would run with the game's full trust.
        FileSystem.Rules.Add(new ModFileRule("**/*" + VsRuntime.Extension, ModFileMode.Locked));
    }

    /// <summary>The game mods are checked against.</summary>
    public ModEnvironment Environment { get; }
    /// <summary>Permissions and budgets of scripted mods.</summary>
    public ModSandboxPolicy Policy { get; } = new();
    /// <summary>Signature requirements.</summary>
    public ModSignaturePolicy Signatures { get; } = new();
    /// <summary>The virtual file system holding active mods' content.</summary>
    public ModFileSystem FileSystem { get; } = new();
    /// <summary>Loads assembly plugins; null (the default, and always in Native AOT) means plugin mods fail with <see cref="ModCodes.PluginUnsupported"/>.</summary>
    public IModPluginLoader? PluginLoader { get; set; }
    /// <summary>Where the user's mod list is persisted (null: not persisted).</summary>
    public IModSettingsStore? SettingsStore { get; set; }
    /// <summary>Whether newly discovered mods start enabled (default true, like subscribing on the Workshop).</summary>
    public bool EnableNewMods { get; set; } = true;
    /// <summary>
    /// When true (default), a mod that faults at run time is also switched off in the user's list (and the list saved),
    /// so it stays off until the player enables it again; <see cref="ModInfo.LastFault"/> keeps the reason. When false
    /// it stays enabled and the next <see cref="Apply"/> tries it again.
    /// </summary>
    public bool DisableFaultedMods { get; set; } = true;
    /// <summary>Poll mod files for changes in <see cref="Update"/> (development).</summary>
    public bool HotReload { get; set; }
    /// <summary>Seconds between hot reload polls.</summary>
    public float HotReloadInterval { get; set; } = 0.5f;
    /// <summary>Where mod sandboxes are added (default: the scene root).</summary>
    public Node? ScriptParent { get; set; }

    /// <summary>Every discovered mod, in the user's order.</summary>
    public IReadOnlyList<ModInfo> Mods => _mods;
    /// <summary>Loaded mods in load order.</summary>
    public IReadOnlyList<ModInfo> LoadOrder => _mods.Where(m => m.State == ModState.Active && m.LoadIndex >= 0).OrderBy(m => m.LoadIndex).ToArray();
    /// <summary>Files replaced by more than one active mod.</summary>
    public IReadOnlyList<ModFileConflict> Conflicts => FileSystem.Conflicts;
    /// <summary>Discovery findings plus every mod's findings.</summary>
    public IReadOnlyList<ModDiagnostic> Diagnostics => _discovery.Concat(_mods.SelectMany(m => m.Diagnostics)).Distinct().ToArray();

    /// <summary>Raised after <see cref="Apply"/>.</summary>
    public event Action<ModManager>? Applied;
    /// <summary>Raised when a running mod is disabled for a fault (from inside the frame that faulted).</summary>
    public event Action<ModInfo, ModDiagnostic>? ModFaulted;
    /// <summary>Raised after hot reload, with the mod and the changed files.</summary>
    public event Action<ModInfo, IReadOnlyList<string>>? Reloaded;

    // ------------------------------------------------------------------ setup

    /// <summary>Uses the game's assets and scene (call again after changing <see cref="Game.Scene"/>).</summary>
    public ModManager Attach(Game game) { _game = game; return Attach(game.Scene, game.Assets); }

    /// <summary>Uses an asset manager (mods are mounted into it) and a scene tree (mod scripts run in it).</summary>
    public ModManager Attach(SceneTree? scene, AssetManager? assets)
    {
        if (_assets != null && _assets != assets && _mounted) { FileSystem.Unmount(_assets); _mounted = false; }
        _scene = scene; _assets = assets;
        return this;
    }

    /// <summary>Adds a provider.</summary>
    public ModManager AddProvider(IModProvider provider) { _providers.Add(provider); return this; }
    /// <summary>Adds a folder of mods (subfolders with mod.json and .blitzmod packages).</summary>
    public ModManager AddFolder(string folder) => AddProvider(new FolderModProvider(folder));
    /// <summary>Adds mods embedded in an assembly (see <see cref="MemoryModSource.FromEmbeddedResources"/>).</summary>
    public ModManager AddEmbedded(System.Reflection.Assembly assembly, string prefix = "Mods/") => AddProvider(SourceModProvider.FromEmbedded(assembly, prefix));
    /// <summary>Adds subscribed, installed Steam Workshop items.</summary>
    public ModManager AddSteamWorkshop(ISteamPlatform steam) => AddProvider(new SteamWorkshopModProvider(steam));
    /// <summary>Adds the user's mod.io subscriptions, cached in <paramref name="cacheFolder"/>.</summary>
    public ModManager AddModIo(ModIoClient client, string cacheFolder, bool autoUpdate = true) => AddProvider(new ModIoModProvider(client, cacheFolder) { AutoUpdate = autoUpdate });
    /// <summary>Adds one mod from any content source.</summary>
    public ModManager AddSource(IModContentSource source, ModOrigin origin = ModOrigin.Memory) => AddProvider(new SourceModProvider().Add(source, origin));

    // ------------------------------------------------------------------ discovery and the user's list

    /// <summary>
    /// Asks every provider for mods. Known mods keep their state; new ones are placed by the saved settings, else
    /// appended (enabled when <see cref="EnableNewMods"/>). Does not load anything: call <see cref="Apply"/>.
    /// </summary>
    public async Task DiscoverAsync(CancellationToken cancellationToken = default)
    {
        _settings ??= LoadSettings();
        _discovery.Clear();
        var found = new List<ModCandidate>();
        foreach (var p in _providers)
        {
            try { found.AddRange(await p.DiscoverAsync(_discovery, cancellationToken).ConfigureAwait(false)); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _discovery.Add(ModDiagnostic.Error(ModCodes.SourceFailed, null, $"{p.Name}: {ex.Message}"));
            }
        }
        var previous = _mods.ToList();
        _mods.Clear();
        foreach (var c in found)
        {
            var existing = previous.FirstOrDefault(m => m.Id == c.Manifest.Id && m.Candidate.Location == c.Location);
            if (existing != null) { existing.Candidate = c; _mods.Add(existing); continue; }
            var info = new ModInfo(c);
            int saved = _settings.Entries.FindIndex(e => e.Id == c.Manifest.Id);
            info.Enabled = saved >= 0 ? _settings.Entries[saved].Enabled : EnableNewMods;
            info.State = info.Enabled ? ModState.Pending : ModState.Disabled;
            _mods.Add(info);
        }
        // Order: previously known order first, then saved settings order, then discovery order.
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var m in previous) rank.TryAdd(m.Id, rank.Count);
        foreach (var (id, _) in _settings.Entries) rank.TryAdd(id, rank.Count);
        int Rank(ModInfo m) => rank.TryGetValue(m.Id, out var r) ? r : int.MaxValue;
        var ordered = _mods.Select((m, i) => (m, i)).OrderBy(x => Rank(x.m)).ThenBy(x => x.i).Select(x => x.m).ToList();
        _mods.Clear();
        _mods.AddRange(ordered);
        foreach (var gone in previous.Except(_mods)) StopMod(gone);
    }

    /// <summary>Synchronous discovery for providers that complete immediately (folders, embedded; the browser).</summary>
    public void Discover() => DiscoverAsync().GetAwaiter().GetResult();

    /// <summary>The first mod with this id, or null.</summary>
    public ModInfo? Get(string id) => _mods.FirstOrDefault(m => m.Id == id);

    /// <summary>Enables or disables a mod (every copy with that id). Takes effect on the next <see cref="Apply"/>.</summary>
    public void SetEnabled(string id, bool enabled)
    {
        foreach (var m in _mods.Where(m => m.Id == id))
        {
            m.Enabled = enabled;
            if (enabled) m.LastFault = null;
            if (m.State is ModState.Disabled or ModState.Pending) m.State = enabled ? ModState.Pending : ModState.Disabled;
        }
        SaveSettings();
    }

    /// <summary>True when the mod is enabled.</summary>
    public bool IsEnabled(string id) => Get(id)?.Enabled == true;

    /// <summary>Moves a mod in the user's order (it only matters where dependencies and hints leave a choice).</summary>
    public void Move(string id, int newIndex)
    {
        var items = _mods.Where(m => m.Id == id).ToList();
        if (items.Count == 0) return;
        foreach (var m in items) _mods.Remove(m);
        _mods.InsertRange(Math.Clamp(newIndex, 0, _mods.Count), items);
        SaveSettings();
    }

    /// <summary>Sets the user's order; ids not listed keep their relative order after the listed ones.</summary>
    public void SetOrder(IEnumerable<string> ids)
    {
        var list = ids.ToList();
        var ordered = _mods.OrderBy(m => { int i = list.IndexOf(m.Id); return i < 0 ? int.MaxValue : i; }).ToList();
        _mods.Clear();
        _mods.AddRange(ordered);
        SaveSettings();
    }

    /// <summary>Writes the user's list to <see cref="SettingsStore"/>.</summary>
    public void SaveSettings()
    {
        var s = new ModSettings();
        foreach (var m in _mods) if (s.Entries.All(e => e.Id != m.Id)) s.Entries.Add((m.Id, m.Enabled));
        // Keep entries of mods that are not installed right now (an unplugged drive should not lose the order).
        if (_settings != null) foreach (var e in _settings.Entries) if (s.Entries.All(x => x.Id != e.Id)) s.Entries.Add(e);
        _settings = s;
        SettingsStore?.Save(s.ToJson());
    }

    private ModSettings LoadSettings() => ModSettings.Parse(SettingsStore?.Load());

    // ------------------------------------------------------------------ apply

    /// <summary>
    /// (Re)loads the enabled mods: stops what runs, resolves dependencies and order, checks signatures, permissions and
    /// scripts, mounts content, loads plugins and starts scripts. Mods that fail are reported and skipped, never thrown.
    /// </summary>
    public void Apply()
    {
        StopAll();
        foreach (var m in _mods)
        {
            m.Diagnostics.Clear();
            m.State = m.Enabled ? ModState.Pending : ModState.Disabled;
            m.LoadIndex = -1;
            m.Signature = null;
            m.Granted = new HashSet<string>();
        }
        var enabled = _mods.Where(m => m.Enabled).ToList();
        var resolution = ModResolver.Resolve(enabled.Select(m => m.Manifest), Environment, _mods.Select(m => m.Id).ToList());
        foreach (var d in resolution.Diagnostics)
            foreach (var m in enabled.Where(m => m.Id == d.ModId)) m.Diagnostics.Add(d);

        var chosen = resolution.LoadOrder.Select(man => enabled.First(m => ReferenceEquals(m.Manifest, man))).ToList();
        foreach (var m in enabled)
            if (!chosen.Contains(m)) m.State = ModState.Failed;

        var failed = new HashSet<string>(resolution.Failed, StringComparer.Ordinal);
        var active = new List<ModInfo>();
        var scripts = new Dictionary<ModInfo, List<(string Path, VsDocument Doc)>>();
        foreach (var m in chosen)
        {
            if (DependsOnFailed(m, failed, out var dep))
            {
                Fail(m, ModCodes.DependencyFailed, $"depends on '{dep}', which cannot load.");
                failed.Add(m.Id);
                continue;
            }
            var docs = new List<(string, VsDocument)>();
            if (!Check(m, docs)) { m.State = ModState.Failed; failed.Add(m.Id); continue; }
            scripts[m] = docs;
            active.Add(m);
        }

        MountLayers(active);

        // Plugins (trusted code) load in order once content is mounted; a failing plugin fails its dependents.
        foreach (var m in active.ToList())
        {
            if (DependsOnFailed(m, failed, out var dep))
            {
                Fail(m, ModCodes.DependencyFailed, $"depends on '{dep}', which cannot load.");
                failed.Add(m.Id); active.Remove(m);
                continue;
            }
            if (m.Manifest.EntryPoints.Plugin == null) continue;
            try
            {
                var handle = PluginLoader!.Load(new ModHostContext(this, m, _game, _scene, _assets));
                handle.Enable();
                m.Plugin = handle;
            }
            catch (Exception ex)
            {
                Fail(m, ModCodes.PluginFailed, $"plugin '{m.Manifest.EntryPoints.Plugin}' failed to load: {ex.GetType().Name}: {ex.Message}");
                failed.Add(m.Id); active.Remove(m);
            }
        }
        if (active.Count != FileSystem.Layers.Count) MountLayers(active);

        for (int i = 0; i < active.Count; i++)
        {
            var m = active[i];
            m.State = ModState.Active;
            m.LoadIndex = i;
            if (scripts[m].Count > 0) StartScripts(m, scripts[m]);
            m.Stamps = Snapshot(m.Source);
        }
        foreach (var m in _mods.Where(m => m.Enabled && m.State == ModState.Pending)) m.State = ModState.Failed;
        Applied?.Invoke(this);
    }

    private static bool DependsOnFailed(ModInfo m, HashSet<string> failed, out string? dep)
    {
        dep = m.Manifest.Dependencies.FirstOrDefault(d => failed.Contains(d.Id))?.Id;
        return dep != null;
    }

    private static void Fail(ModInfo m, string code, string message)
    {
        m.Diagnostics.Add(ModDiagnostic.Error(code, m.Id, message));
        m.State = ModState.Failed;
    }

    /// <summary>Signature, permissions, content and script checks of one mod. Appends diagnostics; false when it must not load.</summary>
    private bool Check(ModInfo m, List<(string, VsDocument)> docs)
    {
        var diags = m.Diagnostics;
        int before = diags.Count(d => d.IsError);
        string id = m.Id;

        // signature
        var sig = ModSignatures.Verify(m.Source, Signatures.TrustedKeys);
        m.Signature = sig;
        bool require = Signatures.RequireSignatures;
        switch (sig.State)
        {
            case ModSignatureState.Valid: diags.Add(ModDiagnostic.Info(ModCodes.Signed, id, sig.Message)); break;
            case ModSignatureState.Invalid: diags.Add(ModDiagnostic.Error(ModCodes.BadSignature, id, sig.Message)); break;
            case ModSignatureState.Unsigned:
                diags.Add(require ? ModDiagnostic.Error(ModCodes.Unsigned, id, "the game requires signed mods, and this one is not signed.")
                                  : ModDiagnostic.Warn(ModCodes.Unsigned, id, "the mod is not signed; it loads, but its origin cannot be verified."));
                break;
            case ModSignatureState.Untrusted:
                diags.Add(require ? ModDiagnostic.Error(ModCodes.UntrustedSigner, id, sig.Message) : ModDiagnostic.Warn(ModCodes.UntrustedSigner, id, sig.Message));
                break;
            case ModSignatureState.Unavailable:
                diags.Add(require ? ModDiagnostic.Error(ModCodes.SignatureUnavailable, id, sig.Message) : ModDiagnostic.Warn(ModCodes.SignatureUnavailable, id, sig.Message));
                break;
        }

        // permissions
        var granted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in m.Manifest.Permissions)
        {
            if (Policy.GrantablePermissions.Contains(p)) granted.Add(p);
            else diags.Add(ModDiagnostic.Error(ModCodes.PermissionNotGrantable, id, $"the mod asks for permission '{p}', which this game does not grant to mods."));
        }
        m.Granted = granted;

        // content: mods may not smuggle unsandboxed script nodes into scenes and prefabs.
        foreach (var f in m.Source.EnumerateFiles())
        {
            if (!f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || f.EndsWith(VsRuntime.Extension, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(f, ModManifest.FileName, StringComparison.OrdinalIgnoreCase) || string.Equals(f, ModSignatures.FileName, StringComparison.OrdinalIgnoreCase)) continue;
            using var r = new StreamReader(m.Source.Open(f));
            var text = r.ReadToEnd();
            if (text.Contains("\"VisualScriptNode\"", StringComparison.Ordinal))
                diags.Add(ModDiagnostic.Error(ModCodes.PermissionDenied, id, $"'{f}' contains a VisualScriptNode; mods run scripts only through entryPoints.scripts, where they are sandboxed."));
        }

        // scripts
        foreach (var path in m.Manifest.EntryPoints.Scripts)
        {
            if (!m.Source.Exists(path)) { diags.Add(ModDiagnostic.Error(ModCodes.ScriptError, id, $"script '{path}' does not exist.")); continue; }
            VsDocument doc;
            try { using var s = m.Source.Open(path); doc = VsRuntime.Load(s); }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
            {
                diags.Add(ModDiagnostic.Error(ModCodes.ScriptError, id, $"script '{path}' is not a valid visual script: {ex.Message}"));
                continue;
            }
            if (ModScriptValidator.Validate(doc, id, path, granted, Policy, diags)) docs.Add((path, doc));
        }

        // plugin
        if (m.Manifest.EntryPoints.Plugin is { } plugin)
        {
            if (PluginLoader is not { IsSupported: true })
                diags.Add(ModDiagnostic.Error(ModCodes.PluginUnsupported, id,
                    $"the mod has an assembly plugin ('{plugin}'), which this build cannot load (Native AOT, the browser, or no Blitz.Net.Modding.Plugins loader). Scripted mods work everywhere."));
            else if (!m.Source.Exists(plugin))
                diags.Add(ModDiagnostic.Error(ModCodes.PluginFailed, id, $"plugin assembly '{plugin}' does not exist."));
        }
        return diags.Count(d => d.IsError) == before;
    }

    private void MountLayers(List<ModInfo> active)
    {
        FileSystem.SetLayers(active.Select(m => new ModLayer(m.Id, m.Source, m.Manifest.Content)));
        if (_assets != null)
        {
            if (!_mounted) { FileSystem.Mount(_assets); _mounted = true; }
            else _assets.Clear();
        }
        foreach (var d in FileSystem.Diagnostics)
            foreach (var m in active.Where(m => m.Id == d.ModId))
                if (!m.Diagnostics.Contains(d)) m.Diagnostics.Add(d);
    }

    private void StartScripts(ModInfo m, List<(string Path, VsDocument Doc)> docs)
    {
        var parent = ScriptParent ?? _scene?.Root;
        if (parent == null)
        {
            m.Diagnostics.Add(ModDiagnostic.Warn(ModCodes.ScriptError, m.Id, "scripts were not started: no scene is attached (call ModManager.Attach)."));
            return;
        }
        var sandbox = new ModSandbox(m.Id, Policy, m.Granted);
        sandbox.Faulted += OnFaulted;
        foreach (var (path, doc) in docs) sandbox.AddScript(new ModScriptNode(doc, sandbox, path));
        m.Sandbox = sandbox;
        parent.AddChild(sandbox);
    }

    private void OnFaulted(ModSandbox sandbox, ModDiagnostic fault)
    {
        var m = _mods.FirstOrDefault(x => x.Sandbox == sandbox);
        if (m == null) return;
        m.State = ModState.Faulted;
        m.Diagnostics.Add(fault);
        m.LastFault = fault;
        if (DisableFaultedMods)
        {
            foreach (var same in _mods.Where(x => x.Id == m.Id)) same.Enabled = false;
            SaveSettings();
        }
        _pendingRebuild = true;
        Log.Warn($"Mod '{m.Id}' was disabled: {fault.Message}", "mods");
        ModFaulted?.Invoke(m, fault);
    }

    // ------------------------------------------------------------------ per frame

    /// <summary>
    /// Call once per frame: removes the content of mods that faulted (and of mods depending on them) and, with
    /// <see cref="HotReload"/>, polls for changed files.
    /// </summary>
    public void Update(float deltaSeconds)
    {
        if (_pendingRebuild)
        {
            _pendingRebuild = false;
            bool changed = true;
            while (changed)
            {
                changed = false;
                var down = _mods.Where(m => m.State is ModState.Faulted or ModState.Failed).Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
                foreach (var m in _mods.Where(m => m.State == ModState.Active))
                {
                    if (!DependsOnFailed(m, down, out var dep)) continue;
                    StopMod(m);
                    m.State = ModState.Faulted;
                    m.Diagnostics.Add(ModDiagnostic.Error(ModCodes.DependencyFailed, m.Id, $"disabled because '{dep}' was disabled."));
                    changed = true;
                }
            }
            foreach (var m in _mods.Where(m => m.State == ModState.Faulted)) StopMod(m);
            MountLayers(_mods.Where(m => m.State == ModState.Active).OrderBy(m => m.LoadIndex).ToList());
        }
        if (HotReload)
        {
            _hotReloadTimer += deltaSeconds;
            if (_hotReloadTimer >= HotReloadInterval) { _hotReloadTimer = 0; CheckForChanges(); }
        }
    }

    /// <summary>
    /// Hot reload: compares every enabled mod's files with the last load. Changed content is re-layered (and the asset
    /// cache cleared), changed scripts restart; a changed manifest, or a change to a mod that failed, re-applies
    /// everything. Returns the number of mods that changed.
    /// </summary>
    public int CheckForChanges()
    {
        int count = 0;
        bool full = false;
        foreach (var m in _mods.Where(m => m.Enabled))
        {
            var now = Snapshot(m.Source);
            if (m.Stamps == null) { m.Stamps = now; continue; }
            var changed = now.Where(kv => !m.Stamps.TryGetValue(kv.Key, out var old) || old != kv.Value).Select(kv => kv.Key)
                .Concat(m.Stamps.Keys.Where(k => !now.ContainsKey(k))).Distinct().Order(StringComparer.Ordinal).ToList();
            if (changed.Count == 0) continue;
            count++;
            m.Stamps = now;
            if (changed.Contains(ModManifest.FileName) || m.State is ModState.Failed or ModState.Faulted || m.Manifest.EntryPoints.Plugin != null) { full = true; Reloaded?.Invoke(m, changed); continue; }
            if (m.State != ModState.Active) continue;
            FileSystem.Rebuild();
            _assets?.Clear();
            if (changed.Any(c => m.Manifest.EntryPoints.Scripts.Contains(c)))
            {
                StopScripts(m);
                var docs = new List<(string, VsDocument)>();
                var errorsBefore = m.Diagnostics.Count(d => d.IsError);
                foreach (var path in m.Manifest.EntryPoints.Scripts)
                {
                    try
                    {
                        using var s = m.Source.Open(path);
                        var doc = VsRuntime.Load(s);
                        if (ModScriptValidator.Validate(doc, m.Id, path, m.Granted, Policy, m.Diagnostics)) docs.Add((path, doc));
                    }
                    catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or FileNotFoundException)
                    {
                        m.Diagnostics.Add(ModDiagnostic.Error(ModCodes.ScriptError, m.Id, $"script '{path}' could not be reloaded: {ex.Message}"));
                    }
                }
                if (m.Diagnostics.Count(d => d.IsError) > errorsBefore) { m.State = ModState.Failed; _pendingRebuild = true; }
                else StartScripts(m, docs);
            }
            Reloaded?.Invoke(m, changed);
        }
        if (full) Apply();
        return count;
    }

    private static Dictionary<string, DateTime?> Snapshot(IModContentSource src)
    {
        var d = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        foreach (var f in src.EnumerateFiles()) d[f] = src.GetStamp(f);
        return d;
    }

    // ------------------------------------------------------------------ stopping

    private void StopScripts(ModInfo m)
    {
        if (m.Sandbox is not { } sb) return;
        sb.Faulted -= OnFaulted;
        if (sb.Tree != null) sb.QueueFree(); else sb.RemoveFromParent();
        m.Sandbox = null;
    }

    private void StopMod(ModInfo m)
    {
        StopScripts(m);
        if (m.Plugin is { } p)
        {
            m.Plugin = null;
            try { p.Disable(); } catch (Exception ex) { m.Diagnostics.Add(ModDiagnostic.Warn(ModCodes.PluginFailed, m.Id, "OnDisable threw: " + ex.Message)); }
            try { p.Unload(); } catch (Exception ex) { m.Diagnostics.Add(ModDiagnostic.Warn(ModCodes.PluginFailed, m.Id, "OnUnload threw: " + ex.Message)); }
        }
    }

    /// <summary>Stops every mod (scripts, plugins) and unmounts their content. <see cref="Apply"/> starts them again.</summary>
    public void StopAll()
    {
        foreach (var m in _mods.AsEnumerable().Reverse()) StopMod(m);
        foreach (var m in _mods) if (m.State is ModState.Active or ModState.Faulted) m.State = m.Enabled ? ModState.Pending : ModState.Disabled;
        FileSystem.SetLayers([]);
        _assets?.Clear();
    }

    /// <summary>Stops everything and removes the file system from the asset manager.</summary>
    public void Dispose()
    {
        StopAll();
        if (_assets != null && _mounted) FileSystem.Unmount(_assets);
        _mounted = false;
    }

    /// <summary>A multi-line report of the mod list, load order, conflicts and problems (for logs and support).</summary>
    public string Report()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Blitz.Net mods (engine {Environment.EngineVersion}{(Environment.GameId != null ? ", game " + Environment.GameId : "")})");
        foreach (var m in _mods)
            sb.AppendLine($"  [{(m.Enabled ? 'x' : ' ')}] {m.Manifest.Id,-24} {m.Manifest.Version,-10} {m.State,-8} {(m.LoadIndex >= 0 ? "#" + (m.LoadIndex + 1) : "")}  {m.Candidate.Location}");
        foreach (var c in Conflicts) sb.AppendLine($"  conflict: {c.Path}: {string.Join(" < ", c.Mods)}");
        foreach (var d in Diagnostics.Where(d => d.Severity != ModSeverity.Info)) sb.AppendLine("  " + d);
        return sb.ToString();
    }
}
