#if LOUM_NAMES
using Loum;
using Loum.Core;
using Loum.Presentation;
using Messy.Game;

namespace Messy.Tests.Presenter;

/// <summary>
/// The debug views' queries (decision 517, #381) asked as a view asks them and read at once, as a session on the
/// sim's thread answers them: their items, and the views' structures filled from them.
/// </summary>
internal static class Asked
{
    /// <summary>The items of an answer ready at once.</summary>
    public static T[] Items<T>(QueryHandle<T> handle)
        where T : unmanaged
    {
        Assert.True(handle.TryGet(out var answer), "The answer waits: the session answers at once unless delayed.");
        return answer.Items.ToArray();
    }

    /// <summary><paramref name="unit"/>'s route, <see cref="RouteOf"/>'s answer, as positions.</summary>
    public static List<Position> Route(SimSession session, SimId unit)
    {
        var route = new List<Position>();
        foreach (var waypoint in Items(session.RouteOf(unit)))
            route.Add(new Position(waypoint.X, waypoint.Y));
        return route;
    }

    /// <summary>
    /// Route kind <paramref name="kind"/>'s structure, read from <see cref="PiecesOf"/> and <see cref="PortalsOf"/>.
    /// </summary>
    public static MapStructure Structure(SimSession session, int kind)
    {
        var (pieces, portals) = (session.PiecesOf(kind), session.PortalsOf(kind));
        Assert.True(pieces.TryGet(out var leaves));
        Assert.True(portals.TryGet(out var steps));
        var structure = new MapStructure();
        structure.Read(session.Map.Width, session.Map.Height, session.Map.SubTiles, leaves, steps);
        return structure;
    }

    /// <summary>
    /// <paramref name="unit"/>'s chain, read from <see cref="ChainOf"/>, <see cref="ReachOf"/> and <see cref="BoxOf"/>.
    /// </summary>
    public static MapChain Chain(SimSession session, SimId unit)
    {
        var (chained, reaching, boxed) = (session.ChainOf(unit), session.ReachOf(unit), session.BoxOf(unit));
        Assert.True(chained.TryGet(out var points));
        Assert.True(reaching.TryGet(out var reached));
        Assert.True(boxed.TryGet(out var box));
        var chain = new MapChain();
        chain.Read(points, reached, box);
        return chain;
    }

    /// <summary>The costs of route kind <paramref name="kind"/>, read from <see cref="CostsOf"/>.</summary>
    public static MapCosts Costs(SimSession session, int kind)
    {
        Assert.True(session.CostsOf(kind).TryGet(out var tiles));
        var costs = new MapCosts();
        costs.Read(session.Map.Width, session.Map.Height, tiles);
        return costs;
    }
}
#endif
