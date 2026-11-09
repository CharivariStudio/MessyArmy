namespace Loum.Ecs;

/// <summary>
/// A world seen read only (decision 417): what a watcher gets in place of the <see cref="World"/>. A generated query
/// with no write term builds from it (<c>UnitsQuery.Build(view)</c>), its chunks giving read-only spans, and so does
/// <see cref="IsAlive"/>. A query with a write term has no <c>Build</c> taking it, and nothing here changes or frees
/// the world, so neither compiles, in a helper the watcher calls too. The door generated code builds through,
/// <see cref="QueryRegistration"/>, is public, hidden from completion: a query built there from a view refuses a term
/// that writes, and its chunks refuse <c>Field</c> and <c>Stat</c>, the writable spans, when run.
/// </summary>
public sealed class WorldView
{
    private bool _built; // its watcher is made: no query is built from it any more

    internal WorldView(World world) => World = world;

    /// <summary>The world it shows: Loum's own, never handed out.</summary>
    internal World World { get; }

    /// <summary>Ends its watcher's setup: a query built later would be one more a tick, every new table matched to it.</summary>
    internal void EndSetup() => _built = true;

    /// <summary>Refuses building a query once its watcher is made.</summary>
    internal void CheckBuilding()
    {
        if (_built)
        {
            throw new InvalidOperationException(
                "A watcher builds its queries when it's made (decision 417), in its factory: build them there and keep them."
            );
        }
    }

    /// <summary>Whether <paramref name="entity"/> is alive, as <see cref="World.IsAlive"/> says (decision 410).</summary>
    /// <exception cref="ObjectDisposedException">The world is disposed.</exception>
    public bool IsAlive(Entity entity) => World.IsAlive(entity);
}
