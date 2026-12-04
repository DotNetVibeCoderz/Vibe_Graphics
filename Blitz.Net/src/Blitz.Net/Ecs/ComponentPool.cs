using System.Runtime.CompilerServices;

namespace Blitz.Net.Ecs;

internal interface IComponentPool
{
    int Count { get; }
    bool Has(int entity);
    bool Remove(int entity);
    ReadOnlySpan<int> Entities { get; }
    Type ComponentType { get; }
    void CopyBoxed(int from, int to);
    object GetBoxed(int entity);
}

/// <summary>
/// Sparse-set storage for one component type: a dense array of components packed without holes, a
/// parallel dense array of owning entity ids, and a sparse array mapping entity id → dense index.
/// Iteration walks the dense arrays linearly (cache friendly); add, remove and lookup are O(1).
/// </summary>
public sealed class ComponentPool<T> : IComponentPool where T : struct
{
    private int[] _sparse = new int[64];
    private int[] _entities = new int[64];
    private T[] _dense = new T[64];
    private int _count;

    public ComponentPool() => Array.Fill(_sparse, -1);

    public int Count => _count;
    public Type ComponentType => typeof(T);

    /// <summary>Dense component array; valid indices are 0 .. Count-1.</summary>
    public Span<T> Components => _dense.AsSpan(0, _count);
    public ReadOnlySpan<int> Entities => _entities.AsSpan(0, _count);

    /// <summary>Monotonic counter bumped on add/remove, used to detect structural changes during iteration.</summary>
    public int StructureVersion { get; private set; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool Has(int entity) => (uint)entity < (uint)_sparse.Length && _sparse[entity] >= 0;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Get(int entity)
    {
        int i = (uint)entity < (uint)_sparse.Length ? _sparse[entity] : -1;
        if (i < 0) ThrowMissing(entity);
        return ref _dense[i];
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T TryGet(int entity, out bool exists)
    {
        int i = (uint)entity < (uint)_sparse.Length ? _sparse[entity] : -1;
        exists = i >= 0;
        return ref exists ? ref _dense[i] : ref Unsafe.NullRef<T>();
    }

    public ref T Set(int entity, in T value)
    {
        if (entity >= _sparse.Length)
        {
            int old = _sparse.Length;
            Array.Resize(ref _sparse, Math.Max(entity + 1, old * 2));
            _sparse.AsSpan(old).Fill(-1);
        }
        int i = _sparse[entity];
        if (i >= 0) { _dense[i] = value; return ref _dense[i]; }
        if (_count == _dense.Length)
        {
            Array.Resize(ref _dense, _count * 2);
            Array.Resize(ref _entities, _count * 2);
        }
        _sparse[entity] = _count;
        _entities[_count] = entity;
        _dense[_count] = value;
        StructureVersion++;
        return ref _dense[_count++];
    }

    public bool Remove(int entity)
    {
        if (!Has(entity)) return false;
        int i = _sparse[entity], last = --_count;
        // Swap-remove keeps the dense arrays packed.
        if (i != last)
        {
            _dense[i] = _dense[last];
            _entities[i] = _entities[last];
            _sparse[_entities[i]] = i;
        }
        _dense[last] = default;
        _sparse[entity] = -1;
        StructureVersion++;
        return true;
    }

    public void CopyBoxed(int from, int to) { if (Has(from)) Set(to, Get(from)); }
    public object GetBoxed(int entity) => Get(entity);

    private static void ThrowMissing(int entity) =>
        throw new KeyNotFoundException($"Entity {entity} has no {typeof(T).Name} component.");
}
