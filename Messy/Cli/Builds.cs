using System.Globalization;
using Loum.Core;
using Loum.Ecs;
using Loum.Presentation;
using Messy.Game;
using Messy.Game.Commands;

namespace Messy.Cli;

// Every site under construction (#282): where it stands and how far it's built.
[Read<SimId>, Read<Position>, Read<Construction>]
internal readonly partial struct SitesQuery;

/// <summary>
/// What <c>--build</c> asks (#282): the tile of the site's centre, as <c>--place</c> names a building's, the units set to
/// build it, by id, and the tick, null for the one after <c>--place</c>'s, or the run's first without it.
/// </summary>
internal sealed record BuildOrder(int X, int Y, long[] Units, long? At)
{
    /// <summary>Units written <c>2,3,4</c>, each a unit's id from 1, each once: null when it isn't that.</summary>
    internal static long[]? UnitsOf(string text)
    {
        var parts = text.Split(',');
        var units = new long[parts.Length];
        var seen = new HashSet<long>(); // looked up only (D2)
        for (var i = 0; i < parts.Length; i++)
        {
            // A unit twice would have its second order replace its first's job: refused, as a typo.
            if (
                !long.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var unit)
                || unit < 1
                || !seen.Add(unit)
            )
            {
                return null;
            }
            units[i] = unit;
        }
        return units;
    }
}

/// <summary>
/// With <c>--build</c> (#282): its builders sent to the site standing on its tile, an <see cref="AssignBuilder"/> each,
/// as a presenter's right click would send them; then, as they happen, each order rejected, by its
/// <see cref="BuilderRefusal"/>, and the tick the site is built (<see cref="SiteBuilt"/>); and with each of the census's
/// rows, how far the site is built. A watcher, read only, as the census is (decision 406): the site found among those
/// standing at the last tick watched, as a presenter finds it.
/// </summary>
internal sealed class Builds : IWatcher
{
    private readonly SitesQuery _sites;
    private readonly WalkersQuery _walkers;
    private readonly WatchReader<CommandRejected> _rejected;
    private readonly WatchReader<SiteBuilt> _built;
    private readonly BuildOrder _order;
    private readonly long _every;
    private readonly long _last;
    private readonly TextWriter _output;
    private readonly HashSet<long> _sent = []; // the orders' sequences; looked up only (D2)
    private SimId? _site; // the site the orders were sent for, once sent
    private long _builtAt; // the tick it was built, 0 while it isn't

    /// <summary>
    /// The watcher of <paramref name="order"/>, carrying on from <paramref name="before"/>, the one a reload's sim replaces
    /// (decision 422), which keeps its <see cref="SimId"/>s: the site it sent for, and whether it's built.
    /// </summary>
    public Builds(WatchSetup setup, BuildOrder order, long every, long last, TextWriter output, Builds? before)
    {
        _sites = SitesQuery.Build(setup.View);
        _walkers = WalkersQuery.Build(setup.View);
        _rejected = setup.Events<CommandRejected>();
        _built = setup.Events<SiteBuilt>();
        _order = order;
        _every = every;
        _last = last;
        _output = output;
        (_site, _builtAt) = (before?._site, before?._builtAt ?? 0);
    }

    /// <summary>The first of the order's units that's no mobile unit of the sim as it stands; null when each is one.</summary>
    public long? Missing()
    {
        var mobile = new HashSet<long>();
        foreach (var chunk in _walkers.Chunks)
        {
            foreach (var id in chunk.SimId)
                mobile.Add(id.Value);
        }
        foreach (var unit in _order.Units)
        {
            if (!mobile.Contains(unit))
                return unit;
        }
        return null;
    }

    /// <summary>
    /// Sends the order's builders through <paramref name="relay"/> to the site under construction on its tile, between two
    /// ticks, for the next after the relay's input delay (#384): the sequences sent, for the walkers' watcher to leave
    /// their rejections to this one; none when no site under construction stands there, which is said.
    /// </summary>
    public IReadOnlyList<long> Send(Sim sim, CommandRelay relay, int player)
    {
        if (SiteAt(MessyMap.Centre(_order.X, _order.Y)) is not { } site)
        {
            _output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"  tick {sim.Tick + 1}  no site under construction at {_order.X},{_order.Y}: no builder sent"
                )
            );
            return [];
        }
        _site = site;
        // Each unit by its id among the mobile units, as `--move` finds its own, sent in the command line's order; one a
        // reload lost is said and left out.
        var sent = new List<long>();
        var ids = new Dictionary<long, SimId>();
        foreach (var chunk in _walkers.Chunks)
        {
            foreach (var id in chunk.SimId)
                ids[id.Value] = id;
        }
        foreach (var unit in _order.Units)
        {
            if (ids.TryGetValue(unit, out var id))
            {
                var sequence = relay.Send(player, new AssignBuilder(id, site)).Sequence;
                _sent.Add(sequence);
                sent.Add(sequence);
                continue;
            }
            _output.WriteLine(
                string.Create(CultureInfo.InvariantCulture, $"  tick {sim.Tick + 1}  no mobile unit {unit}: not sent")
            );
        }
        return sent;
    }

    public void Watch(in Tick tick)
    {
        foreach (var rejected in _rejected.Read())
        {
            if (!_sent.Contains(rejected.Sequence))
                continue; // another command's, the walkers' watcher's to say
            _output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"  tick {tick.Number}  build order {rejected.Sequence} rejected: {(BuilderRefusal)rejected.Reason}"
                )
            );
        }
        foreach (var built in _built.Read())
        {
            if (built.Site != _site)
                continue;
            _builtAt = tick.Number;
            _output.WriteLine(
                string.Create(CultureInfo.InvariantCulture, $"  tick {tick.Number}  site {_order.X},{_order.Y} built")
            );
        }
        if (_site is not { } site || _builtAt != 0 || (tick.Number % _every != 0 && tick.Number != _last))
            return; // as the census's rows: every few ticks and after the last
        foreach (var row in _sites)
        {
            if (row.SimId != site)
                continue;
            var construction = row.Construction;
            var started = construction.Started ? "" : ", not started";
            _output.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"  site {_order.X},{_order.Y}  {construction.Progress}/{construction.Points} points{started}"
                )
            );
        }
    }

    // The site under construction whose centre is `at`, as the last tick watched left it; none there, or built.
    private SimId? SiteAt(Position at)
    {
        foreach (var row in _sites)
        {
            if (row.Position == at)
                return row.SimId;
        }
        return null;
    }
}
