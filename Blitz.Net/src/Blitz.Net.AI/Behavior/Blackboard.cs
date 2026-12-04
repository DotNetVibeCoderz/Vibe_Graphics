using System.Diagnostics.CodeAnalysis;

namespace Blitz.Net.AI.Behavior;

/// <summary>
/// A strongly typed key into a <see cref="Blackboard"/>. Create keys once (static readonly fields) and reuse them:
/// lookups by key are a single dictionary probe on an int, with no string hashing and no boxing of value types.
/// </summary>
public readonly struct BlackboardKey<T> : IEquatable<BlackboardKey<T>>
{
    /// <summary>Process-wide id, unique per (name, type) pair.</summary>
    public int Id { get; }
    /// <summary>The name this key was created with (for debugging and string lookups).</summary>
    public string Name { get; }

    internal BlackboardKey(int id, string name) { Id = id; Name = name; }

    /// <summary>Returns the key for <paramref name="name"/>; the same name and type always give the same key.</summary>
    public static BlackboardKey<T> Create(string name) => new(BlackboardKeyRegistry.GetId(name, typeof(T)), name);

    public bool Equals(BlackboardKey<T> other) => Id == other.Id;
    public override bool Equals(object? obj) => obj is BlackboardKey<T> k && Equals(k);
    public override int GetHashCode() => Id;
    public override string ToString() => $"{Name}:{typeof(T).Name}";
}

internal static class BlackboardKeyRegistry
{
    private static readonly Dictionary<(string, Type), int> Ids = new();
    private static readonly Lock Gate = new();

    public static int GetId(string name, Type type)
    {
        lock (Gate)
        {
            if (!Ids.TryGetValue((name, type), out int id)) { id = Ids.Count + 1; Ids[(name, type)] = id; }
            return id;
        }
    }
}

/// <summary>
/// Shared memory for a behavior tree / AI agent. Values are stored in typed slots, so reading and writing a
/// <c>float</c> or <c>Vector2</c> never boxes. A slot is allocated the first time a key is written; later
/// writes reuse it, which keeps per-frame blackboard traffic allocation-free.
/// </summary>
public sealed class Blackboard
{
    private abstract class Slot { public abstract object? BoxedValue { get; } public abstract Type ValueType { get; } public string Name = ""; }
    private sealed class Slot<T> : Slot
    {
        public T Value = default!;
        public override object? BoxedValue => Value;
        public override Type ValueType => typeof(T);
    }

    private readonly Dictionary<int, Slot> _slots = new();

    /// <summary>Optional parent: reads fall back to it when a key is missing here (e.g. squad-level memory).</summary>
    public Blackboard? Parent { get; set; }

    /// <summary>Incremented on every write so observers can detect changes cheaply.</summary>
    public int Version { get; private set; }

    public int Count => _slots.Count;

    public void Set<T>(BlackboardKey<T> key, T value)
    {
        if (_slots.TryGetValue(key.Id, out var s)) ((Slot<T>)s).Value = value;
        else _slots[key.Id] = new Slot<T> { Value = value, Name = key.Name };
        Version++;
    }

    public bool TryGet<T>(BlackboardKey<T> key, [MaybeNullWhen(false)] out T value)
    {
        if (_slots.TryGetValue(key.Id, out var s)) { value = ((Slot<T>)s).Value; return true; }
        if (Parent != null) return Parent.TryGet(key, out value);
        value = default;
        return false;
    }

    /// <summary>Returns the value or <paramref name="fallback"/> when the key was never set.</summary>
    public T Get<T>(BlackboardKey<T> key, T fallback = default!) => TryGet(key, out var v) ? v : fallback;

    /// <summary>Returns a reference to the stored value, creating it with <c>default</c> if missing. Useful for counters.</summary>
    public ref T GetRef<T>(BlackboardKey<T> key)
    {
        if (!_slots.TryGetValue(key.Id, out var s)) { s = new Slot<T> { Name = key.Name }; _slots[key.Id] = s; }
        Version++;
        return ref ((Slot<T>)s).Value;
    }

    public bool Has<T>(BlackboardKey<T> key) => _slots.ContainsKey(key.Id) || (Parent?.Has(key) ?? false);
    public bool Remove<T>(BlackboardKey<T> key) { Version++; return _slots.Remove(key.Id); }
    public void Clear() { _slots.Clear(); Version++; }

    // String conveniences (one extra registry lookup). Prefer keys in hot code.
    public void Set<T>(string name, T value) => Set(BlackboardKey<T>.Create(name), value);
    public T Get<T>(string name, T fallback = default!) => Get(BlackboardKey<T>.Create(name), fallback);
    public bool TryGet<T>(string name, [MaybeNullWhen(false)] out T value) => TryGet(BlackboardKey<T>.Create(name), out value);

    /// <summary>Snapshot of all entries as (name, type, boxed value), for debug UIs. Allocates.</summary>
    public IEnumerable<(string Name, Type Type, object? Value)> Entries()
    {
        foreach (var s in _slots.Values) yield return (s.Name, s.ValueType, s.BoxedValue);
    }
}
