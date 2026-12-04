using System.Numerics;

namespace Blitz.Net.Physics;

public sealed partial class ManagedPhysicsWorld
{
    internal struct ContactData
    {
        public int A, B;          // body indices; A holds the polygon when shapes are mixed
        public ulong Key;
        public Manifold M;
        public bool Touching, Sensor;
        public float Friction, Restitution;
    }

    private ContactData[] _contacts = new ContactData[128];
    private int _contactCount;
    private readonly Dictionary<ulong, int> _contactLookup = new();
    private readonly List<int> _moveBuffer = new();
    private readonly List<ulong> _pairBuffer = new();
    private readonly Dictionary<ulong, int> _jointPairs = new(); // body pairs connected by joints (no collision)

    private ContactEvent[] _beginEvents = new ContactEvent[32];
    private ContactEvent[] _endEvents = new ContactEvent[32];
    private int _beginCount, _endCount;
    private readonly List<ContactEvent> _pendingEnd = new();
    private bool _destroying;

    public ReadOnlySpan<ContactEvent> ContactBeginEvents => _beginEvents.AsSpan(0, _beginCount);
    public ReadOnlySpan<ContactEvent> ContactEndEvents => _endEvents.AsSpan(0, _endCount);

    /// <summary>Number of broad-phase pairs currently tracked (touching or not).</summary>
    public int ContactCount => _contactCount;

    private static ulong PairKey(int a, int b) => a < b ? (ulong)(uint)a << 32 | (uint)b : (ulong)(uint)b << 32 | (uint)a;

    private void MarkMoved(int index)
    {
        ref var b = ref _bodies[index];
        if (b.InMoveBuffer) return;
        b.InMoveBuffer = true;
        _moveBuffer.Add(index);
    }

    private bool ShouldCollide(int ia, int ib)
    {
        ref var a = ref _bodies[ia];
        ref var b = ref _bodies[ib];
        if (a.Type == BodyType.Static && b.Type == BodyType.Static) return false;
        bool anyDynamic = a.Type == BodyType.Dynamic || b.Type == BodyType.Dynamic;
        bool anySensor = a.IsSensor || b.IsSensor;
        // Kinematic/static pairs only matter for sensors (an Area2D detecting a character).
        if (!anyDynamic && !anySensor) return false;
        if ((a.Category & b.Mask) == 0 || (b.Category & a.Mask) == 0) return false;
        if (_jointPairs.Count > 0 && _jointPairs.ContainsKey(PairKey(ia, ib))) return false;
        return true;
    }

    private struct PairCollector : ITreeQueryCallback
    {
        public ManagedPhysicsWorld World;
        public int Self;
        public bool QueryCallback(int proxyId)
        {
            int other = World._tree.GetUserData(proxyId);
            if (other == Self) return true;
            // If both moved, only the lower index adds the pair (avoids duplicates).
            if (World._bodies[other].InMoveBuffer && other < Self) return true;
            World._pairBuffer.Add(PairKey(Self, other));
            return true;
        }
    }

    /// <summary>Finds new overlapping pairs for proxies that moved and creates contacts for them.</summary>
    private void UpdatePairs()
    {
        _pairBuffer.Clear();
        var cb = new PairCollector { World = this };
        foreach (int index in _moveBuffer)
        {
            cb.Self = index;
            _tree.Query(_tree.GetFatAabb(_bodies[index].ProxyId), ref cb);
        }
        foreach (int index in _moveBuffer) _bodies[index].InMoveBuffer = false;
        _moveBuffer.Clear();
        if (_pairBuffer.Count == 0) return;
        _pairBuffer.Sort(); // deterministic creation order
        ulong last = ulong.MaxValue;
        foreach (var key in _pairBuffer)
        {
            if (key == last) continue;
            last = key;
            if (_contactLookup.ContainsKey(key)) continue;
            int a = (int)(key >> 32), b = (int)(uint)key;
            if (!ShouldCollide(a, b)) continue;
            CreateContact(a, b, key);
        }
    }

    private void CreateContact(int a, int b, ulong key)
    {
        // The narrow phase expects the polygon first when a polygon meets a circle.
        if (_bodies[a].Shape.Type == ShapeType.Circle && _bodies[b].Shape.Type != ShapeType.Circle) (a, b) = (b, a);
        if (_contactCount == _contacts.Length) Array.Resize(ref _contacts, _contacts.Length * 2);
        ref var c = ref _contacts[_contactCount];
        c = default;
        c.A = a; c.B = b; c.Key = key;
        c.Sensor = _bodies[a].IsSensor || _bodies[b].IsSensor;
        c.Friction = MathF.Sqrt(_bodies[a].Friction * _bodies[b].Friction);
        c.Restitution = MathF.Max(_bodies[a].Restitution, _bodies[b].Restitution);
        _contactLookup[key] = _contactCount;
        _contactCount++;
    }

    private void DestroyContact(int index)
    {
        ref var c = ref _contacts[index];
        if (c.Touching) PushEnd(c.A, c.B, c.Sensor);
        _contactLookup.Remove(c.Key);
        int last = --_contactCount;
        if (index != last)
        {
            _contacts[index] = _contacts[last];
            _contactLookup[_contacts[index].Key] = index;
        }
    }

    private void PushBegin(int a, int b, bool sensor)
    {
        if (_beginCount == _beginEvents.Length) Array.Resize(ref _beginEvents, _beginEvents.Length * 2);
        _beginEvents[_beginCount++] = new ContactEvent(HandleOf(a), HandleOf(b), sensor);
    }

    private void PushEnd(int a, int b, bool sensor)
    {
        if (_destroying)
        {
            // Destroyed between steps: report with the next step's events (same timing as the Rapier backend).
            _pendingEnd.Add(new ContactEvent(HandleOf(a), HandleOf(b), sensor));
            return;
        }
        if (_endCount == _endEvents.Length) Array.Resize(ref _endEvents, _endEvents.Length * 2);
        _endEvents[_endCount++] = new ContactEvent(HandleOf(a), HandleOf(b), sensor);
    }

    /// <summary>Narrow phase: refreshes every contact's manifold and raises begin/end events.</summary>
    private void Collide(float h)
    {
        float slop = _settings.LinearSlop;
        Span<Vector2> wp = stackalloc Vector2[2];
        Span<float> ws = stackalloc float[2];
        int i = 0;
        while (i < _contactCount)
        {
            ref var c = ref _contacts[i];
            ref var ba = ref _bodies[c.A];
            ref var bb = ref _bodies[c.B];
            if (!ShouldCollide(c.A, c.B) || !_tree.GetFatAabb(ba.ProxyId).Overlaps(_tree.GetFatAabb(bb.ProxyId)))
            {
                DestroyContact(i);
                continue; // the last contact was swapped into i
            }
            // Material may have changed since creation.
            c.Sensor = ba.IsSensor || bb.IsSensor;
            c.Friction = MathF.Sqrt(ba.Friction * bb.Friction);
            c.Restitution = MathF.Max(ba.Restitution, bb.Restitution);

            bool wasTouching = c.Touching;
            var old = c.M;
            // Speculative margin: points up to the distance the bodies can close this step are kept, and the
            // solver lets them approach exactly that far. This stops fast bodies tunnelling through thin geometry.
            float speculative = MathF.Min((ba.V - bb.V).Length() * h, _settings.MaxTranslation);
            Collision.Collide(ref c.M, ba.Shape, ba.Xf, bb.Shape, bb.Xf, c.Sensor ? 0f : slop + speculative);
            bool touching = c.M.PointCount > 0;
            if (!c.Sensor && touching)
            {
                // Speculative points do not count as touching for events.
                Collision.WorldManifold(c.M, ba.Xf, RadiusOf(ba), bb.Xf, RadiusOf(bb), out _, wp, ws);
                touching = ws[0] <= slop || (c.M.PointCount > 1 && ws[1] <= slop);
            }
            if (!c.Sensor)
            {
                // Carry accumulated impulses over to matching points (warm starting).
                for (int p = 0; p < c.M.PointCount; p++)
                {
                    ref var np = ref c.M.Point(p);
                    np.NormalImpulse = 0; np.TangentImpulse = 0;
                    for (int q = 0; q < old.PointCount; q++)
                    {
                        ref var op = ref old.Point(q);
                        if (op.Id == np.Id) { np.NormalImpulse = op.NormalImpulse; np.TangentImpulse = op.TangentImpulse; break; }
                    }
                }
            }
            c.Touching = touching;
            if (touching && !wasTouching) PushBegin(c.A, c.B, c.Sensor);
            else if (!touching && wasTouching) PushEnd(c.A, c.B, c.Sensor);
            i++;
        }
    }

    public int GetContactPoints(Span<ContactPoint> results)
    {
        int n = 0;
        Span<Vector2> pts = stackalloc Vector2[2];
        Span<float> seps = stackalloc float[2];
        for (int i = 0; i < _contactCount && n < results.Length; i++)
        {
            ref var c = ref _contacts[i];
            if (!c.Touching || c.Sensor) continue;
            ref var a = ref _bodies[c.A];
            ref var b = ref _bodies[c.B];
            Collision.WorldManifold(c.M, a.Xf, RadiusOf(a), b.Xf, RadiusOf(b), out var normal, pts, seps);
            for (int p = 0; p < c.M.PointCount && n < results.Length; p++)
                if (seps[p] <= _settings.LinearSlop) results[n++] = new ContactPoint { Point = pts[p], Normal = normal };
        }
        return n;
    }

    private static float RadiusOf(in BodyData b) => b.Shape.Type == ShapeType.Circle ? b.Shape.Radius : 0f;
}
