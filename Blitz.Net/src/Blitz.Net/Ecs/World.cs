using System.Runtime.CompilerServices;

namespace Blitz.Net.Ecs;

public delegate void ForEachAction<T1>(Entity entity, ref T1 c1);
public delegate void ForEachAction<T1, T2>(Entity entity, ref T1 c1, ref T2 c2);
public delegate void ForEachAction<T1, T2, T3>(Entity entity, ref T1 c1, ref T2 c2, ref T3 c3);

/// <summary>Assigns each component type a small dense integer so pools live in an array, not a dictionary.</summary>
internal static class ComponentTypeId
{
    private static int _next;
    public static int Count => Volatile.Read(ref _next);
    internal static int Allocate() => Interlocked.Increment(ref _next) - 1;
}

internal static class ComponentTypeId<T> where T : struct
{
    public static readonly int Id = ComponentTypeId.Allocate();
}

/// <summary>
/// The ECS world: entities, their components (sparse-set storage, one pool per type), singleton
/// resources and a command buffer for structural changes made while iterating.
/// Component types are plain structs; there is no reflection anywhere, so it is Native AOT and trimming safe.
/// </summary>
public sealed class World
{
    private int[] _versions = new int[256];
    private bool[] _alive = new bool[256];
    private readonly Stack<int> _free = new();
    private int _nextId;
    private IComponentPool?[] _pools = new IComponentPool?[32];
    private readonly Dictionary<Type, object> _resources = [];

    public int EntityCount { get; private set; }

    /// <summary>Deferred structural changes; applied by <see cref="FlushCommands"/> (the scheduler does it after each stage).</summary>
    public CommandBuffer Commands { get; }

    public World() => Commands = new CommandBuffer(this);

    // ----------------------------------------------------------------- entities

    public Entity CreateEntity()
    {
        int id = _free.Count > 0 ? _free.Pop() : _nextId++;
        if (id >= _versions.Length)
        {
            Array.Resize(ref _versions, _versions.Length * 2);
            Array.Resize(ref _alive, _alive.Length * 2);
        }
        _alive[id] = true;
        EntityCount++;
        return new Entity(id, _versions[id]);
    }

    public Entity CreateEntity<T1>(in T1 c1) where T1 : struct
    {
        var e = CreateEntity(); Add(e, c1); return e;
    }

    public Entity CreateEntity<T1, T2>(in T1 c1, in T2 c2) where T1 : struct where T2 : struct
    {
        var e = CreateEntity(); Add(e, c1); Add(e, c2); return e;
    }

    public Entity CreateEntity<T1, T2, T3>(in T1 c1, in T2 c2, in T3 c3) where T1 : struct where T2 : struct where T3 : struct
    {
        var e = CreateEntity(); Add(e, c1); Add(e, c2); Add(e, c3); return e;
    }

    public bool IsAlive(Entity e) => e.Id >= 0 && e.Id < _nextId && _alive[e.Id] && _versions[e.Id] == e.Version;

    public void Destroy(Entity e)
    {
        if (!IsAlive(e)) return;
        foreach (var pool in _pools) pool?.Remove(e.Id);
        _alive[e.Id] = false;
        _versions[e.Id]++;
        _free.Push(e.Id);
        EntityCount--;
    }

    /// <summary>Copies all components of <paramref name="source"/> onto a new entity.</summary>
    public Entity Clone(Entity source)
    {
        var e = CreateEntity();
        foreach (var pool in _pools) pool?.CopyBoxed(source.Id, e.Id);
        return e;
    }

    /// <summary>Component types currently attached to an entity (for inspectors and debugging).</summary>
    public IEnumerable<(Type Type, object Value)> Inspect(Entity e)
    {
        foreach (var pool in _pools)
            if (pool != null && pool.Has(e.Id)) yield return (pool.ComponentType, pool.GetBoxed(e.Id));
    }

    // ----------------------------------------------------------------- components

    public ComponentPool<T> Pool<T>() where T : struct
    {
        int id = ComponentTypeId<T>.Id;
        if (id >= _pools.Length) Array.Resize(ref _pools, Math.Max(id + 1, _pools.Length * 2));
        return (ComponentPool<T>)(_pools[id] ??= new ComponentPool<T>());
    }

    public ref T Add<T>(Entity e, in T component = default) where T : struct
    {
        CheckAlive(e);
        return ref Pool<T>().Set(e.Id, component);
    }

    /// <summary>Adds or replaces.</summary>
    public ref T Set<T>(Entity e, in T component) where T : struct => ref Add(e, component);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref T Get<T>(Entity e) where T : struct => ref Pool<T>().Get(e.Id);

    public bool Has<T>(Entity e) where T : struct => IsAlive(e) && Pool<T>().Has(e.Id);

    public bool TryGet<T>(Entity e, out T component) where T : struct
    {
        ref T r = ref Pool<T>().TryGet(e.Id, out bool ok);
        component = ok && IsAlive(e) ? r : default;
        return ok;
    }

    public bool Remove<T>(Entity e) where T : struct => Pool<T>().Remove(e.Id);

    public int Count<T>() where T : struct => Pool<T>().Count;

    private void CheckAlive(Entity e)
    {
        if (!IsAlive(e)) throw new InvalidOperationException($"{e} is not alive.");
    }

    internal Entity EntityAt(int id) => new(id, _versions[id]);

    // ----------------------------------------------------------------- resources

    /// <summary>Stores a world-wide singleton (gravity settings, score, the input state, ...).</summary>
    public void SetResource<T>(T value) where T : notnull => _resources[typeof(T)] = value;
    public T GetResource<T>() where T : notnull => (T)_resources[typeof(T)];
    public bool TryGetResource<T>(out T value) where T : notnull
    {
        if (_resources.TryGetValue(typeof(T), out var o)) { value = (T)o; return true; }
        value = default!; return false;
    }

    // ----------------------------------------------------------------- queries

    /// <summary>Enumerates entities having <typeparamref name="T1"/>.</summary>
    public Query<T1> Query<T1>() where T1 : struct => new(this);
    public Query<T1, T2> Query<T1, T2>() where T1 : struct where T2 : struct => new(this);
    public Query<T1, T2, T3> Query<T1, T2, T3>() where T1 : struct where T2 : struct where T3 : struct => new(this);

    public void ForEach<T1>(ForEachAction<T1> action) where T1 : struct
    {
        var p1 = Pool<T1>();
        var comps = p1.Components;
        var ents = p1.Entities;
        for (int i = 0; i < ents.Length; i++) action(EntityAt(ents[i]), ref comps[i]);
    }

    public void ForEach<T1, T2>(ForEachAction<T1, T2> action) where T1 : struct where T2 : struct
    {
        var p1 = Pool<T1>(); var p2 = Pool<T2>();
        // Iterate the smaller pool and probe the other.
        if (p1.Count <= p2.Count)
        {
            var ents = p1.Entities; var c1 = p1.Components;
            for (int i = 0; i < ents.Length; i++)
            {
                ref T2 b = ref p2.TryGet(ents[i], out bool ok);
                if (ok) action(EntityAt(ents[i]), ref c1[i], ref b);
            }
        }
        else
        {
            var ents = p2.Entities; var c2 = p2.Components;
            for (int i = 0; i < ents.Length; i++)
            {
                ref T1 a = ref p1.TryGet(ents[i], out bool ok);
                if (ok) action(EntityAt(ents[i]), ref a, ref c2[i]);
            }
        }
    }

    public void ForEach<T1, T2, T3>(ForEachAction<T1, T2, T3> action) where T1 : struct where T2 : struct where T3 : struct
    {
        var p1 = Pool<T1>(); var p2 = Pool<T2>(); var p3 = Pool<T3>();
        var ents = p1.Entities; var c1 = p1.Components;
        for (int i = 0; i < ents.Length; i++)
        {
            ref T2 b = ref p2.TryGet(ents[i], out bool ok2);
            if (!ok2) continue;
            ref T3 c = ref p3.TryGet(ents[i], out bool ok3);
            if (ok3) action(EntityAt(ents[i]), ref c1[i], ref b, ref c);
        }
    }

    /// <summary>
    /// Runs <paramref name="action"/> over all entities with both components on worker threads, chunked over
    /// the dense array of <typeparamref name="T1"/>. The action may freely mutate the two components of
    /// its own entity; structural changes must go through <see cref="Commands"/>.
    /// </summary>
    public void ParallelForEach<T1, T2>(ForEachAction<T1, T2> action, int batchSize = 512) where T1 : struct where T2 : struct
    {
        var p1 = Pool<T1>(); var p2 = Pool<T2>();
        int count = p1.Count;
        if (count < 1024 || !Jobs.JobScheduler.Enabled) { ForEach(action); return; }
        int batches = (count + batchSize - 1) / batchSize;
        Parallel.For(0, batches, b =>
        {
            var ents = p1.Entities; var c1 = p1.Components;
            int end = Math.Min(count, (b + 1) * batchSize);
            for (int i = b * batchSize; i < end; i++)
            {
                ref T2 c2 = ref p2.TryGet(ents[i], out bool ok);
                if (ok) action(EntityAt(ents[i]), ref c1[i], ref c2);
            }
        });
    }

    public void ParallelForEach<T1>(ForEachAction<T1> action, int batchSize = 512) where T1 : struct
    {
        var p1 = Pool<T1>();
        int count = p1.Count;
        if (count < 1024 || !Jobs.JobScheduler.Enabled) { ForEach(action); return; }
        int batches = (count + batchSize - 1) / batchSize;
        Parallel.For(0, batches, b =>
        {
            var ents = p1.Entities; var c1 = p1.Components;
            int end = Math.Min(count, (b + 1) * batchSize);
            for (int i = b * batchSize; i < end; i++) action(EntityAt(ents[i]), ref c1[i]);
        });
    }

    public void FlushCommands() => Commands.Playback();
}

/// <summary>Enumerator over entities that have <typeparamref name="T1"/>. Use with <c>foreach</c>.</summary>
public readonly ref struct Query<T1> where T1 : struct
{
    private readonly World _world;
    internal Query(World world) => _world = world;
    public Enumerator GetEnumerator() => new(_world, _world.Pool<T1>());
    public int Count => _world.Pool<T1>().Count;

    public ref struct Enumerator
    {
        private readonly World _w; private readonly ComponentPool<T1> _p; private int _i;
        internal Enumerator(World w, ComponentPool<T1> p) { _w = w; _p = p; _i = p.Count; }
        // Iterates backwards so destroying the current entity mid-loop is safe.
        public bool MoveNext() { _i--; if (_i >= _p.Count) _i = _p.Count - 1; return _i >= 0; }
        public Entity Current => _w.EntityAt(_p.Entities[_i]);
    }
}

public readonly ref struct Query<T1, T2> where T1 : struct where T2 : struct
{
    private readonly World _world;
    internal Query(World world) => _world = world;
    public Enumerator GetEnumerator() => new(_world, _world.Pool<T1>(), _world.Pool<T2>());

    public ref struct Enumerator
    {
        private readonly World _w; private readonly ComponentPool<T1> _p1; private readonly ComponentPool<T2> _p2; private int _i;
        internal Enumerator(World w, ComponentPool<T1> p1, ComponentPool<T2> p2) { _w = w; _p1 = p1; _p2 = p2; _i = p1.Count; }
        public bool MoveNext()
        {
            while (true)
            {
                _i--;
                if (_i >= _p1.Count) _i = _p1.Count - 1;
                if (_i < 0) return false;
                if (_p2.Has(_p1.Entities[_i])) return true;
            }
        }
        public Entity Current => _w.EntityAt(_p1.Entities[_i]);
    }
}

public readonly ref struct Query<T1, T2, T3> where T1 : struct where T2 : struct where T3 : struct
{
    private readonly World _world;
    internal Query(World world) => _world = world;
    public Enumerator GetEnumerator() => new(_world, _world.Pool<T1>(), _world.Pool<T2>(), _world.Pool<T3>());

    public ref struct Enumerator
    {
        private readonly World _w; private readonly ComponentPool<T1> _p1; private readonly ComponentPool<T2> _p2; private readonly ComponentPool<T3> _p3; private int _i;
        internal Enumerator(World w, ComponentPool<T1> p1, ComponentPool<T2> p2, ComponentPool<T3> p3) { _w = w; _p1 = p1; _p2 = p2; _p3 = p3; _i = p1.Count; }
        public bool MoveNext()
        {
            while (true)
            {
                _i--;
                if (_i >= _p1.Count) _i = _p1.Count - 1;
                if (_i < 0) return false;
                int e = _p1.Entities[_i];
                if (_p2.Has(e) && _p3.Has(e)) return true;
            }
        }
        public Entity Current => _w.EntityAt(_p1.Entities[_i]);
    }
}
