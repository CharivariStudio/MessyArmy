namespace Loum.Ecs;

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
