using System.Numerics;
using static Blitz.Net.Physics.Geometry;

namespace Blitz.Net.Physics;

public sealed partial class ManagedPhysicsWorld
{
    private struct ConstraintPoint
    {
        public Vector2 RA, RB;
        public float NormalImpulse, TangentImpulse, NormalMass, TangentMass, VelocityBias;
        public float RelativeVelocity, MaxNormalImpulse;
        public Vector2 LocalPoint; // for the position solver
    }

    private struct ContactConstraint
    {
        public ConstraintPoint P0, P1;
        public Vector2 Normal;
        public float K11, K12, K22;          // block solver matrix
        public float NM11, NM12, NM22;       // its inverse
        public float Friction, Restitution;
        public int A, B, PointCount, ContactIndex;
        public float InvMassA, InvMassB, InvIA, InvIB;
        public float RadiusA, RadiusB;
        public Vector2 LocalCenterA, LocalCenterB;
        public ManifoldType Type;
        public Vector2 LocalNormal, LocalPoint;
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        public ref ConstraintPoint Point(int i) => ref (i == 0 ? ref P0 : ref P1);
    }

    private ContactConstraint[] _constraints = new ContactConstraint[128];
    private int _constraintCount;
    private float _lastH = 1f / 60f;

    // ------------------------------------------------------------------ step

    public void Step(float dt)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _beginCount = 0; _endCount = 0;
        foreach (var e in _pendingEnd)
        {
            if (_endCount == _endEvents.Length) Array.Resize(ref _endEvents, _endEvents.Length * 2);
            _endEvents[_endCount++] = e;
        }
        _pendingEnd.Clear();
        if (!(dt > 0)) return;
        int n = _subSteps;
        float h = dt / n;
        _lastH = h;
        for (int s = 0; s < n; s++)
        {
            UpdatePairs();
            Collide(h);
            Solve(h);
            SynchronizeProxies();
        }
        // Forces act for the whole step, then are cleared (Box2D semantics).
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref var b = ref _bodies[i];
            if (!b.Alive) continue;
            b.Force = Vector2.Zero; b.Torque = 0;
        }
    }

    private void SynchronizeProxies()
    {
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref var b = ref _bodies[i];
            if (!b.Alive || b.Type == BodyType.Static) continue;
            var box = ComputeAabb(b);
            // Predict next-step motion so speculative contacts exist before fast bodies arrive.
            if (_tree.MoveProxy(b.ProxyId, box, b.V * _lastH)) MarkMoved(i);
        }
    }

    private void Solve(float h)
    {
        var gravity = Gravity;
        // 1. integrate velocities
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref var b = ref _bodies[i];
            if (!b.Alive || b.Type != BodyType.Dynamic) continue;
            b.V += h * (b.GravityScale * gravity + b.InvMass * b.Force);
            b.W += h * b.InvI * b.Torque;
            b.V *= 1f / (1f + h * b.LinearDamping);
            b.W *= 1f / (1f + h * b.AngularDamping);
        }

        // 2. velocity constraints
        InitContactConstraints(h);
        InitJoints(h);
        if (_settings.WarmStarting) WarmStartContacts();
        for (int it = 0; it < _velocityIterations; it++)
        {
            SolveJointVelocities(h);
            SolveContactVelocities();
        }
        ApplyRestitution();
        StoreImpulses();

        // 3. integrate positions
        float maxT = _settings.MaxTranslation, maxR = _settings.MaxRotation;
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref var b = ref _bodies[i];
            if (!b.Alive || b.Type == BodyType.Static) continue;
            var translation = h * b.V;
            if (translation.LengthSquared() > maxT * maxT) b.V *= maxT / translation.Length();
            float rotation = h * b.W;
            if (rotation * rotation > maxR * maxR) b.W *= maxR / MathF.Abs(rotation);
            b.C += h * b.V;
            b.A += h * b.W;
        }

        // 4. position correction (non-linear Gauss-Seidel)
        for (int it = 0; it < _settings.PositionIterations; it++)
        {
            bool contactsOk = SolveContactPositions();
            bool jointsOk = SolveJointPositions();
            if (contactsOk && jointsOk) break;
        }

        // 5. sync transforms
        for (int i = 0; i < _bodyHigh; i++)
        {
            ref var b = ref _bodies[i];
            if (!b.Alive || b.Type == BodyType.Static) continue;
            b.Xf.Q = new Rot(b.A);
            b.Xf.P = b.C - b.Xf.Q.Mul(b.LocalCenter);
        }
    }

    // ------------------------------------------------------------------ contact solver

    private void InitContactConstraints(float h)
    {
        _constraintCount = 0;
        if (_constraints.Length < _contactCount) Array.Resize(ref _constraints, Math.Max(_contactCount, _constraints.Length * 2));
        Span<Vector2> wp = stackalloc Vector2[2];
        Span<float> ws = stackalloc float[2];
        const float maxConditionNumber = 1000f;

        for (int ci = 0; ci < _contactCount; ci++)
        {
            ref var c = ref _contacts[ci];
            if (c.Sensor || c.M.PointCount == 0) continue;
            ref var a = ref _bodies[c.A];
            ref var b = ref _bodies[c.B];
            if (a.InvMass == 0 && b.InvMass == 0 && a.InvI == 0 && b.InvI == 0) continue;

            ref var vc = ref _constraints[_constraintCount++];
            vc.A = c.A; vc.B = c.B; vc.ContactIndex = ci;
            vc.Friction = c.Friction; vc.Restitution = c.Restitution;
            vc.InvMassA = a.InvMass; vc.InvMassB = b.InvMass; vc.InvIA = a.InvI; vc.InvIB = b.InvI;
            vc.RadiusA = RadiusOf(a); vc.RadiusB = RadiusOf(b);
            vc.LocalCenterA = a.LocalCenter; vc.LocalCenterB = b.LocalCenter;
            vc.Type = c.M.Type; vc.LocalNormal = c.M.LocalNormal; vc.LocalPoint = c.M.LocalPoint;
            vc.PointCount = c.M.PointCount;

            Collision.WorldManifold(c.M, a.Xf, vc.RadiusA, b.Xf, vc.RadiusB, out var normal, wp, ws);
            vc.Normal = normal;
            var tangent = Cross(normal, 1f);
            float mA = vc.InvMassA, mB = vc.InvMassB, iA = vc.InvIA, iB = vc.InvIB;

            for (int j = 0; j < vc.PointCount; j++)
            {
                ref var mp = ref c.M.Point(j);
                ref var vcp = ref vc.Point(j);
                vcp.LocalPoint = mp.LocalPoint;
                vcp.NormalImpulse = _settings.WarmStarting ? mp.NormalImpulse : 0;
                vcp.TangentImpulse = _settings.WarmStarting ? mp.TangentImpulse : 0;
                vcp.RA = wp[j] - a.C;
                vcp.RB = wp[j] - b.C;
                float rnA = Cross(vcp.RA, normal), rnB = Cross(vcp.RB, normal);
                float kNormal = mA + mB + iA * rnA * rnA + iB * rnB * rnB;
                vcp.NormalMass = kNormal > 0 ? 1f / kNormal : 0;
                float rtA = Cross(vcp.RA, tangent), rtB = Cross(vcp.RB, tangent);
                float kTangent = mA + mB + iA * rtA * rtA + iB * rtB * rtB;
                vcp.TangentMass = kTangent > 0 ? 1f / kTangent : 0;
                // Speculative point (still apart): allow closing exactly the gap this step.
                vcp.VelocityBias = ws[j] > 0 ? -ws[j] / h : 0;
                vcp.RelativeVelocity = Vector2.Dot(normal, b.V + Cross(b.W, vcp.RB) - a.V - Cross(a.W, vcp.RA));
                vcp.MaxNormalImpulse = 0;
            }

            if (vc.PointCount == 2)
            {
                ref var p1 = ref vc.P0; ref var p2 = ref vc.P1;
                float rn1A = Cross(p1.RA, normal), rn1B = Cross(p1.RB, normal);
                float rn2A = Cross(p2.RA, normal), rn2B = Cross(p2.RB, normal);
                float k11 = mA + mB + iA * rn1A * rn1A + iB * rn1B * rn1B;
                float k22 = mA + mB + iA * rn2A * rn2A + iB * rn2B * rn2B;
                float k12 = mA + mB + iA * rn1A * rn2A + iB * rn1B * rn2B;
                if (k11 * k11 < maxConditionNumber * (k11 * k22 - k12 * k12))
                {
                    vc.K11 = k11; vc.K12 = k12; vc.K22 = k22;
                    float det = k11 * k22 - k12 * k12;
                    if (det != 0) det = 1f / det;
                    vc.NM11 = det * k22; vc.NM12 = -det * k12; vc.NM22 = det * k11;
                }
                else
                {
                    vc.PointCount = 1; // redundant points: solve one
                }
            }
        }
    }

    private void WarmStartContacts()
    {
        for (int i = 0; i < _constraintCount; i++)
        {
            ref var vc = ref _constraints[i];
            ref var a = ref _bodies[vc.A];
            ref var b = ref _bodies[vc.B];
            var normal = vc.Normal;
            var tangent = Cross(normal, 1f);
            for (int j = 0; j < vc.PointCount; j++)
            {
                ref var p = ref vc.Point(j);
                var P = p.NormalImpulse * normal + p.TangentImpulse * tangent;
                a.W -= vc.InvIA * Cross(p.RA, P);
                a.V -= vc.InvMassA * P;
                b.W += vc.InvIB * Cross(p.RB, P);
                b.V += vc.InvMassB * P;
            }
        }
    }

    private void SolveContactVelocities()
    {
        for (int i = 0; i < _constraintCount; i++)
        {
            ref var vc = ref _constraints[i];
            ref var a = ref _bodies[vc.A];
            ref var b = ref _bodies[vc.B];
            float mA = vc.InvMassA, mB = vc.InvMassB, iA = vc.InvIA, iB = vc.InvIB;
            var vA = a.V; float wA = a.W;
            var vB = b.V; float wB = b.W;
            var normal = vc.Normal;
            var tangent = Cross(normal, 1f);

            // friction first: normal impulse bounds it
            for (int j = 0; j < vc.PointCount; j++)
            {
                ref var p = ref vc.Point(j);
                var dv = vB + Cross(wB, p.RB) - vA - Cross(wA, p.RA);
                float vt = Vector2.Dot(dv, tangent);
                float lambda = p.TangentMass * -vt;
                float maxFriction = vc.Friction * p.NormalImpulse;
                float newImpulse = Math.Clamp(p.TangentImpulse + lambda, -maxFriction, maxFriction);
                lambda = newImpulse - p.TangentImpulse;
                p.TangentImpulse = newImpulse;
                var P = lambda * tangent;
                vA -= mA * P; wA -= iA * Cross(p.RA, P);
                vB += mB * P; wB += iB * Cross(p.RB, P);
            }

            if (vc.PointCount == 1)
            {
                ref var p = ref vc.P0;
                var dv = vB + Cross(wB, p.RB) - vA - Cross(wA, p.RA);
                float vn = Vector2.Dot(dv, normal);
                float lambda = -p.NormalMass * (vn - p.VelocityBias);
                float newImpulse = MathF.Max(p.NormalImpulse + lambda, 0);
                lambda = newImpulse - p.NormalImpulse;
                p.NormalImpulse = newImpulse;
                p.MaxNormalImpulse = MathF.Max(p.MaxNormalImpulse, newImpulse);
                var P = lambda * normal;
                vA -= mA * P; wA -= iA * Cross(p.RA, P);
                vB += mB * P; wB += iB * Cross(p.RB, P);
            }
            else
            {
                // Block solver (Box2D): solve both points together as a 2D linear complementarity problem.
                ref var cp1 = ref vc.P0; ref var cp2 = ref vc.P1;
                var a0 = new Vector2(cp1.NormalImpulse, cp2.NormalImpulse);
                var dv1 = vB + Cross(wB, cp1.RB) - vA - Cross(wA, cp1.RA);
                var dv2 = vB + Cross(wB, cp2.RB) - vA - Cross(wA, cp2.RA);
                float vn1 = Vector2.Dot(dv1, normal), vn2 = Vector2.Dot(dv2, normal);
                var bvec = new Vector2(vn1 - cp1.VelocityBias, vn2 - cp2.VelocityBias);
                bvec -= new Vector2(vc.K11 * a0.X + vc.K12 * a0.Y, vc.K12 * a0.X + vc.K22 * a0.Y);
                Vector2 x;
                for (; ; )
                {
                    // case 1: both points active
                    x = -new Vector2(vc.NM11 * bvec.X + vc.NM12 * bvec.Y, vc.NM12 * bvec.X + vc.NM22 * bvec.Y);
                    if (x.X >= 0 && x.Y >= 0) break;
                    // case 2: only point 1
                    x = new Vector2(-cp1.NormalMass * bvec.X, 0);
                    vn2 = vc.K12 * x.X + bvec.Y;
                    if (x.X >= 0 && vn2 >= 0) break;
                    // case 3: only point 2
                    x = new Vector2(0, -cp2.NormalMass * bvec.Y);
                    vn1 = vc.K12 * x.Y + bvec.X;
                    if (x.Y >= 0 && vn1 >= 0) break;
                    // case 4: none
                    x = Vector2.Zero;
                    vn1 = bvec.X; vn2 = bvec.Y;
                    if (vn1 >= 0 && vn2 >= 0) break;
                    x = a0; // no solution found: keep impulses unchanged
                    break;
                }
                var d = x - a0;
                var P1 = d.X * normal; var P2 = d.Y * normal;
                vA -= mA * (P1 + P2);
                wA -= iA * (Cross(cp1.RA, P1) + Cross(cp2.RA, P2));
                vB += mB * (P1 + P2);
                wB += iB * (Cross(cp1.RB, P1) + Cross(cp2.RB, P2));
                cp1.NormalImpulse = x.X; cp2.NormalImpulse = x.Y;
                cp1.MaxNormalImpulse = MathF.Max(cp1.MaxNormalImpulse, x.X);
                cp2.MaxNormalImpulse = MathF.Max(cp2.MaxNormalImpulse, x.Y);
            }

            a.V = vA; a.W = wA;
            b.V = vB; b.W = wB;
        }
    }

    /// <summary>
    /// Box2D v3 style restitution: after the velocity solve, points that were approaching faster than the
    /// threshold and received an impulse get the bounce velocity -e·v(before). Works with speculative points.
    /// </summary>
    private void ApplyRestitution()
    {
        float threshold = _settings.RestitutionThreshold;
        for (int i = 0; i < _constraintCount; i++)
        {
            ref var vc = ref _constraints[i];
            if (vc.Restitution == 0) continue;
            ref var a = ref _bodies[vc.A];
            ref var b = ref _bodies[vc.B];
            float mA = vc.InvMassA, mB = vc.InvMassB, iA = vc.InvIA, iB = vc.InvIB;
            var normal = vc.Normal;
            int count = vc.PointCount;
            for (int j = 0; j < count; j++)
            {
                ref var p = ref vc.Point(j);
                if (p.RelativeVelocity > -threshold || p.MaxNormalImpulse == 0) continue;
                var dv = b.V + Cross(b.W, p.RB) - a.V - Cross(a.W, p.RA);
                float vn = Vector2.Dot(dv, normal);
                float impulse = -p.NormalMass * (vn + vc.Restitution * p.RelativeVelocity);
                float newImpulse = MathF.Max(p.NormalImpulse + impulse, 0);
                impulse = newImpulse - p.NormalImpulse;
                p.NormalImpulse = newImpulse;
                p.MaxNormalImpulse = MathF.Max(p.MaxNormalImpulse, impulse);
                var P = impulse * normal;
                a.V -= mA * P; a.W -= iA * Cross(p.RA, P);
                b.V += mB * P; b.W += iB * Cross(p.RB, P);
            }
        }
    }

    private void StoreImpulses()
    {
        for (int i = 0; i < _constraintCount; i++)
        {
            ref var vc = ref _constraints[i];
            ref var m = ref _contacts[vc.ContactIndex].M;
            for (int j = 0; j < vc.PointCount; j++)
            {
                m.Point(j).NormalImpulse = vc.Point(j).NormalImpulse;
                m.Point(j).TangentImpulse = vc.Point(j).TangentImpulse;
            }
        }
    }

    private bool SolveContactPositions()
    {
        float minSeparation = 0;
        float slop = _settings.LinearSlop, baumgarte = _settings.Baumgarte, maxCorrection = _settings.MaxLinearCorrection;
        for (int i = 0; i < _constraintCount; i++)
        {
            ref var pc = ref _constraints[i];
            ref var a = ref _bodies[pc.A];
            ref var b = ref _bodies[pc.B];
            float mA = pc.InvMassA, mB = pc.InvMassB, iA = pc.InvIA, iB = pc.InvIB;
            var cA = a.C; float aA = a.A;
            var cB = b.C; float aB = b.A;
            for (int j = 0; j < pc.PointCount; j++)
            {
                var qA = new Rot(aA); var qB = new Rot(aB);
                var xfA = new Xf(cA - qA.Mul(pc.LocalCenterA), qA);
                var xfB = new Xf(cB - qB.Mul(pc.LocalCenterB), qB);
                Vector2 normal, point; float separation;
                switch (pc.Type)
                {
                    case ManifoldType.Circles:
                    {
                        var pointA = xfA.Mul(pc.LocalPoint);
                        var pointB = xfB.Mul(pc.Point(0).LocalPoint);
                        normal = NormalizeSafe(pointB - pointA, out _);
                        if (normal == Vector2.Zero) normal = new Vector2(1, 0);
                        point = 0.5f * (pointA + pointB);
                        separation = Vector2.Dot(pointB - pointA, normal) - pc.RadiusA - pc.RadiusB;
                        break;
                    }
                    case ManifoldType.FaceA:
                    {
                        normal = xfA.Q.Mul(pc.LocalNormal);
                        var planePoint = xfA.Mul(pc.LocalPoint);
                        var clipPoint = xfB.Mul(pc.Point(j).LocalPoint);
                        separation = Vector2.Dot(clipPoint - planePoint, normal) - pc.RadiusA - pc.RadiusB;
                        point = clipPoint;
                        break;
                    }
                    default:
                    {
                        normal = xfB.Q.Mul(pc.LocalNormal);
                        var planePoint = xfB.Mul(pc.LocalPoint);
                        var clipPoint = xfA.Mul(pc.Point(j).LocalPoint);
                        separation = Vector2.Dot(clipPoint - planePoint, normal) - pc.RadiusA - pc.RadiusB;
                        point = clipPoint;
                        normal = -normal;
                        break;
                    }
                }
                var rA = point - cA; var rB = point - cB;
                minSeparation = MathF.Min(minSeparation, separation);
                float C = Math.Clamp(baumgarte * (separation + slop), -maxCorrection, 0f);
                float rnA = Cross(rA, normal), rnB = Cross(rB, normal);
                float K = mA + mB + iA * rnA * rnA + iB * rnB * rnB;
                float impulse = K > 0 ? -C / K : 0;
                var P = impulse * normal;
                cA -= mA * P; aA -= iA * Cross(rA, P);
                cB += mB * P; aB += iB * Cross(rB, P);
            }
            a.C = cA; a.A = aA;
            b.C = cB; b.A = aB;
        }
        return minSeparation >= -3f * slop;
    }
}
