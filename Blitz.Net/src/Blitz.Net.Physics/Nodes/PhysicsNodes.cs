using Blitz.Net.Scene;

namespace Blitz.Net.Physics;

/// <summary>Registers the physics node types with <see cref="NodeRegistry"/> so JSON scenes can contain them.</summary>
public static class PhysicsNodes
{
    private static int _registered;

    /// <summary>Idempotent; call once at startup before loading scenes that use physics nodes.</summary>
    public static void Register()
    {
        if (Interlocked.Exchange(ref _registered, 1) == 1) return;
        NodeRegistry.Register("PhysicsWorldNode", static () => new PhysicsWorldNode());
        NodeRegistry.Register("RigidBody2D", static () => new RigidBody2D());
        NodeRegistry.Register("StaticBody2D", static () => new StaticBody2D());
        NodeRegistry.Register("Area2D", static () => new Area2D());
        NodeRegistry.Register("CharacterBody2D", static () => new CharacterBody2D());
    }
}
