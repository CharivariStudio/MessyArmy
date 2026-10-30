namespace Loum.Ecs;

/// <summary>
/// An entity: just its Flecs id, 8 bytes, so components can hold one. The id is <c>internal</c> and
/// <see cref="Entity"/> isn't comparable, so nothing can order or save by it (<c>SimId</c> does).
/// Operations go through the world or the sim, never through the entity itself.
/// </summary>
public readonly struct Entity : IEquatable<Entity>
{
    internal readonly ulong Id;

    internal Entity(ulong id) => Id = id;

    public static Entity None => default;

    public bool IsNone => Id == 0;

    public bool Equals(Entity other) => Id == other.Id;
    public override bool Equals(object? obj) => obj is Entity other && Equals(other);
    public override int GetHashCode() => Id.GetHashCode();
    public static bool operator ==(Entity a, Entity b) => a.Id == b.Id;
    public static bool operator !=(Entity a, Entity b) => a.Id != b.Id;

    public override string ToString() => IsNone ? "Entity.None" : "Entity";
}
