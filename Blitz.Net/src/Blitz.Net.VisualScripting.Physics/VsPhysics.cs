using Blitz.Net.Physics;
using Blitz.Net.Scene;

namespace Blitz.Net.VisualScripting.Physics;

/// <summary>
/// Registers the physics event nodes (<c>event.body_entered</c>, <c>event.body_exited</c>) and a binder that forwards
/// <see cref="CollisionObject2D.BodyEntered"/>/<see cref="CollisionObject2D.BodyExited"/> of the script's Self node
/// (or, if Self is not a collision object, its parent) to the script. Call <see cref="Register"/> once at startup.
/// </summary>
public static class VsPhysics
{
    private static bool _registered;

    /// <summary>Registers the nodes and the binder (idempotent).</summary>
    public static void Register()
    {
        if (_registered) return;
        _registered = true;
        VsNodeRegistry.Register(BuiltinOps.CreateBuiltin("event.body_entered"));
        VsNodeRegistry.Register(BuiltinOps.CreateBuiltin("event.body_exited"));
        VsRuntime.AddBinder(new Binder());
    }

    private sealed class Binder : IVsBinder
    {
        private readonly Dictionary<VisualScriptBase, (CollisionObject2D Body, Action<CollisionObject2D?, BodyHandle> Enter, Action<CollisionObject2D?, BodyHandle> Exit)> _hooks = [];

        public void Attach(VisualScriptBase script)
        {
            if (!script.HasEvent("body_entered") && !script.HasEvent("body_exited")) return;
            var body = script.Self as CollisionObject2D ?? script.Self.Parent as CollisionObject2D ?? script.Parent as CollisionObject2D;
            if (body == null || _hooks.ContainsKey(script)) return;
            Action<CollisionObject2D?, BodyHandle> enter = (other, _) => script.RaiseEvent("body_entered", VsValue.FromNode(other));
            Action<CollisionObject2D?, BodyHandle> exit = (other, _) => script.RaiseEvent("body_exited", VsValue.FromNode(other));
            body.BodyEntered += enter;
            body.BodyExited += exit;
            _hooks[script] = (body, enter, exit);
        }

        public void Detach(VisualScriptBase script)
        {
            if (!_hooks.Remove(script, out var h)) return;
            h.Body.BodyEntered -= h.Enter;
            h.Body.BodyExited -= h.Exit;
        }
    }
}
