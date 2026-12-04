using System.Numerics;
using Blitz.Net.Graphics;
using Blitz.Net.Mathematics;

namespace Blitz.Net.Physics;

/// <summary>Options for <see cref="PhysicsDebugDraw"/>.</summary>
public sealed class PhysicsDebugDrawOptions
{
    public bool DrawShapes { get; set; } = true;
    public bool DrawContacts { get; set; } = true;
    public bool DrawJoints { get; set; } = true;
    public float LineThickness { get; set; } = 1f;
    public Color StaticColor { get; set; } = new(120, 200, 120);
    public Color DynamicColor { get; set; } = new(90, 160, 255);
    public Color KinematicColor { get; set; } = new(255, 200, 80);
    public Color SensorColor { get; set; } = new(80, 240, 220, 200);
    public Color ContactColor { get; set; } = new(255, 70, 70);
    public Color JointColor { get; set; } = new(230, 120, 255);
    public static readonly PhysicsDebugDrawOptions Default = new();
}

/// <summary>
/// Draws any <see cref="IPhysicsWorld"/> with a <see cref="SpriteBatch"/> already begun in world space:
/// shape outlines coloured by body type, a rotation tick on circles, contact points with normals, and
/// joint links (managed backend).
/// </summary>
public static class PhysicsDebugDraw
{
    [ThreadStatic] private static List<BodyHandle>? t_bodies;
    [ThreadStatic] private static List<JointHandle>? t_joints;
    [ThreadStatic] private static ContactPoint[]? t_contacts;

    public static void Draw(SpriteBatch batch, IPhysicsWorld world, PhysicsDebugDrawOptions? options = null)
    {
        var o = options ?? PhysicsDebugDrawOptions.Default;
        float th = o.LineThickness;
        if (o.DrawShapes)
        {
            var bodies = t_bodies ??= [];
            world.GetBodies(bodies);
            Span<Vector2> v = stackalloc Vector2[PhysicsShape.MaxVertices];
            foreach (var h in bodies)
            {
                var shape = world.GetShape(h);
                var p = world.GetPosition(h);
                float r = world.GetRotation(h);
                var color = world.IsSensor(h) ? o.SensorColor : world.GetBodyType(h) switch
                {
                    BodyType.Static => o.StaticColor,
                    BodyType.Kinematic => o.KinematicColor,
                    _ => o.DynamicColor,
                };
                if (shape.Type == ShapeType.Circle)
                {
                    batch.DrawCircle(p, shape.Radius, color, th);
                    batch.DrawLine(p, p + MathB.FromAngle(r, shape.Radius), color, th);
                }
                else
                {
                    var xf = new Xf(p, r);
                    int n = shape.VertexCount;
                    for (int i = 0; i < n; i++) v[i] = xf.Mul(shape.GetVertex(i));
                    for (int i = 0; i < n; i++) batch.DrawLine(v[i], v[i + 1 < n ? i + 1 : 0], color, th);
                }
            }
        }
        if (o.DrawJoints && world is ManagedPhysicsWorld managed)
        {
            var joints = t_joints ??= [];
            managed.GetJoints(joints);
            foreach (var j in joints)
                if (managed.GetJointAnchors(j, out var a, out var b))
                {
                    batch.DrawLine(a, b, o.JointColor, th);
                    batch.FillCircle(a, 2.5f, o.JointColor);
                    batch.FillCircle(b, 2.5f, o.JointColor);
                }
        }
        if (o.DrawContacts)
        {
            var contacts = t_contacts ??= new ContactPoint[512];
            int n = world.GetContactPoints(contacts);
            for (int i = 0; i < n; i++)
            {
                batch.FillCircle(contacts[i].Point, 2f, o.ContactColor);
                batch.DrawLine(contacts[i].Point, contacts[i].Point + contacts[i].Normal * 8f, o.ContactColor, th);
            }
        }
    }
}
