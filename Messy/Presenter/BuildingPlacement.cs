using Loum.Authoring;
using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Presenter;

/// <summary>
/// Whether a building may stand on a tile, as the presenter sees it (#280, decision 506 amended): the one rule the sim's
/// <see cref="PlaceBuilding"/> runs on its tick, <see cref="Placement.Check(IPlacementGround, PlacementRules, Ref{BuildingEntry}, int, int, PlaceAnswer)"/>,
/// run here over the session's copy of the map and the data's rules, never asked of the sim nor sent to it. What a
/// building's ghost reads each frame (#281), and the console's <c>can_place</c>. One a session, made with it by the host:
/// one kept across another session would read a map and rules no longer the game's.
/// </summary>
internal sealed partial class BuildingPlacement
{
    private readonly ClientGround _ground;
    private readonly PlacementRules _rules;

    /// <summary>The placements on <paramref name="map"/>, a session's copy, by <paramref name="rules"/>, its data's.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public BuildingPlacement(ClientMap map, PlacementRules rules)
    {
        _ground = new ClientGround(map, rules); // checks both
        _rules = rules;
        Answer = new PlaceAnswer(rules);
    }

    /// <summary>
    /// The last check's answer: its refusal, none when the building may stand there, and every tile it would cover with
    /// its own status, what the ghost draws. Filled again by each check, the console's <c>can_place</c> among them: read
    /// it only right after your own <see cref="CanPlace"/>.
    /// </summary>
    public PlaceAnswer Answer { get; }

    /// <summary>
    /// True when <paramref name="building"/> may stand on the centre of tile (<paramref name="x"/>, <paramref name="y"/>)
    /// of the session's map as the last snapshot has it, as the sim would answer a <see cref="PlaceBuilding"/> on its
    /// next tick were nothing to change before; <see cref="Answer"/> says why not, and holds each tile. Allocates
    /// nothing, but for its table of terrains when the map is made anew.
    /// </summary>
    public bool CanPlace(Ref<BuildingEntry> building, int x, int y)
    {
        Placement.Check(_ground, _rules, building, x, y, Answer);
        return Answer.Refusal is null;
    }

    /// <summary>
    /// Whether a building may stand on a tile, and why not: <c>yes</c>, or <c>no:</c> and the reason a
    /// <c>place_building</c> there would be rejected for. Nothing is sent to the sim.
    /// </summary>
    /// <param name="building">The building, by its key.</param>
    /// <param name="x">The column of the tile it would stand on.</param>
    /// <param name="y">Its row.</param>
    [ConsoleCommand("can_place")]
    public string CanPlaceCommand(Ref<BuildingEntry> building, int x, int y) =>
        // The reason's name as a rejection says it: the catalogue names each by its member (Loum.Generators).
        CanPlace(building, x, y) ? "yes" : $"no: {Answer.Refusal}";
}
