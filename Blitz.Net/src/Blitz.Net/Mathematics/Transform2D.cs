using System.Numerics;

namespace Blitz.Net.Mathematics;

/// <summary>Position, rotation (radians) and scale; composes to a <see cref="Matrix3x2"/>.</summary>
public struct Transform2D
{
    public Vector2 Position;
    public float Rotation;
    public Vector2 Scale;

    public Transform2D(Vector2 position, float rotation = 0f, Vector2? scale = null)
    {
        Position = position; Rotation = rotation; Scale = scale ?? Vector2.One;
    }

    public static Transform2D Identity => new(Vector2.Zero);

    /// <summary>Scale, then rotate, then translate.</summary>
    public readonly Matrix3x2 ToMatrix() =>
        Matrix3x2.CreateScale(Scale) * Matrix3x2.CreateRotation(Rotation) * Matrix3x2.CreateTranslation(Position);

    public readonly Vector2 TransformPoint(Vector2 p) => Vector2.Transform(p, ToMatrix());
}
