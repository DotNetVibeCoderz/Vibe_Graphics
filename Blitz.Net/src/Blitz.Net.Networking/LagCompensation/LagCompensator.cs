using System.Numerics;

namespace Blitz.Net.Networking;

/// <summary>An entity position rewound to a past time.</summary>
public readonly record struct RewoundEntity(int Id, Vector2 Position);

/// <summary>
/// Server-side lag compensation ("favour the shooter"): the server records every entity's position each tick; when a
/// client reports a shot, the server rewinds targets to what that client was seeing — <c>now - rtt/2 - interpolation
/// delay</c> — and tests the hit against those positions.
/// </summary>
/// <example>
/// <code>
/// // every server tick
/// foreach (var e in entities) lag.Record(serverTime, e.Id, e.Position);
/// // when a fire command arrives from a client
/// double viewTime = LagCompensator.ComputeViewTime(serverTime, client.Rtt, interpolationDelay: 0.1);
/// if (lag.Raycast(viewTime, origin, direction, 800, hitRadius: 12, out int hitId, out _, ignoreId: shooterId)) ...
/// </code>
/// </example>
public sealed class LagCompensator
{
    private readonly Dictionary<int, HistoryBuffer<Vector2>> _histories = [];
    private readonly int _capacity;

    /// <summary>Creates a compensator.</summary>
    /// <param name="historySeconds">How far back to allow rewinding (cap it — rewinding too far is unfair to targets).</param>
    /// <param name="tickRate">Server ticks per second (used to size the buffers).</param>
    public LagCompensator(double historySeconds = 1.0, int tickRate = 60)
    {
        MaxRewindSeconds = historySeconds;
        _capacity = Math.Max(4, (int)Math.Ceiling(historySeconds * tickRate) + 2);
    }

    /// <summary>Requests older than this are clamped.</summary>
    public double MaxRewindSeconds { get; set; }

    /// <summary>Tracked entity ids.</summary>
    public IEnumerable<int> Entities => _histories.Keys;

    /// <summary>Records an entity's position at server time <paramref name="time"/>.</summary>
    public void Record(double time, int id, Vector2 position)
    {
        if (!_histories.TryGetValue(id, out var h))
        {
            h = HistoryBuffer.ForVector2(_capacity);
            _histories[id] = h;
        }
        h.Add(time, position);
    }

    /// <summary>Stops tracking an entity (despawned).</summary>
    public bool Remove(int id) => _histories.Remove(id);

    /// <summary>The time a client was looking at when it acted.</summary>
    /// <param name="serverTime">Server time when the command arrived.</param>
    /// <param name="rttSeconds">Client round-trip time.</param>
    /// <param name="interpolationDelay">Client snapshot interpolation delay.</param>
    public static double ComputeViewTime(double serverTime, double rttSeconds, double interpolationDelay)
        => serverTime - rttSeconds * 0.5 - interpolationDelay;

    private double Clamp(double time, HistoryBuffer<Vector2> h)
    {
        double newest = h.NewestTime;
        return Math.Max(time, newest - MaxRewindSeconds);
    }

    /// <summary>Position of an entity at a past time (interpolated between recorded ticks).</summary>
    public bool TryGetPosition(int id, double time, out Vector2 position)
    {
        if (!_histories.TryGetValue(id, out var h) || h.Count == 0) { position = default; return false; }
        h.TrySample(Clamp(time, h), out position);
        return true;
    }

    /// <summary>Writes every entity's rewound position into <paramref name="destination"/>; returns the count written.</summary>
    public int Rewind(double time, Span<RewoundEntity> destination)
    {
        int n = 0;
        foreach (var (id, h) in _histories)
        {
            if (n >= destination.Length) break;
            if (h.Count == 0) continue;
            h.TrySample(Clamp(time, h), out var p);
            destination[n++] = new RewoundEntity(id, p);
        }
        return n;
    }

    /// <summary>True if <paramref name="point"/> was within <paramref name="radius"/> of the target at the view time.</summary>
    public bool CheckHit(int targetId, double viewTime, Vector2 point, float radius)
        => TryGetPosition(targetId, viewTime, out var p) && Vector2.DistanceSquared(p, point) <= radius * radius;

    /// <summary>
    /// Ray (hitscan) test against all rewound entities modelled as circles. Returns the closest hit.
    /// </summary>
    public bool Raycast(double viewTime, Vector2 origin, Vector2 direction, float maxDistance, float hitRadius,
        out int hitId, out float hitDistance, int ignoreId = int.MinValue)
    {
        hitId = 0; hitDistance = float.MaxValue;
        if (direction == Vector2.Zero) return false;
        var dir = Vector2.Normalize(direction);
        bool hit = false;
        foreach (var (id, h) in _histories)
        {
            if (id == ignoreId || h.Count == 0) continue;
            h.TrySample(Clamp(viewTime, h), out var c);
            // Ray-circle intersection.
            var oc = origin - c;
            float b = Vector2.Dot(oc, dir);
            float cc = oc.LengthSquared() - hitRadius * hitRadius;
            float disc = b * b - cc;
            if (disc < 0) continue;
            float t = -b - MathF.Sqrt(disc);
            if (t < 0) t = cc <= 0 ? 0 : -b + MathF.Sqrt(disc); // origin inside the circle
            if (t < 0 || t > maxDistance || t >= hitDistance) continue;
            hitDistance = t;
            hitId = id;
            hit = true;
        }
        return hit;
    }
}

/// <summary>
/// Client-side snapshot interpolation: buffers server snapshots and renders the world slightly in the past
/// (<see cref="InterpolationDelay"/>), always between two received snapshots, so motion stays smooth despite jitter and
/// occasional loss. The render clock is nudged faster/slower to keep the delay stable without visible jumps.
/// </summary>
public sealed class SnapshotInterpolator<T>
{
    private readonly HistoryBuffer<T> _buffer;
    private double _renderTime = double.NaN;

    public SnapshotInterpolator(int capacity, Interpolator<T> interpolator, double interpolationDelay = 0.1)
    {
        _buffer = new HistoryBuffer<T>(capacity, interpolator);
        InterpolationDelay = interpolationDelay;
    }

    /// <summary>How far behind the newest snapshot to render (typically 2–3 snapshot intervals).</summary>
    public double InterpolationDelay { get; set; }

    /// <summary>Current render time on the server's clock.</summary>
    public double RenderTime => _renderTime;

    /// <summary>Snapshots buffered.</summary>
    public int Count => _buffer.Count;

    /// <summary>Adds a snapshot stamped with the server time it describes.</summary>
    public void AddSnapshot(double serverTime, in T value)
    {
        _buffer.Add(serverTime, value);
        if (double.IsNaN(_renderTime)) _renderTime = serverTime - InterpolationDelay;
    }

    /// <summary>Advances the render clock by <paramref name="deltaTime"/> real seconds.</summary>
    public void Update(double deltaTime)
    {
        if (double.IsNaN(_renderTime) || _buffer.Count == 0) return;
        double target = _buffer.NewestTime - InterpolationDelay;
        double error = target - _renderTime;
        if (Math.Abs(error) > 0.25 + InterpolationDelay) _renderTime = target; // way off (pause, big spike): snap
        else _renderTime += deltaTime * Math.Clamp(1.0 + error * 2.0, 0.9, 1.1); // gently time-warp toward target
        _buffer.TrimBefore(_renderTime - 1.0);
    }

    /// <summary>Interpolated value at the current render time.</summary>
    public bool TrySample(out T value)
    {
        if (double.IsNaN(_renderTime)) { value = default!; return false; }
        _buffer.TrySample(_renderTime, out value);
        return true;
    }
}
