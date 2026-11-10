using Loum.GodotKit;
using Loum.Presentation;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// Messy's sim in Godot (#104): the baked content (Messy/Data), the first two factions of the data as <c>run</c> picks
/// them, and Messy's systems; with the map they made and each unit's position, which the views read.
/// </summary>
public sealed partial class MessySimHost : SimHost
{
    private MessyMap? _map;
    private Channel<Position>? _positions;

    /// <summary>The map, read once: from <c>_Ready</c> on.</summary>
    public MessyMap Map =>
        _map ?? throw new InvalidOperationException("The map comes with the session: read it from _Ready on.");

    /// <summary>Each unit's position, in milli-tiles, at the last tick and the one before: from <c>_Ready</c> on.</summary>
    public Channel<Position> Positions =>
        _positions
        ?? throw new InvalidOperationException("The positions come with the session: read them from _Ready on.");

    /// <inheritdoc/>
    protected override SimSession Start(ulong seed)
    {
        var game = MessyGame.New(BakedContent.Data, seed, Factions.Goblin, Factions.Orc);
        var session = new SimSession(game.Sim); // owns the sim from here, failing or not
        try
        {
            _positions = session.Snapshot.Component<Position>();
        }
        catch
        {
            session.Dispose();
            throw;
        }
        _map = game.Map;
        return session;
    }
}
