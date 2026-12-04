using System.Numerics;
using Blitz.Net.Scene;

namespace Blitz.Net.Physics;

/// <summary>
/// A kinematic character controlled by code, with Godot-style <see cref="MoveAndSlide(Vector2, float)"/>.
///
/// It is built only on <see cref="IPhysicsWorld"/> queries (<see cref="IPhysicsWorld.CollideShape"/> to
/// recover from overlaps, <see cref="IPhysicsWorld.ShapeCast"/> to sweep), so it behaves the same with the
/// managed and the Rapier backend. Because every movement is a sweep it cannot tunnel through thin
/// platforms at any speed. A small <see cref="SafeMargin"/> gap is kept from surfaces so resting on a
/// floor is perfectly still (no jitter) and walking across seams between tiles never snags.
/// </summary>
public class CharacterBody2D : CollisionObject2D
{
    private const int MaxContacts = 16;
    private readonly ShapeHit[] _slides = new ShapeHit[16];
    private int _slideCount;
    private bool _onFloor, _onWall, _onCeiling;
    private Vector2 _floorNormal, _wallNormal;
    private BodyHandle _floorBody;

    public CharacterBody2D(string? name = null) : base(name) { }

    protected override BodyType BodyKind => BodyType.Kinematic;

    protected override void ConfigureBody(ref BodyDef def) => def.FixedRotation = true;

    /// <summary>Velocity used and updated by <see cref="MoveAndSlide(float)"/> (units/s).</summary>
    public Vector2 Velocity { get; set; }

    /// <summary>Which way is "up" for floor/ceiling classification. Default (0,-1) because Y points down.</summary>
    public Vector2 UpDirection { get; set; } = new(0, -1);

    /// <summary>Steepest surface still considered floor, in radians. Default 45°.</summary>
    public float FloorMaxAngle { get; set; } = MathF.PI / 4f;

    /// <summary>While on the floor and not moving up, the body sticks to floors up to this far below (walking down steps and slopes).</summary>
    public float FloorSnapLength { get; set; } = 4f;

    /// <summary>Gap kept between the character and surfaces. Prevents jitter and snagging on tile seams.</summary>
    public float SafeMargin { get; set; } = 0.08f;

    /// <summary>Maximum number of slide iterations per move.</summary>
    public int MaxSlides { get; set; } = 4;

    public bool IsOnFloor() => _onFloor;
    public bool IsOnWall() => _onWall;
    public bool IsOnCeiling() => _onCeiling;
    public bool IsOnFloorOnly() => _onFloor && !_onWall && !_onCeiling;
    public Vector2 GetFloorNormal() => _floorNormal;
    public Vector2 GetWallNormal() => _wallNormal;
    /// <summary>The body standing on, when <see cref="IsOnFloor"/>.</summary>
    public BodyHandle GetFloorBody() => _floorBody;

    /// <summary>Number of collisions during the last move.</summary>
    public int GetSlideCollisionCount() => _slideCount;
    public ShapeHit GetSlideCollision(int index) => (uint)index < (uint)_slideCount ? _slides[index] : throw new ArgumentOutOfRangeException(nameof(index));

    /// <summary>Moves with <see cref="Velocity"/> for <paramref name="dt"/> seconds and stores the slid velocity back.</summary>
    public Vector2 MoveAndSlide(float dt) => Velocity = MoveAndSlide(Velocity, dt);

    /// <summary>
    /// Moves along <paramref name="velocity"/>·dt, sliding along anything hit, and updates the floor / wall /
    /// ceiling flags. Returns the velocity with the components into the hit surfaces removed (e.g. falling
    /// speed is cancelled on landing; horizontal speed is kept on flat floors).
    /// </summary>
    public Vector2 MoveAndSlide(Vector2 velocity, float dt)
    {
        var up = UpDirection == Vector2.Zero ? new Vector2(0, -1) : Vector2.Normalize(UpDirection);
        bool wasOnFloor = _onFloor;
        _onFloor = _onWall = _onCeiling = false;
        _floorNormal = _wallNormal = Vector2.Zero;
        _floorBody = default;
        _slideCount = 0;

        var pos = GlobalPosition;
        float rot = GlobalRotation;
        var world = PhysicsWorld;
        if (!Attached || world == null)
        {
            GlobalPosition = pos + velocity * dt;
            return velocity;
        }

        var shape = Shape;
        var filter = new QueryFilter(CollisionMask, Body);
        float margin = MathF.Max(SafeMargin, 1e-4f);
        float floorCos = MathF.Cos(FloorMaxAngle) - 1e-4f;

        pos = Depenetrate(world, shape, pos, rot, filter, margin);

        var motion = velocity * dt;
        for (int i = 0; i < MaxSlides && motion.LengthSquared() > 1e-10f; i++)
        {
            if (!world.ShapeCast(shape, pos, rot, motion, out var hit, filter))
            {
                pos += motion;
                break;
            }
            float len = motion.Length();
            var dir = motion / len;
            var n = hit.Normal;
            float into = -Vector2.Dot(dir, n);
            float travel = hit.Fraction * len;
            // Back off along the motion so the gap along the normal equals the safe margin.
            float back = into > 1e-4f ? MathF.Min(margin / into, travel) : 0f;
            travel -= back;
            pos += dir * travel;

            Classify(n, up, floorCos, hit.Body);
            if (_slideCount < _slides.Length) _slides[_slideCount++] = hit;

            var remaining = motion - dir * travel;
            remaining -= n * Vector2.Dot(remaining, n);
            float vn = Vector2.Dot(velocity, n);
            if (vn < 0) velocity -= n * vn;
            motion = remaining;
        }

        // Stick to the floor when walking off small steps or down slopes.
        if (wasOnFloor && !_onFloor && Vector2.Dot(velocity, up) <= 1e-3f && FloorSnapLength > 0)
        {
            var down = -up * (FloorSnapLength + margin);
            if (world.ShapeCast(shape, pos, rot, down, out var hit, filter) && Vector2.Dot(hit.Normal, up) >= floorCos)
            {
                float travel = MathF.Max(0, hit.Fraction * down.Length() - margin / MathF.Max(Vector2.Dot(hit.Normal, up), 1e-3f));
                pos += -up * travel;
                Classify(hit.Normal, up, floorCos, hit.Body);
            }
        }

        GlobalPosition = pos;
        world.SetTransform(Body, pos, rot);
        MarkSynced(pos, rot);
        return velocity;
    }

    /// <summary>
    /// Moves along <paramref name="motion"/> until the first hit (stopping at the safe margin). Returns true on
    /// collision. Does not slide and does not change the floor flags.
    /// </summary>
    public bool MoveAndCollide(Vector2 motion, out ShapeHit hit)
    {
        hit = default;
        var world = PhysicsWorld;
        var pos = GlobalPosition;
        float rot = GlobalRotation;
        if (!Attached || world == null) { GlobalPosition = pos + motion; return false; }
        var filter = new QueryFilter(CollisionMask, Body);
        float margin = MathF.Max(SafeMargin, 1e-4f);
        pos = Depenetrate(world, Shape, pos, rot, filter, margin);
        bool collided = world.ShapeCast(Shape, pos, rot, motion, out hit, filter);
        if (!collided) pos += motion;
        else
        {
            float len = motion.Length();
            var dir = motion / len;
            float into = -Vector2.Dot(dir, hit.Normal);
            float travel = hit.Fraction * len;
            travel -= into > 1e-4f ? MathF.Min(margin / into, travel) : 0f;
            pos += dir * travel;
        }
        GlobalPosition = pos;
        world.SetTransform(Body, pos, rot);
        MarkSynced(pos, rot);
        return collided;
    }

    private void Classify(Vector2 n, Vector2 up, float floorCos, BodyHandle body)
    {
        float d = Vector2.Dot(n, up);
        if (d >= floorCos)
        {
            _onFloor = true; _floorNormal = n; _floorBody = body;
        }
        else if (-d >= floorCos)
        {
            _onCeiling = true;
        }
        else
        {
            _onWall = true; _wallNormal = n;
        }
    }

    /// <summary>Pushes the shape out of anything it overlaps (e.g. after a platform moved into it).</summary>
    private static Vector2 Depenetrate(IPhysicsWorld world, in PhysicsShape shape, Vector2 pos, float rot, in QueryFilter filter, float margin)
    {
        Span<ShapeContact> contacts = stackalloc ShapeContact[MaxContacts];
        for (int iter = 0; iter < 4; iter++)
        {
            int n = world.CollideShape(shape, pos, rot, contacts, filter);
            if (n == 0) break;
            int deepest = 0;
            for (int i = 1; i < n; i++) if (contacts[i].Depth > contacts[deepest].Depth) deepest = i;
            pos += contacts[deepest].Normal * (contacts[deepest].Depth + margin);
        }
        return pos;
    }

    public override void Save(NodeWriter w)
    {
        base.Save(w);
        if (UpDirection != new Vector2(0, -1)) w.Write("up", UpDirection);
        if (FloorMaxAngle != MathF.PI / 4f) w.Write("floorMaxAngle", FloorMaxAngle);
        if (FloorSnapLength != 4f) w.Write("floorSnap", FloorSnapLength);
        if (SafeMargin != 0.08f) w.Write("safeMargin", SafeMargin);
    }

    public override void Load(NodeReader r)
    {
        base.Load(r);
        UpDirection = r.ReadVector2("up", UpDirection);
        FloorMaxAngle = r.ReadFloat("floorMaxAngle", FloorMaxAngle);
        FloorSnapLength = r.ReadFloat("floorSnap", FloorSnapLength);
        SafeMargin = r.ReadFloat("safeMargin", SafeMargin);
    }
}
