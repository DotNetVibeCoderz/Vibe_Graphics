using Blitz.Net.Native;
using Blitz.Net.Physics;
using Blitz.Net.Physics.Tests;

namespace Blitz.Net.Native.Tests;

public sealed class RapierWorldBehaviourTests : WorldBehaviourTests
{
    protected override IPhysicsWorld CreateWorld() => new RapierPhysicsWorld();
}

public sealed class RapierNodeBehaviourTests : NodeBehaviourTests
{
    protected override IPhysicsWorld CreateWorld() => new RapierPhysicsWorld();
}
