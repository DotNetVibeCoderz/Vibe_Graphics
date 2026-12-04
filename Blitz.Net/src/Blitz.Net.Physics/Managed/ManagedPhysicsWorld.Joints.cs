using System.Numerics;
using static Blitz.Net.Physics.Geometry;

namespace Blitz.Net.Physics;

public sealed partial class ManagedPhysicsWorld
{
    private enum JointKind : byte { Distance, Revolute }

    private struct JointData
    {
        public int Generation;
        public bool Alive;
        public JointKind Kind;
        public int A, B;
        public Vector2 LocalAnchorA, LocalAnchorB; // relative to body origin
        public float Length, Frequency, DampingRatio;
        // solver temporaries
        public Vector2 RA, RB, U;
        public float Mass, SoftMass, Gamma, Bias, Impulse;
        public Vector2 Impulse2;
    }

    private JointData[] _joints = new JointData[16];
    private int _jointHigh;
    private readonly Stack<int> _freeJoints = new();

    private int AllocJoint(BodyHandle a, BodyHandle b, JointKind kind)
    {
        Get(a); Get(b); // validate
        if (a == b) throw new ArgumentException("A joint needs two different bodies.");
        int index;
        if (_freeJoints.Count > 0) index = _freeJoints.Pop();
        else
        {
            if (_jointHigh == _joints.Length) Array.Resize(ref _joints, _joints.Length * 2);
            index = _jointHigh++;
        }
        ref var j = ref _joints[index];
        int gen = j.Generation + 1;
        if (gen <= 0) gen = 1;
        j = default;
        j.Generation = gen; j.Alive = true; j.Kind = kind; j.A = a.Index; j.B = b.Index;
        ulong key = PairKey(a.Index, b.Index);
        _jointPairs[key] = _jointPairs.TryGetValue(key, out int count) ? count + 1 : 1;
        return index;
    }

    public JointHandle CreateDistanceJoint(BodyHandle a, BodyHandle b, Vector2 anchorA, Vector2 anchorB, float length = 0, float frequencyHz = 0, float dampingRatio = 0)
    {
        int index = AllocJoint(a, b, JointKind.Distance);
        ref var j = ref _joints[index];
        j.LocalAnchorA = _bodies[a.Index].Xf.MulT(anchorA);
        j.LocalAnchorB = _bodies[b.Index].Xf.MulT(anchorB);
        j.Length = length > 0 ? length : MathF.Max(Vector2.Distance(anchorA, anchorB), _settings.LinearSlop);
        j.Frequency = MathF.Max(0, frequencyHz);
        j.DampingRatio = MathF.Max(0, dampingRatio);
        return new JointHandle(index, j.Generation);
    }

    public JointHandle CreateRevoluteJoint(BodyHandle a, BodyHandle b, Vector2 worldAnchor)
    {
        int index = AllocJoint(a, b, JointKind.Revolute);
        ref var j = ref _joints[index];
        j.LocalAnchorA = _bodies[a.Index].Xf.MulT(worldAnchor);
        j.LocalAnchorB = _bodies[b.Index].Xf.MulT(worldAnchor);
        return new JointHandle(index, j.Generation);
    }

    public void DestroyJoint(JointHandle joint)
    {
        if ((uint)joint.Index >= (uint)_jointHigh) return;
        ref var j = ref _joints[joint.Index];
        if (!j.Alive || j.Generation != joint.Generation) return;
        j.Alive = false;
        ulong key = PairKey(j.A, j.B);
        if (_jointPairs.TryGetValue(key, out int count))
        {
            if (count <= 1) _jointPairs.Remove(key); else _jointPairs[key] = count - 1;
        }
        // Let the pair be found again by the broad phase now that collision is allowed.
        if (_bodies[j.A].Alive) Touch(j.A);
        if (_bodies[j.B].Alive) Touch(j.B);
        _freeJoints.Push(joint.Index);
    }

    /// <summary>Number of live joints.</summary>
    public int JointCount => _jointHigh - _freeJoints.Count;

    private void InitJoints(float h)
    {
        for (int i = 0; i < _jointHigh; i++)
        {
            ref var j = ref _joints[i];
            if (!j.Alive) continue;
            ref var a = ref _bodies[j.A];
            ref var b = ref _bodies[j.B];
            float mA = a.InvMass, mB = b.InvMass, iA = a.InvI, iB = b.InvI;
            j.RA = a.Xf.Q.Mul(j.LocalAnchorA - a.LocalCenter);
            j.RB = b.Xf.Q.Mul(j.LocalAnchorB - b.LocalCenter);
            if (j.Kind == JointKind.Distance)
            {
                j.U = NormalizeSafe(b.C + j.RB - a.C - j.RA, out float length);
                float crAu = Cross(j.RA, j.U), crBu = Cross(j.RB, j.U);
                float invMass = mA + iA * crAu * crAu + mB + iB * crBu * crBu;
                j.Mass = invMass != 0 ? 1f / invMass : 0;
                if (j.Frequency > 0 && j.Mass > 0)
                {
                    // Soft constraint (Box2D 2.3): spring at the requested frequency, independent of mass.
                    float C = length - j.Length;
                    float omega = 2f * MathF.PI * j.Frequency;
                    float d = 2f * j.Mass * j.DampingRatio * omega;
                    float k = j.Mass * omega * omega;
                    j.Gamma = h * (d + h * k);
                    j.Gamma = j.Gamma != 0 ? 1f / j.Gamma : 0;
                    j.Bias = C * h * k * j.Gamma;
                    invMass += j.Gamma;
                    j.SoftMass = invMass != 0 ? 1f / invMass : 0;
                }
                else
                {
                    j.Gamma = 0; j.Bias = 0; j.SoftMass = j.Mass;
                }
                if (_settings.WarmStarting)
                {
                    var P = j.Impulse * j.U;
                    a.V -= mA * P; a.W -= iA * Cross(j.RA, P);
                    b.V += mB * P; b.W += iB * Cross(j.RB, P);
                }
                else j.Impulse = 0;
            }
            else
            {
                if (_settings.WarmStarting)
                {
                    var P = j.Impulse2;
                    a.V -= mA * P; a.W -= iA * Cross(j.RA, P);
                    b.V += mB * P; b.W += iB * Cross(j.RB, P);
                }
                else j.Impulse2 = Vector2.Zero;
            }
        }
    }

    private void SolveJointVelocities(float h)
    {
        for (int i = 0; i < _jointHigh; i++)
        {
            ref var j = ref _joints[i];
            if (!j.Alive) continue;
            ref var a = ref _bodies[j.A];
            ref var b = ref _bodies[j.B];
            float mA = a.InvMass, mB = b.InvMass, iA = a.InvI, iB = b.InvI;
            var vpA = a.V + Cross(a.W, j.RA);
            var vpB = b.V + Cross(b.W, j.RB);
            if (j.Kind == JointKind.Distance)
            {
                float Cdot = Vector2.Dot(j.U, vpB - vpA);
                float impulse = -j.SoftMass * (Cdot + j.Bias + j.Gamma * j.Impulse);
                j.Impulse += impulse;
                var P = impulse * j.U;
                a.V -= mA * P; a.W -= iA * Cross(j.RA, P);
                b.V += mB * P; b.W += iB * Cross(j.RB, P);
            }
            else
            {
                var Cdot = vpB - vpA;
                SolvePoint(mA, mB, iA, iB, j.RA, j.RB, -Cdot, out var impulse);
                j.Impulse2 += impulse;
                a.V -= mA * impulse; a.W -= iA * Cross(j.RA, impulse);
                b.V += mB * impulse; b.W += iB * Cross(j.RB, impulse);
            }
        }
    }

    /// <summary>Solves the 2x2 point-constraint system K x = rhs.</summary>
    private static void SolvePoint(float mA, float mB, float iA, float iB, Vector2 rA, Vector2 rB, Vector2 rhs, out Vector2 x)
    {
        float k11 = mA + mB + rA.Y * rA.Y * iA + rB.Y * rB.Y * iB;
        float k12 = -rA.Y * rA.X * iA - rB.Y * rB.X * iB;
        float k22 = mA + mB + rA.X * rA.X * iA + rB.X * rB.X * iB;
        float det = k11 * k22 - k12 * k12;
        if (det != 0) det = 1f / det;
        x = new Vector2(det * (k22 * rhs.X - k12 * rhs.Y), det * (k11 * rhs.Y - k12 * rhs.X));
    }

    private bool SolveJointPositions()
    {
        bool ok = true;
        float slop = _settings.LinearSlop, maxCorrection = _settings.MaxLinearCorrection;
        for (int i = 0; i < _jointHigh; i++)
        {
            ref var j = ref _joints[i];
            if (!j.Alive) continue;
            if (j.Kind == JointKind.Distance && j.Frequency > 0) continue; // springs are soft
            ref var a = ref _bodies[j.A];
            ref var b = ref _bodies[j.B];
            float mA = a.InvMass, mB = b.InvMass, iA = a.InvI, iB = b.InvI;
            var rA = new Rot(a.A).Mul(j.LocalAnchorA - a.LocalCenter);
            var rB = new Rot(b.A).Mul(j.LocalAnchorB - b.LocalCenter);
            if (j.Kind == JointKind.Distance)
            {
                var u = NormalizeSafe(b.C + rB - a.C - rA, out float length);
                float C = Math.Clamp(length - j.Length, -maxCorrection, maxCorrection);
                float crAu = Cross(rA, u), crBu = Cross(rB, u);
                float invMass = mA + iA * crAu * crAu + mB + iB * crBu * crBu;
                float impulse = invMass > 0 ? -C / invMass : 0;
                var P = impulse * u;
                a.C -= mA * P; a.A -= iA * Cross(rA, P);
                b.C += mB * P; b.A += iB * Cross(rB, P);
                if (MathF.Abs(C) > slop) ok = false;
            }
            else
            {
                var C = b.C + rB - a.C - rA;
                SolvePoint(mA, mB, iA, iB, rA, rB, -C, out var impulse);
                a.C -= mA * impulse; a.A -= iA * Cross(rA, impulse);
                b.C += mB * impulse; b.A += iB * Cross(rB, impulse);
                if (C.Length() > slop) ok = false;
            }
        }
        return ok;
    }

    /// <summary>World-space anchors of a joint (for debug drawing).</summary>
    public bool GetJointAnchors(JointHandle joint, out Vector2 anchorA, out Vector2 anchorB)
    {
        anchorA = anchorB = default;
        if ((uint)joint.Index >= (uint)_jointHigh) return false;
        ref var j = ref _joints[joint.Index];
        if (!j.Alive || j.Generation != joint.Generation) return false;
        anchorA = _bodies[j.A].Xf.Mul(j.LocalAnchorA);
        anchorB = _bodies[j.B].Xf.Mul(j.LocalAnchorB);
        return true;
    }

    /// <summary>Clears <paramref name="result"/> and fills it with every live joint.</summary>
    public void GetJoints(List<JointHandle> result)
    {
        result.Clear();
        for (int i = 0; i < _jointHigh; i++)
            if (_joints[i].Alive) result.Add(new JointHandle(i, _joints[i].Generation));
    }
}
