namespace Blitz.Net.Ecs;

/// <summary>
/// Records structural changes (create, destroy, add, remove) so they can be requested from inside
/// iteration or from parallel systems, then applied in one place. Thread-safe for recording.
/// </summary>
public sealed class CommandBuffer
{
    private readonly World _world;
    private readonly List<Action<World>> _commands = [];
    private readonly Lock _lock = new();

    internal CommandBuffer(World world) => _world = world;

    public int Count { get { lock (_lock) return _commands.Count; } }

    public void Destroy(Entity e) { lock (_lock) _commands.Add(w => w.Destroy(e)); }

    public void Add<T>(Entity e, T component) where T : struct
    {
        lock (_lock) _commands.Add(w => { if (w.IsAlive(e)) w.Add(e, component); });
    }

    public void Remove<T>(Entity e) where T : struct { lock (_lock) _commands.Add(w => w.Remove<T>(e)); }

    /// <summary>Creates an entity at playback time and lets <paramref name="init"/> populate it.</summary>
    public void Create(Action<World, Entity> init) { lock (_lock) _commands.Add(w => init(w, w.CreateEntity())); }

    public void Playback()
    {
        Action<World>[] cmds;
        lock (_lock) { if (_commands.Count == 0) return; cmds = [.. _commands]; _commands.Clear(); }
        foreach (var c in cmds) c(_world);
    }
}
