namespace Blitz.Net.Ecs;

/// <summary>
/// An entity handle: an index into the world's tables plus a version that changes when the index is
/// recycled, so a stale handle to a destroyed entity can never alias a new one.
/// </summary>
public readonly record struct Entity(int Id, int Version)
{
    public static readonly Entity Null = new(-1, 0);
    public bool IsNull => Id < 0;
    public override string ToString() => IsNull ? "Entity(null)" : $"Entity({Id}v{Version})";
}
