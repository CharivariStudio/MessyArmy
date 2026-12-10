using Loum.Presentation;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Presenter;

/// <summary>
/// The session's copy of the map as a placement reads it (#280, decision 506 amended): what a building's ghost checks,
/// with the very rule the sim runs on the command's tick. Its terrains are matched to the rules' by name, so a map
/// numbering its own (one read from a file) reads right, and a terrain the rules don't know is never buildable. No sim
/// object: the client map and the data's rules alone. Allocates nothing, but for its table of terrains when the map is
/// made anew.
/// </summary>
internal sealed class ClientGround : IPlacementGround
{
    private readonly ClientMap _map;
    private readonly PlacementRules _rules;
    private IReadOnlyList<string>? _matched; // the client map's terrain names `_places` was made for
    private int[] _places = []; // a client terrain's place → the rules' place, -1 for one they don't know

    /// <summary>The ground of <paramref name="map"/>, its terrains matched to <paramref name="rules"/>' by name.</summary>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public ClientGround(ClientMap map, PlacementRules rules)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(rules);
        _map = map;
        _rules = rules;
    }

    /// <inheritdoc/>
    public bool IsReadOnly => _map.ReadOnly;

    /// <inheritdoc/>
    public bool Holds(int x, int y) => (uint)x < (uint)_map.Width && (uint)y < (uint)_map.Height;

    /// <inheritdoc/>
    public int Terrain(int x, int y) => Places()[_map.At(x, y)];

    /// <inheritdoc/>
    public ulong Mask(int x, int y) => _map.Mask(x, y);

    // The client's terrain places turned into the rules', made again only when the map is: a whole map state gives the
    // client map a new list of names, its edits never do.
    private int[] Places()
    {
        var names = _map.Terrains;
        if (ReferenceEquals(_matched, names))
            return _places;
        var places = new int[names.Count];
        for (var place = 0; place < places.Length; place++)
            places[place] = _rules.TerrainPlace(names[place]);
        (_matched, _places) = (names, places);
        return places;
    }
}
