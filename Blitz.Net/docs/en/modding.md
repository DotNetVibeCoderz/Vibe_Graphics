# Modding

Blitz.Net games can be modded at three levels of trust:

- **Data mods** add or replace files: sprites, sounds, scenes, prefabs and JSON tables. A virtual file system layers them over the game, and JSON merge patches let several mods change the same table.
- **Scripted mods** ship visual-script graphs (`.bvs.json`). The graphs run in a sandbox that exposes only the nodes the mod's permissions grant, with instruction, spawn and memory budgets. If a mod faults, it is switched off and the game keeps running.
- **Plugin mods** ship a .NET assembly. The assembly is trusted code that loads into a collectible `AssemblyLoadContext`. Plugins need a JIT runtime.

A `ModManager` discovers mods from local folders, the Steam Workshop and mod.io. It resolves dependencies and load order, checks signatures and permissions, reports conflicts, persists the player's choices and hot-reloads content during development.

![The modding demo: four embedded mods, toggled live in the in-game mod manager. Elite Goblins (data) and Wisp Swarm (script) are active, Turbo Gold was stopped by its budget, and Player Spy was refused at load](../images/demo-modding.png)

| Package | What it contains | AOT and browser |
|---|---|---|
| `Blitz.Net.Modding` | Manifest, semver, resolver, `.blitzmod` packages and signatures, the virtual file system, merge patches, the script sandbox, `ModManager`, the Steam Workshop and mod.io providers, and publishing | Native AOT safe; runs in the browser |
| `Blitz.Net.Modding.Plugins` | `IGamePlugin`, collectible load contexts, `AssemblyPluginLoader`, `EditorExtensionLoader` | **JIT only**: not Native AOT, not the browser |
| `blitz mod` (CLI) | `new`, `validate`, `pack`, `keygen`, `publish` | – |

## Quick start

**In the game:**

```csharp
using Blitz.Net.Modding;

var mods = new ModManager(new ModEnvironment { GameId = "dungeon", GameVersion = SemVersion.Parse("1.4.0") })
{
    SettingsStore = new FileModSettingsStore("user/mods.json"),   // load order + enabled flags
};
mods.AddFolder("mods")                                  // unpacked folders and *.blitzmod files
    .AddSteamWorkshop(steam)                            // subscribed, installed items
    .AddModIo(modio, "cache/modio");                    // subscriptions, downloaded and extracted
mods.Attach(game);                                      // mount into game.Assets, run scripts in game.Scene
await mods.DiscoverAsync();
mods.Apply();                                           // resolve, check, mount, start

// every frame
mods.Update(dt);

// anything the game loads now sees the mods
var items = game.Assets.Load<string>("data/items.json");   // with every mod's merge patch applied
var goblin = game.Assets.Load<Texture2D>("textures/goblin.png");
```

**A mod.** `blitz mod new goblin-rework --script` creates this layout:

```
goblin-rework/
  mod.json
  content/                      mounted at the game's asset root
    textures/goblin.png         replaces textures/goblin.png
    data/enemies.patch.json     RFC 7386 merge patch for data/enemies.json
  scripts/goblin.bvs.json       a sandboxed visual script (entryPoints.scripts)
```

```json
{
  "id": "goblin-rework",
  "name": "Goblin Rework",
  "version": "1.2.0",
  "authors": ["Ana"],
  "description": "Smarter goblins.",
  "game": "dungeon",
  "engine": ">=0.1.0 <1.0.0",
  "gameVersion": "^1.4.0",
  "dependencies": { "core-items": "^1.0.0", "music-pack": { "version": "*", "optional": true } },
  "loadAfter": ["hd-textures"],
  "loadBefore": [],
  "permissions": ["audio", "scene.spawn"],
  "entryPoints": { "scripts": ["scripts/goblin.bvs.json"] },
  "content": ["content"]
}
```

Then run `blitz mod validate goblin-rework` and `blitz mod pack goblin-rework --key key.pem`. Upload with `blitz mod publish goblin-rework --modio 1234` or `--workshop <appId>`.

## Key concepts

### The manifest

`ModManifest.Parse(json, diagnostics)` never throws. It reports every problem as a `ModDiagnostic` with a stable code. Only `id`, `name` and `version` are required.

| Field | Meaning |
|---|---|
| `id` | 2-64 characters: lowercase letters, digits, `.`, `-`, `_` |
| `version` | Strict semver: `1.2.0`, `2.0.0-beta.1` |
| `game` | The game id. The mod is rejected by other games |
| `engine`, `gameVersion` | Version ranges checked against `ModEnvironment` |
| `dependencies` | `{ "id": "range" }` or `{ "id": { "version": "range", "optional": true } }`. An array of `{ "id", "version", "optional" }` also works |
| `loadBefore`, `loadAfter` | Ordering hints. They apply only to mods that are present, and are ignored with a warning if they contradict the dependencies |
| `permissions` | What scripts may use (see the sandbox section) |
| `entryPoints` | `scripts` (graphs), `plugin` + `pluginType` (assembly), `editorPlugin` |
| `content` | Folders mounted at the root of the virtual file system (default `["content"]`; `"."` mounts the whole mod) |

**Version ranges** use npm/Cargo syntax:

| Syntax | Meaning |
|---|---|
| `*` | Any version |
| `1.2.3` | Exactly that version |
| `^1.2.3` | Same major version (`^0.2.3` stays within 0.2) |
| `~1.2.3` | Same minor version |
| `1.x`, `1.2.*` | Wildcards |
| `>=1.0.0 <2.0.0` | Comparators, all required |
| `^1 \|\| ^3` | Alternatives |

As in npm, prereleases only match ranges that name a prerelease of the same version.

### Load order

`ModResolver.Resolve` does the following, in order:

1. Keeps the highest version when ids are duplicated, and reports the duplicate.
2. Rejects mods for another game or engine.
3. Fails mods whose dependencies are missing or out of range, then fails their dependents in turn.
4. Finds dependency cycles (Tarjan) and reports them as `a -> b -> c -> a`.
5. Sorts topologically. The order of precedence is: dependencies, then hints, then the player's order (`ModManager.Move`/`SetOrder`), then the id.

The result is deterministic.

### The virtual file system

`ModFileSystem` is an `IAssetSource`. `Mount(assets)` puts it in front of the game's sources (with the core's `AssetManager.InsertSource`), so mod files win, and uses the remaining sources as the base for patches. Paths that no mod touches fall through to the game.

| A mod file at | Does |
|---|---|
| `content/x/y.png` | Replaces `x/y.png`. If two mods replace the same file, the later one in load order wins, and the clash is reported as a `ModFileConflict` |
| `content/data/items.patch.json` | Applies an RFC 7386 merge patch to `data/items.json`, on top of the base file or the last replacement. Several mods can patch the same file |

Rules (`ModFileRule`, globs with `*`, `**` and `?`) change the defaults per path:

- **`MergeJson`** turns full JSON files into patches. For example, `data/*.json` merges every mod's copy instead of replacing it.
- **`Locked`** keeps mods out of a path, such as anti-cheat data or save formats.

`ModManager` locks `**/*.bvs.json` by default, because a game script replaced through the VFS would run with the game's full trust.

```json
// data/enemies.json (game)           // content/data/enemies.patch.json (mod)
{ "goblin": { "hp": 30, "speed": 34 },  { "goblin": { "hp": 80 },
  "bat":    { "hp": 10 } }                "bat": null }             // null deletes
// result: { "goblin": { "hp": 80, "speed": 34 } }
```

`JsonMergePatch.Apply`/`Create` are public, so tools can generate patches from an edited copy.

### Scripted mods and the sandbox

Scripts listed in `entryPoints.scripts` run as `ModScriptNode`s, which are interpreted visual scripts, under a per-mod `ModSandbox` node. Everything a mod spawns lives under its sandbox too. Before a script runs, `ModScriptValidator` checks three things:

- **Node types.** Every node type must be exposed to mods and granted by a permission the mod requested and the game grants (`Policy.GrantablePermissions`). Anything else is reported as `MOD030 permission denied`.

  | Permission | Nodes |
  |---|---|
  | (always) | Events (ready, update, fixed update, timer, signal); flow, math, logic, vector, string, color, list, variable and function nodes; time; print; get and set transform and visibility; move; look at; emit signal; queue free |
  | `input` | `event.input`, `input.*` |
  | `audio` | `scene.play_sound` |
  | `animation` | `scene.play_animation` |
  | `scene.spawn` | `scene.spawn` (budgeted) |
  | `scene.signals` | `scene.broadcast` |
  | `physics` | Body entered and exited events |
  | `scene.query` | `scene.find_node`, `scene.find_in_group`, and node paths outside the mod. **Not grantable by default** |
  | `file`, `network` | Reserved for game-defined nodes. **Not grantable by default** |

  Custom nodes the game registered for its own scripts are **not** visible to mods.
- **Node literals.** Unless the mod has `scene.query`, node literals may only name the script itself, `$parent` (the mod's root) or a path below it. This holds for pin literals and node variables alike, so a mod can reach game nodes only through what the game API hands it.
- **Scene and prefab files.** Scene and prefab files from mods may not contain `VisualScriptNode`s. Unsandboxed scripts cannot be smuggled in that way.

The game exposes a curated API with `ModApi.Register`. These nodes are normal `VsNodeRegistry` nodes in the `game.` namespace (`ModApi.Namespace`), each gated on a permission:

```csharp
ModPermissions.Define("economy", "Change the player's gold.");
mods.Policy.GrantablePermissions.Add("economy");
ModApi.Register(new VsNodeDefinition(
    new VsNodeInfo("game.give_gold", "Give Gold", "Game", "Adds gold.", VsNodeKind.Impure),
    s => s.ExecIn().In("amount", VsType.Int, "1").ExecOut(),
    static (ref VsContext c) => { Player.Gold += Math.Clamp(c.I(0), 0, 100); return 0; }),
    permission: "economy");

// inside a node implementation: who is calling?
if (ModSandbox.Of(c) is { } sandbox && sandbox.Adopt(enemy)) { /* the mod owns it; spawn budget charged */ }
```

**Budgets** (`ModSandboxPolicy`, per mod):

| Limit | Default | Counted |
|---|---|---|
| `MaxInstructionsPerEvent` | 5,000 | Each event dispatch or resumed coroutine. Loop iterations and function-body instructions included |
| `MaxInstructionsPerFrame` | 20,000 | All of the mod's scripts in one frame |
| `MaxSpawnsPerFrame` | 16 | `scene.spawn` and `ModSandbox.Adopt` |
| `MaxNodes` | 256 | Nodes under the mod's root |
| `MaxVariableBytes` | 256 KB | Estimated size of list and string variables |

**Faults.** A budget breach or an exception from any node disables the mod:

1. The rest of the frame's instructions are skipped, so loops and stacks unwind at once.
2. The sandbox and everything the mod spawned are freed.
3. `ModManager.ModFaulted` fires, with `MOD033` (budget) or `MOD034` (exception).
4. On the next `Update`, the mod's content, and the content of mods that depend on it, leave the VFS.
5. With `DisableFaultedMods` (the default), the mod stays switched off. `ModInfo.LastFault` keeps the reason until the player enables the mod again.

**The interpreter hook.** Counting uses two hooks in the interpreter. One is the existing virtual `ExecuteOp`, which sees every event-graph instruction. The other is `VisualScriptNode.OnFunctionInstruction`, which sees every function-body instruction, so recursion is budgeted too.

### Signatures

A signature is an ECDSA P-256 signature over a *content hash manifest*: the SHA-256 of every file, sorted by path. It is stored in `signature.json` together with the signer's public key, so adding, removing or editing any file breaks it.

```csharp
using var key = ModSigningKey.Create();                  // or ModSigningKey.FromPem(File.ReadAllText("key.pem"))
ModPackager.PackFolder("goblin-rework", "goblin-rework.blitzmod", key);
mods.Signatures.TrustedKeys.Add(key.Fingerprint);        // or the base64 public key
mods.Signatures.RequireSignatures = true;                // otherwise unsigned mods load with MOD020 (warning)
```

`ModSignatures.Verify` returns one of these states:

| State | Meaning |
|---|---|
| `Valid` | The signature is good and the key is trusted |
| `Untrusted` | The signature is good, but the key is not trusted |
| `Invalid` | A file was changed, added or removed (always an error) |
| `Unsigned` | The mod has no signature |
| `Unavailable` | The platform cannot check signatures. The browser has no ECDSA |

### Packages

A `.blitzmod` file is a zip of the mod folder. `ModPackager.Pack`:

- validates the manifest first;
- leaves out dot files, `bin/`, `obj/` and stale signatures;
- writes entries in sorted order with fixed timestamps, so the same input gives byte-identical packages.

`MemoryModSource.FromPackage` and `ModInstall.ExtractSafely` reject zip-slip entries.

### Sources and providers

| Type | Use |
|---|---|
| `FolderModSource` | An unpacked mod (development, Workshop installs). Reads files fully, so they are never left locked |
| `MemoryModSource` | Packages (`FromPackage`), embedded mods (`FromEmbeddedResources`, which works in the browser), tests |
| `FolderModProvider` | Subfolders with `mod.json` and `*.blitzmod` files |
| `SourceModProvider` | Sources you already have (`FromEmbedded(assembly)`) |
| `SteamWorkshopModProvider` | Subscribed, installed items through `ISteamPlatform`. Items flagged `NeedsUpdate` report `UpdateAvailable` |
| `ModIoModProvider` | mod.io subscriptions. Each live file is downloaded (MD5-checked by `ModIoClient`) and extracted to `{cache}/{modId}/{fileId}`. With `AutoUpdate` (the default), a new file is downloaded and the old one deleted; otherwise `UpdateAvailable` is set and the cached copy keeps loading. `CheckForUpdatesAsync` checks without downloading |

To embed mods in a game (this is how the gallery demo works in the browser):

```xml
<EmbeddedResource Include="Mods\**\*" LogicalName="Mods/%(RecursiveDir)%(Filename)%(Extension)" />
```

```csharp
mods.AddEmbedded(typeof(MyGame).Assembly);   // one mod per Mods/<folder>
```

### The mod manager

| Member | Does |
|---|---|
| `Mods`, `Get(id)` | Every discovered mod (`ModInfo`: manifest, origin, `State`, `Diagnostics`, `Signature`, `Granted`, `Sandbox`, `Plugin`, `LoadIndex`, `LastFault`) |
| `SetEnabled`, `Move`, `SetOrder` | The player's list. It is saved through `SettingsStore` (`FileModSettingsStore`, `MemoryModSettingsStore`) |
| `Apply()` | Stops everything, then resolves, checks, mounts, loads plugins and starts scripts. Mods that fail are reported and never thrown |
| `LoadOrder`, `Conflicts`, `Diagnostics`, `Report()` | What the UI and logs show |
| `Update(dt)` | Handles faults and, with `HotReload`, polls for file changes |
| `CheckForChanges()` | Hot reload, described below |
| `StopAll()`, `Dispose()` | Unloads |

`CheckForChanges()` reacts to what changed:

- **Content:** changed content is re-layered and the asset cache is cleared.
- **Scripts:** changed scripts are re-validated and restarted.
- **Manifests and failed mods:** a manifest change, or any change to a failed mod, re-applies everything.

### Assembly plugins (`Blitz.Net.Modding.Plugins`)

```csharp
mods.UseAssemblyPlugins();   // sets PluginLoader where the runtime supports it

public sealed class MyPlugin : IGamePlugin
{
    public void OnLoad(IPluginContext ctx) => ctx.RegisterModApiNode(myNode, "economy");   // undone on unload
    public void OnEnable() { }
    public void OnDisable() { }
    public void OnUnload() { /* drop every reference the game holds to your objects */ }
}
```

**How loading works:**

- Each plugin loads from memory into its own collectible `PluginLoadContext`, so the DLL is never locked.
- Engine and framework assemblies (`Blitz.Net*`, `System*`, `Microsoft*`, `Avalonia*` and anything already loaded) are shared from the default context. Plugin types therefore implement the game's own interfaces.
- Other dependencies are read from next to the plugin.
- On unload, `OnDisable` and `OnUnload` run, then the context's registrations are undone (for example `RegisterModApiNode`), then `AssemblyLoadContext.Unload` runs.
- The tests check that the context is really collected, with a `WeakReference` and a GC loop.

> **Plugins are trusted code.** .NET cannot sandbox an assembly: a plugin can read files, open sockets and use reflection like the game itself. Only load plugins from sources the player trusts, and consider `RequireSignatures`. Use scripted mods when you need a sandbox.
>
> **Plugins need a JIT runtime.** They do not work in Native AOT builds or in the browser. There, `PluginLoader` is unset or unsupported, and plugin mods fail cleanly with `MOD050`. Scripted mods work everywhere.

**Editor extensions** ship as mods with `entryPoints.editorPlugin` and use the same loader. The editor can call:

```csharp
var loaded = EditorExtensionLoader.LoadFromFolder<IEditorPlugin>(Path.Combine(projectDir, "mods"), EditorPlugins.Register);
```

The loader is generic, so this package does not depend on the editor.

### Publishing

| API or command | Does |
|---|---|
| `blitz mod pack <folder> [--key key.pem]` | Validates and writes `id-version.blitzmod` |
| `ModPublisher.PublishToWorkshopAsync(steam, folder, options)` | Validates, stages and (optionally) signs the mod, then submits it with the title and description from `mod.json`. Pump `RunCallbacks` while you wait |
| `ModPublisher.PublishToModIoAsync(client, modId, folder, changelog, key)` | Packs the mod to a zip and uploads it as a new file, with the manifest's version |
| `blitz mod publish <folder> --modio <modId>` | Needs `MODIO_GAME_ID` and `MODIO_ACCESS_TOKEN` |
| `blitz mod publish <folder> --workshop <appId> [--item <id>]` | Needs Steam running |
| `blitz mod keygen -o key.pem` | Creates a signing key and prints its fingerprint. Keep the key out of the repository |

## Diagnostic codes

| Code | Meaning | Code | Meaning |
|---|---|---|---|
| MOD001 | mod.json missing or not JSON | MOD020 | Unsigned (warning, or an error when signatures are required) |
| MOD002 | Required field missing | MOD021 | Signature or file hash mismatch |
| MOD003 | Invalid id | MOD022 | Signer not trusted |
| MOD004 | Invalid version | MOD023 | Signatures unavailable on this platform |
| MOD005 | Invalid version range | MOD024 | Signed by a trusted key (info) |
| MOD006 | Wrong JSON type | MOD030 | Permission denied (node, node path or script in a scene) |
| MOD007 | Unknown permission (warning) | MOD031 | Permission not grantable by this game |
| MOD008 | Path escapes the mod | MOD032 | Script missing or invalid |
| MOD009 | Unknown field (warning) | MOD033 | Budget exceeded; the mod was disabled |
| MOD010 | Duplicate id | MOD034 | Script exception; the mod was disabled |
| MOD011 | Wrong game | MOD040 | File conflict (warning) |
| MOD012 | Engine or game version outside the range | MOD041 | Locked file (warning) |
| MOD013 | Missing dependency | MOD042 | Merge patch failed |
| MOD014 | Dependency version outside the range | MOD050 | Plugins unsupported (AOT, browser, no loader) |
| MOD015 | Dependency failed | MOD051 | Plugin failed to load or threw |
| MOD016 | Dependency cycle | MOD060 | Workshop or mod.io source failed |
| MOD017 | Load-order hint ignored (warning) | MOD061 | Update available (info) |
| MOD018 | Self dependency | | |

## API overview

| API | Purpose |
|---|---|
| `ModManifest`, `ModDependency`, `ModEntryPoints` | `mod.json`: `Parse` (with diagnostics), `ToJson`, `IsValidId` |
| `SemVersion`, `VersionRange` | Semver 2.0 and npm-style ranges |
| `ModResolver`, `ModResolution`, `ModEnvironment` | Validation, dependencies, cycles, topological load order |
| `ModDiagnostic`, `ModSeverity`, `ModCodes` | Findings with stable codes |
| `IModContentSource`, `FolderModSource`, `MemoryModSource`, `ModPath` | Mod files |
| `ModFileSystem`, `ModLayer`, `ModFileRule`, `ModFileMode`, `ModFileConflict` | The virtual file system |
| `JsonMergePatch` | RFC 7386 `Apply`/`Create` |
| `ModPackager`, `ModSignatures`, `ModSigningKey`, `ModInstall` | Packages and signatures |
| `ModPermissions`, `ModApi`, `ModSandboxPolicy`, `ModSandbox`, `ModScriptNode`, `ModScriptValidator` | The script sandbox |
| `ModManager`, `ModInfo`, `ModState`, `ModSignaturePolicy`, `ModSettings`, `IModSettingsStore` | Managing mods |
| `IModProvider`, `ModCandidate`, `FolderModProvider`, `SourceModProvider`, `SteamWorkshopModProvider`, `ModIoModProvider` | Discovery |
| `ModPublisher`, `WorkshopPublishOptions`, `ModPublishResult` | Publishing |
| `IModPluginLoader`, `IModPluginHandle`, `ModHostContext` | The plugin seam (the AOT core does not load assemblies) |
| `IGamePlugin`, `IPluginContext`, `AssemblyPluginLoader`, `PluginLoadContext`, `PluginHost`, `LoadedPlugin<T>`, `EditorExtensionLoader` | `Blitz.Net.Modding.Plugins` |

## Performance notes

- **Sandboxing.** The per-instruction cost is a counter increment and two comparisons. A function-body instruction also pays one virtual call. Scripts keep the interpreter's allocation-free steady state.
- **Per-frame checks.** Once per frame, each sandbox recounts its subtree and estimates the size of its script variables, both without allocating. Keep `MaxNodes` in the hundreds.
- **The VFS.** Patched files are composed once and cached until the next rebuild, and `AssetManager` caches the loaded asset as usual. `Apply` clears the asset cache, so assets reload with the new mods; toggling mods is a loading-screen operation.
- **Checks at `Apply`.** Signature checks hash every file of a mod, and the content scan reads every `.json` file. Both run only at `Apply`.
- **Hot reload.** It polls file stamps. Turn it on for development only.

## Limitations

- **Budgets.** The budgets bound instructions and spawns, not wall-clock time. A single game API node that is slow is the game's responsibility. The variable memory figure is an estimate (lists and strings).
- **Plugins.** Plugins are not sandboxed and need JIT (see above). Native libraries inside plugins are not supported.
- **Scenes from mods.** Scenes from mods cannot contain script nodes. Scripts enter only through `entryPoints.scripts`.
- **Script hot reload.** It restarts a mod's scripts, so their variables are reset.
- **Conflicts.** Conflicts are reported per file. Merge patches never conflict, even when two mods set the same key; the later one wins.
- **Signatures.** Signatures cannot be checked in the browser (`Unavailable`). Steam and mod.io providers need a file system, so in the browser use embedded mods.
- **Load-order UI.** The resolver honours the player's order only where dependencies and hints leave a choice. The UI should show `LoadOrder`, not the raw list.

---

Blitz.Net — made by Gravicode Studios, led by Kang Fadhil.
