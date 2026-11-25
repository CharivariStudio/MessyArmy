using Loum.GodotKit;
using Loum.Presentation;
using Loum.Presentation.Console;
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
    private Channel<Mobile>? _mobiles;

    /// <summary>The map, read once: from <c>_Ready</c> on.</summary>
    public MessyMap Map =>
        _map ?? throw new InvalidOperationException("The map comes with the session: read it from _Ready on.");

    /// <summary>Each unit's position, in milli-tiles, at the last tick and the one before: from <c>_Ready</c> on.</summary>
    public Channel<Position> Positions =>
        _positions
        ?? throw new InvalidOperationException("The positions come with the session: read them from _Ready on.");

    /// <summary>
    /// Each unit's speed and route kind (decision 474), whose radius its disc is drawn at and the debug views show: from
    /// <c>_Ready</c> on.
    /// </summary>
    public Channel<Mobile> Mobiles =>
        _mobiles
        ?? throw new InvalidOperationException("The units' kinds come with the session: read them from _Ready on.");

    /// <summary>
    /// The route kind of the unit in <paramref name="slot"/>, by its place among the data's route kinds
    /// (decision 474); that of a walker with no body when there's no such unit, or none walks so, the first kind then:
    /// what the debug views show for no unit selected.
    /// </summary>
    public int KindOf(int slot)
    {
        if (slot >= 0 && Mobiles.Has(slot))
            return Mobiles.Current(slot).Kind;
        return Math.Max(0, Map.Terrains.Kind(MessyTerrains.Walk));
    }

    /// <summary>
    /// The search that answers the routes (decision 433), by its word: <c>mosaic</c>, the default (decision 434), or
    /// <c>jpsw</c>. Set in a dev build on the command line after Godot's own arguments, <c>godot-mono --path . --
    /// --search jpsw</c>, any other word stopping the game saying what to write; a release build ignores the
    /// argument and searches by the Mosaic.
    /// </summary>
    internal string Search { get; private set; } = "mosaic";

    // `-- --search jpsw` on Godot's command line, in a dev build: the word after it, none for a `--search` left last,
    // which the game refuses as any other word.
    private static string? SearchArgument()
    {
#if LOUM_NAMES
        var args = Godot.OS.GetCmdlineUserArgs();
        var at = args.AsSpan().IndexOf("--search");
        if (at >= 0)
            return at + 1 < args.Length ? args[at + 1] : "";
#endif
        return null;
    }

    // `-- --map <file>` on Godot's command line, in a dev build (decisions 487 to 490): the map a file in the Mosaic
    // library's test format holds, read-only, in place of the seed's; null when not asked. A `--map` left last is a
    // file named nothing, which the game refuses as one it can't read.
    private static string? MapArgument()
    {
#if LOUM_NAMES
        var args = Godot.OS.GetCmdlineUserArgs();
        var at = args.AsSpan().IndexOf("--map");
        if (at >= 0)
            return at + 1 < args.Length ? args[at + 1] : "";
#endif
        return null;
    }

    /// <inheritdoc/>
    protected override SimSession Start(ulong seed)
    {
        Search = SearchArgument() ?? Search;
        var game = MessyGame.New(BakedContent.Data, seed, Search, MapArgument(), Factions.Goblin, Factions.Orc);
        var session = new SimSession(game.Sim); // owns the sim from here, failing or not
        try
        {
            _positions = session.Snapshot.Component<Position>();
            _mobiles = session.Snapshot.Component<Mobile>();
            // The sim's commands in the console (#227): Position's parser and the data's entries first, so they read.
            Console.Context.Parsers.Add(new PositionParser());
            Console.Context.Data = BakedContent.Data;
            Commands = new SimCommands(LoumCommands.Catalogue, session, Console);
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
