using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Each tile's terrain, the whole map's grid, for a view that draws it. Ask it with <c>session.TilesOf()</c> as the view
/// starts, and again when the snapshot's <see cref="Snapshot.Map"/> says the map changed; its answer is a
/// <c>byte</c> per tile, row by row, tile <c>(x, y)</c> at <c>y × Width + x</c>, the terrain's place among
/// <see cref="MapFacts.Terrains"/>, which <see cref="MapFacts.TerrainOf{T}"/> gives; none while the game shows no map.
/// </summary>
/// <remarks>
/// Decision 517, amended (#383): what changes in play is asked, never kept by the session. Answered from the game's map
/// as the last tick left it, copying each tile once: ask it when the map changed, not every frame.
/// </remarks>
/// <example>
/// A view drawing the map, asking again once the frame's ticks changed it:
/// <code source="Docs/Presenter/Snippets/Queries/TilesOf.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct TilesOf : IQuery<byte>;

/// <summary>
/// Every object standing on the map, trees, boulders and buildings alike, told apart by their kind, for a view that
/// draws them. Ask it with <c>session.PlacedOf()</c> as the view starts, and again when the snapshot's
/// <see cref="Snapshot.Map"/> says the map changed; its answer is a <see cref="MapPlacement"/> per object, in the order
/// the game keeps them, none while the game shows no map.
/// </summary>
/// <remarks>
/// Decision 517, amended (#383): what changes in play is asked, never kept by the session. What an object blocks is
/// <see cref="MapFacts.Footprint"/> of it, worked out from its kind's shapes by the sim's own rule.
/// </remarks>
/// <example>
/// The objects asked again once the frame's ticks placed or removed one:
/// <code source="Docs/Presenter/Snippets/Queries/PlacedOf.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct PlacedOf : IQuery<MapPlacement>;

/// <summary>
/// Answers <see cref="TilesOf"/> and <see cref="PlacedOf"/> from the map a system showed presenters (decision 517,
/// amended): Loum's own, added by the session as it starts, since the questions are the presenter's and the shown map
/// is Loum's door. Each answer is checked against the facts the map pushed into the session's door, as its changes
/// are: a game's map that gives a grid or an object its facts can't hold is refused, saying what it got wrong.
/// Allocates nothing.
/// </summary>
internal sealed class MapStateAnswers(Sim sim) : IQueryHandler<TilesOf, byte>, IQueryHandler<PlacedOf, MapPlacement>
{
    /// <summary>Adds both its answers to <paramref name="sim"/>, but those it has already.</summary>
    public static void AddTo(Sim sim)
    {
        var answers = new MapStateAnswers(sim);
        if (!sim.Answers<TilesOf>())
            sim.AddAnswer<TilesOf, byte>(answers);
        if (!sim.Answers<PlacedOf>())
            sim.AddAnswer<PlacedOf, MapPlacement>(answers);
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The game's map gives a grid its facts can't hold.</exception>
    public void Answer(in TilesOf query, Answer<byte> answer)
    {
        if (sim.ShownMap is not { } map || sim.OpenedDoor is not { } door)
            return;
        var tiles = map.Tiles;
        if (tiles.Length != door.TileCount)
        {
            throw new InvalidOperationException(
                $"The game's map gives {tiles.Length} tiles where its facts say {door.TileCount}: its IShownMap.Tiles is a terrain a tile, row by row (decision 517)."
            );
        }
        foreach (var tile in tiles)
        {
            if (tile >= door.TerrainCount)
            {
                throw new InvalidOperationException(
                    $"The game's map gives a tile terrain {tile}, of the {door.TerrainCount} its facts name: its IShownMap.Tiles numbers them as its facts do (decision 517)."
                );
            }
            answer.Add(tile);
        }
    }

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The game's map gives an object its facts can't hold.</exception>
    public void Answer(in PlacedOf query, Answer<MapPlacement> answer)
    {
        if (sim.ShownMap is not { } map || sim.OpenedDoor is not { } door)
            return;
        for (var i = 0; i < map.PlacedCount; i++)
        {
            var placed = map.Placed(i);
            if (!door.Stands(placed))
            {
                throw new InvalidOperationException(
                    $"The game's map gives an object of kind {placed.Kind} at {placed.At}, off the map or of no kind its facts name: its IShownMap.Placed gives what stands on it (decision 517)."
                );
            }
            answer.Add(new MapPlacement(placed.At.X, placed.At.Y, placed.Kind));
        }
    }
}
