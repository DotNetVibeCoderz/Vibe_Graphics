using System.Reflection;

namespace Blitz.Net.Modding;

/// <summary>The game mods are checked against.</summary>
public sealed class ModEnvironment
{
    /// <summary>The game's id; mods declaring another <c>game</c> are rejected. Null accepts any.</summary>
    public string? GameId { get; init; }
    /// <summary>The game's version, checked against each mod's <c>gameVersion</c> range when set.</summary>
    public SemVersion? GameVersion { get; init; }
    /// <summary>The engine version checked against each mod's <c>engine</c> range (default: this Blitz.Net build).</summary>
    public SemVersion EngineVersion { get; init; } = CurrentEngineVersion;

    /// <summary>The version of the Blitz.Net core assembly.</summary>
    public static SemVersion CurrentEngineVersion { get; } = DetectEngine();

    private static SemVersion DetectEngine()
    {
        var info = typeof(Game).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0];
        if (SemVersion.TryParse(info, out var v)) return v;
        var n = typeof(Game).Assembly.GetName().Version;
        return n is null ? new SemVersion(0, 1, 0) : new SemVersion(n.Major, n.Minor, Math.Max(0, n.Build));
    }
}

/// <summary>Result of <see cref="ModResolver.Resolve"/>.</summary>
public sealed class ModResolution
{
    internal ModResolution(IReadOnlyList<ModManifest> order, IReadOnlyList<ModDiagnostic> diagnostics, IReadOnlySet<string> failed)
    {
        LoadOrder = order; Diagnostics = diagnostics; Failed = failed;
    }

    /// <summary>Mods that can load, dependencies first.</summary>
    public IReadOnlyList<ModManifest> LoadOrder { get; }
    /// <summary>Everything found while resolving.</summary>
    public IReadOnlyList<ModDiagnostic> Diagnostics { get; }
    /// <summary>Ids of mods that cannot load.</summary>
    public IReadOnlySet<string> Failed { get; }
    /// <summary>True when every requested mod loads.</summary>
    public bool Success => Failed.Count == 0;
}

/// <summary>
/// Dependency resolution and load order. Checks game and engine compatibility, finds missing and incompatible
/// dependencies (and fails their dependents in turn), detects cycles, then sorts topologically: dependencies first,
/// then <c>loadAfter</c>/<c>loadBefore</c> hints when they do not contradict, then the user's preferred order, then id.
/// The result is deterministic for the same input.
/// </summary>
public static class ModResolver
{
    /// <summary>
    /// Resolves <paramref name="mods"/> (the enabled ones). <paramref name="preferredOrder"/> (mod ids, usually the
    /// saved load order) breaks ties between mods that have no ordering constraint.
    /// </summary>
    public static ModResolution Resolve(IEnumerable<ModManifest> mods, ModEnvironment? environment = null, IReadOnlyList<string>? preferredOrder = null)
    {
        environment ??= new ModEnvironment();
        var diags = new List<ModDiagnostic>();
        var failed = new HashSet<string>(StringComparer.Ordinal);

        // 1. duplicate ids: keep the highest version.
        var byId = new Dictionary<string, ModManifest>(StringComparer.Ordinal);
        foreach (var group in mods.GroupBy(m => m.Id, StringComparer.Ordinal))
        {
            var sorted = group.OrderByDescending(m => m.Version).ToList();
            byId[group.Key] = sorted[0];
            if (sorted.Count > 1)
                diags.Add(ModDiagnostic.Error(ModCodes.DuplicateId, group.Key,
                    $"{sorted.Count} mods use the id '{group.Key}' ({string.Join(", ", sorted.Select(m => m.Version.ToString()))}); only {sorted[0].Version} is loaded."));
        }

        // 2. game and engine.
        foreach (var m in byId.Values)
        {
            if (environment.GameId != null && m.Game != null && !string.Equals(m.Game, environment.GameId, StringComparison.Ordinal))
                Fail(m.Id, ModCodes.WrongGame, $"the mod is for game '{m.Game}', not '{environment.GameId}'.");
            else if (!m.Engine.Contains(environment.EngineVersion))
                Fail(m.Id, ModCodes.EngineIncompatible, $"the mod needs engine {m.Engine}, but this is Blitz.Net {environment.EngineVersion}.");
            else if (environment.GameVersion is { } gv && !m.GameVersion.Contains(gv))
                Fail(m.Id, ModCodes.EngineIncompatible, $"the mod needs game version {m.GameVersion}, but this is {gv}.");
        }

        // 3. dependencies present and in range.
        foreach (var m in byId.Values)
        {
            foreach (var d in m.Dependencies)
            {
                if (d.Id == m.Id) { Fail(m.Id, ModCodes.SelfDependency, "the mod depends on itself."); continue; }
                if (!byId.TryGetValue(d.Id, out var dep))
                {
                    if (!d.Optional) Fail(m.Id, ModCodes.MissingDependency, $"requires '{d.Id}' {d.Range}, which is not installed or not enabled.");
                    continue;
                }
                if (!d.Range.Contains(dep.Version))
                    Fail(m.Id, ModCodes.IncompatibleDependency, $"requires '{d.Id}' {d.Range}, but version {dep.Version} is installed.");
            }
        }
        Cascade();

        // 4. cycles among what is left (Tarjan's strongly connected components over dependency edges).
        var alive = byId.Values.Where(m => !failed.Contains(m.Id)).OrderBy(m => m.Id, StringComparer.Ordinal).ToList();
        foreach (var scc in StronglyConnected(alive, byId))
        {
            var path = string.Join(" -> ", scc.Append(scc[0]));
            foreach (var id in scc) Fail(id, ModCodes.DependencyCycle, $"dependency cycle: {path}.");
        }
        Cascade();
        alive = byId.Values.Where(m => !failed.Contains(m.Id)).ToList();

        // 5. topological order: hard edges (dependencies), then hints that keep the graph acyclic.
        var rank = new Dictionary<string, int>(StringComparer.Ordinal);
        if (preferredOrder != null) for (int i = 0; i < preferredOrder.Count; i++) rank.TryAdd(preferredOrder[i], i);
        var succ = alive.ToDictionary(m => m.Id, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var m in alive)
            foreach (var d in m.Dependencies)
                if (succ.ContainsKey(d.Id)) succ[d.Id].Add(m.Id);
        foreach (var m in alive.OrderBy(m => m.Id, StringComparer.Ordinal))
        {
            foreach (var after in m.LoadAfter) AddHint(after, m.Id, m.Id, $"loadAfter '{after}'");
            foreach (var before in m.LoadBefore) AddHint(m.Id, before, m.Id, $"loadBefore '{before}'");
        }

        var indeg = alive.ToDictionary(m => m.Id, _ => 0, StringComparer.Ordinal);
        foreach (var (_, s) in succ) foreach (var t in s) indeg[t]++;
        var ready = new SortedSet<(int, string)>(Comparer<(int, string)>.Create((a, b) => a.Item1 != b.Item1 ? a.Item1.CompareTo(b.Item1) : string.CompareOrdinal(a.Item2, b.Item2)));
        int Rank(string id) => rank.TryGetValue(id, out var r) ? r : int.MaxValue;
        foreach (var (id, n) in indeg) if (n == 0) ready.Add((Rank(id), id));
        var order = new List<ModManifest>();
        while (ready.Count > 0)
        {
            var next = ready.Min;
            ready.Remove(next);
            order.Add(byId[next.Item2]);
            foreach (var t in succ[next.Item2])
                if (--indeg[t] == 0) ready.Add((Rank(t), t));
        }
        return new ModResolution(order, diags, failed);

        void Fail(string id, string code, string message)
        {
            diags.Add(ModDiagnostic.Error(code, id, message));
            failed.Add(id);
        }

        void Cascade()
        {
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var m in byId.Values.OrderBy(m => m.Id, StringComparer.Ordinal))
                {
                    if (failed.Contains(m.Id)) continue;
                    var bad = m.Dependencies.FirstOrDefault(d => failed.Contains(d.Id) && (!d.Optional || byId.ContainsKey(d.Id)));
                    if (bad == null) continue;
                    Fail(m.Id, ModCodes.DependencyFailed, $"depends on '{bad.Id}', which cannot load.");
                    changed = true;
                }
            }
        }

        void AddHint(string from, string to, string owner, string what)
        {
            if (!succ.ContainsKey(from) || !succ.ContainsKey(to) || from == to || succ[from].Contains(to)) return;
            if (Reaches(to, from))
            {
                diags.Add(ModDiagnostic.Warn(ModCodes.HintIgnored, owner, $"{what} is ignored: it contradicts a dependency or another hint."));
                return;
            }
            succ[from].Add(to);
        }

        bool Reaches(string start, string goal)
        {
            var stack = new Stack<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            stack.Push(start);
            while (stack.Count > 0)
            {
                var n = stack.Pop();
                if (n == goal) return true;
                if (!seen.Add(n)) continue;
                foreach (var s in succ[n]) stack.Push(s);
            }
            return false;
        }
    }

    private static List<List<string>> StronglyConnected(List<ModManifest> mods, Dictionary<string, ModManifest> byId)
    {
        var alive = mods.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var result = new List<List<string>>();
        int counter = 0;

        IEnumerable<string> Deps(string id) => byId[id].Dependencies.Select(d => d.Id).Where(alive.Contains).Order(StringComparer.Ordinal);

        void Visit(string v)
        {
            index[v] = low[v] = counter++;
            stack.Push(v); onStack.Add(v);
            foreach (var w in Deps(v))
            {
                if (!index.ContainsKey(w)) { Visit(w); low[v] = Math.Min(low[v], low[w]); }
                else if (onStack.Contains(w)) low[v] = Math.Min(low[v], index[w]);
            }
            if (low[v] != index[v]) return;
            var scc = new List<string>();
            string x;
            do { x = stack.Pop(); onStack.Remove(x); scc.Add(x); } while (x != v);
            if (scc.Count > 1)
            {
                // Report the cycle in dependency order starting from the smallest id: a -> b means a requires b.
                var start = scc.Min(StringComparer.Ordinal)!;
                var ordered = new List<string> { start };
                var cur = start;
                while (true)
                {
                    var next = Deps(cur).FirstOrDefault(d => scc.Contains(d) && !ordered.Contains(d));
                    if (next == null) break;
                    ordered.Add(next); cur = next;
                }
                foreach (var s in scc.Order(StringComparer.Ordinal)) if (!ordered.Contains(s)) ordered.Add(s);
                result.Add(ordered);
            }
        }

        foreach (var id in alive.Order(StringComparer.Ordinal)) if (!index.ContainsKey(id)) Visit(id);
        return result;
    }
}
