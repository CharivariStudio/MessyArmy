using Loum.Interop;

namespace Loum.Ecs;

/// <summary>A relationship's Flecs traits (decision 269), given when it's made.</summary>
[Flags]
internal enum RelationshipTraits
{
    /// <summary>Any number of targets an entity.</summary>
    None = 0,

    /// <summary>
    /// One target an entity (decision 266): adding a pair replaces the one it had, such as the
    /// pair a derived prefab got from its base.
    /// </summary>
    Exclusive = Native.RelationshipExclusive,
}

/// <summary>
/// A relationship (decisions 255 and 256): an entity whose pairs <c>(relationship, target)</c> a
/// query reads a component up (<see cref="QueryBuilder.With{T}(Relationship)"/>) and
/// groups by (<see cref="QueryBuilder.GroupBy"/>). Made by <see cref="World.CreateRelationship"/>.
/// A prefab's pair is copied to each instance at spawn: Flecs' traversal reads only a pair the
/// entity owns, and the instances of one prefab still share one table.
/// </summary>
internal readonly record struct Relationship
{
    internal Relationship(Entity entity) => Entity = entity;

    /// <summary>The relationship's entity.</summary>
    internal Entity Entity { get; }
}
