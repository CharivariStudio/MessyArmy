using Loum.GodotKit;
using Loum.Presentation;
using Loum.Presentation.Console;
using Messy.Content;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// Messy's sim in Godot (#104): the baked content (Messy/Data), the first two factions of the data as <c>run</c> picks
/// them, and Messy's systems; with the map's fixed facts and each unit's position, which the views read. A client of
/// the sim (decisions 506 and 517): the map reaches it through its session, its facts read once and the rest asked,
/// never as the sim's object.
/// </summary>
public sealed partial class MessySimHost : SimHost
{
    private Channel<Position>? _positions;
    private Channel<Mobile>? _mobiles;

    // The start's map file and pass threads, which a restart's game takes too, with its search.
    private string? _map;
    private int _threads;

    /// <summary>
    /// What can't change about the map, its session's, read once as it started (decision 517, amended): from
    /// <c>_Ready</c> on, while <see cref="SimHost.Running"/>. Its tiles and objects are asked.
    /// </summary>
    public MapFacts Map => Session.Map;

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
        return Math.Max(0, Map.Walker);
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
    // library's test format holds, read-only, in place of the seed's; null when not asked. A `--map` left last names no
    // file, which the game refuses saying what to write.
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
        _map = MapArgument();
        // With the sim on a worker, its passes split over the cores but two, the presenter's thread and Godot's render
        // thread (#404); on Godot's main thread, over the sim's default (decision 187).
        _threads = Thread == SimThread.Worker ? Math.Max(1, Environment.ProcessorCount - 2) : 0;
        var game = NewGame(seed, Search, _map, _threads);
        var session = new SimSession(game.Sim, thread: Thread); // owns the sim from here, failing or not
        try
        {
            _positions = session.Snapshot.Component<Position>();
            _mobiles = session.Snapshot.Component<Mobile>();
            // The sim's commands and queries in the console (#227), Loum's beside Messy's (#382), can_place among them
            // (#383): Position's parser and the data's entries first, so they read.
            Console.Context.Parsers.Add(new PositionParser());
            Console.Context.Data = BakedContent.Data;
            Commands = new SimCommands([Loum.LoumCommands.Catalogue, LoumCommands.Catalogue], session, Console);
        }
        catch
        {
            session.Dispose();
            throw;
        }
        Started(game);
        return session;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// #403: the session's restart makes the new game as <see cref="Start"/> does, on the search, map and threads the
    /// start read, on the sim's thread as the next step begins; the channels and the console's commands are the
    /// session's, kept. With the sim on a worker that's the worker's thread (#404): the lambda reads nothing of the
    /// host but what it captured here.
    /// </remarks>
    protected override void Restart(ulong seed)
    {
        var (search, map, threads) = (Search, _map, _threads);
        Session.Restart(_ =>
        {
            var game = NewGame(seed, search, map, threads);
            Made(game);
            return game.Sim;
        });
    }

    // A new game from `seed`, as the command line asked it: Messy's first two factions, its search, its map and its
    // pass threads.
    private static MessyGame NewGame(ulong seed, string search, string? map, int threads) =>
        MessyGame.New(BakedContent.Data, seed, search, map, threads, Factions.Goblin, Factions.Orc);

    // The game just started, its session made: the smoke runs' own part takes the sim's map there, to check what the
    // views draw against it (MessySimHost.Smoke.cs, decision 506). Nothing else of the host sees it.
    partial void Started(MessyGame game);

    // A restart's new game made, on the sim's thread, before the session takes or refuses it: the smoke runs' part
    // keeps its map aside until the host sees the restart ran.
    partial void Made(MessyGame game);
}
