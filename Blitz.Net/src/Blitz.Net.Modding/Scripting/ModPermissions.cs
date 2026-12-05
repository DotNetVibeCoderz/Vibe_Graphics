using Blitz.Net.VisualScripting;

namespace Blitz.Net.Modding;

/// <summary>
/// The permissions a mod can request in <c>mod.json</c>. A scripted mod can only use the visual-script nodes its
/// granted permissions allow (capability-based: what is not granted does not exist for the mod). Games add their own
/// permissions with <see cref="Define"/> and gate their mod API nodes on them through <see cref="ModApi.Register"/>.
/// </summary>
public static class ModPermissions
{
    /// <summary>Input events and polling (<c>event.input</c>, <c>input.*</c>).</summary>
    public const string Input = "input";
    /// <summary>Play Sound.</summary>
    public const string Audio = "audio";
    /// <summary>Play Animation.</summary>
    public const string Animation = "animation";
    /// <summary>Spawn Scene (prefabs), counted against the spawn and node budgets.</summary>
    public const string Spawn = "scene.spawn";
    /// <summary>Broadcast signals to groups (reaches game scripts).</summary>
    public const string Signals = "scene.signals";
    /// <summary>Physics body enter/exit events.</summary>
    public const string Physics = "physics";
    /// <summary>
    /// Find Node / Find In Group and node paths that leave the mod's own subtree: read and write access to the whole
    /// scene. Not grantable by default.
    /// </summary>
    public const string SceneQuery = "scene.query";
    /// <summary>File access (for game-defined file nodes). Not grantable by default.</summary>
    public const string File = "file";
    /// <summary>Network access (for game-defined network nodes). Not grantable by default.</summary>
    public const string Network = "network";

    private static readonly Dictionary<string, string> Defined = new(StringComparer.Ordinal)
    {
        [Input] = "Read player input.",
        [Audio] = "Play sounds.",
        [Animation] = "Play animations on its own nodes.",
        [Spawn] = "Spawn prefabs under its own root.",
        [Signals] = "Broadcast signals to node groups.",
        [Physics] = "Receive physics body events.",
        [SceneQuery] = "Find and change any node in the scene.",
        [File] = "Read and write files.",
        [Network] = "Use the network.",
    };

    /// <summary>Permissions games grant to mods unless they configure otherwise.</summary>
    public static IReadOnlyCollection<string> DefaultGrantable { get; } = [Input, Audio, Animation, Spawn, Signals, Physics];

    /// <summary>Every known permission with its description.</summary>
    public static IReadOnlyDictionary<string, string> All { get { lock (Defined) return new Dictionary<string, string>(Defined); } }

    /// <summary>Defines a game-specific permission (for example "economy" for nodes that change the player's gold).</summary>
    public static void Define(string permission, string description) { lock (Defined) Defined[permission] = description; }

    /// <summary>True for built-in and game-defined permissions.</summary>
    public static bool IsKnown(string permission) { lock (Defined) return Defined.ContainsKey(permission); }

    /// <summary>
    /// The permission a node type needs: "" when every mod may use it, a permission name, or null when mods can never
    /// use it (unknown or unexposed node types, such as custom nodes the game registered for its own scripts only).
    /// </summary>
    public static string? RequiredFor(string nodeType)
    {
        if (ModApi.TryGetPermission(nodeType, out var p)) return p ?? "";
        int dot = nodeType.IndexOf('.');
        string cat = dot > 0 ? nodeType[..dot] : nodeType;
        switch (cat)
        {
            case "flow" or "math" or "logic" or "vec" or "string" or "color" or "list" or "var" or "function":
                return IsBuiltin(nodeType) ? "" : null;
            case "time": return nodeType == "time.total" ? "" : null;
            case "input": return IsBuiltin(nodeType) ? Input : null;
        }
        return nodeType switch
        {
            "event.ready" or "event.update" or "event.fixed_update" or "event.timer" or "event.signal" => "",
            "event.input" => Input,
            "event.body_entered" or "event.body_exited" => Physics,
            "debug.print" => "",
            "scene.self" or "scene.get_position" or "scene.set_position" or "scene.get_rotation" or "scene.set_rotation" or "scene.get_scale"
                or "scene.set_scale" or "scene.get_visible" or "scene.set_visible" or "scene.move" or "scene.look_at" or "scene.is_valid"
                or "scene.queue_free" or "scene.emit_signal" => "",
            "scene.play_sound" => Audio,
            "scene.play_animation" => Animation,
            "scene.spawn" => Spawn,
            "scene.broadcast" => Signals,
            "scene.find_node" or "scene.find_in_group" => SceneQuery,
            _ => null,
        };
    }

    private static bool IsBuiltin(string type)
    {
        // Only the built-in catalog is known safe; another type registered under a built-in prefix (a game's own custom
        // node) is not exposed to mods unless it goes through ModApi.
        return BuiltinNodes.Info(type) != null && VsNodeRegistry.IsRegistered(type);
    }
}

/// <summary>
/// The game's curated API for scripted mods: custom visual-script nodes registered with <see cref="VsNodeRegistry"/>
/// under <see cref="Namespace"/> (for example <c>game.spawn_enemy</c>) and gated on a permission. Implementations get
/// the calling mod's sandbox with <see cref="ModSandbox.Of"/> to check ownership or charge budgets.
/// </summary>
/// <example>
/// <code>
/// ModApi.Register(new VsNodeDefinition(
///     new VsNodeInfo("game.give_gold", "Give Gold", "Game", "Adds gold to the player.", VsNodeKind.Impure),
///     s =&gt; s.ExecIn().In("amount", VsType.Int, "1").ExecOut(),
///     static (ref VsContext c) =&gt; { Player.Gold += Math.Clamp(c.I(0), 0, 100); return 0; }),
///     permission: "economy");
/// </code>
/// </example>
public static class ModApi
{
    private static readonly Dictionary<string, string?> Nodes = new(StringComparer.Ordinal);

    /// <summary>Required prefix of mod API node types (without the dot). Default "game".</summary>
    public static string Namespace { get; set; } = "game";

    /// <summary>
    /// Registers a node with <see cref="VsNodeRegistry"/> and exposes it to mods. Its type id must start with
    /// <c>{Namespace}.</c>; <paramref name="permission"/> null means every mod may use it.
    /// </summary>
    public static void Register(INodeDefinition definition, string? permission = null)
    {
        var id = definition.Info.TypeId;
        if (!id.StartsWith(Namespace + ".", StringComparison.Ordinal))
            throw new ArgumentException($"Mod API node '{id}' must be in the '{Namespace}.' namespace (ModApi.Namespace).", nameof(definition));
        if (permission != null && !ModPermissions.IsKnown(permission))
            throw new ArgumentException($"Unknown permission '{permission}'; define it first with ModPermissions.Define.", nameof(permission));
        VsNodeRegistry.Register(definition);
        lock (Nodes) Nodes[id] = permission;
    }

    /// <summary>Removes a mod API node (from the registry too).</summary>
    public static bool Unregister(string typeId)
    {
        lock (Nodes) if (!Nodes.Remove(typeId)) return false;
        VsNodeRegistry.Unregister(typeId);
        return true;
    }

    /// <summary>Mod API node types and their permission (null = none needed).</summary>
    public static IReadOnlyDictionary<string, string?> Registered { get { lock (Nodes) return new Dictionary<string, string?>(Nodes); } }

    /// <summary>True when the type is a mod API node; <paramref name="permission"/> is its permission (null = none).</summary>
    public static bool TryGetPermission(string typeId, out string? permission) { lock (Nodes) return Nodes.TryGetValue(typeId, out permission); }
}
