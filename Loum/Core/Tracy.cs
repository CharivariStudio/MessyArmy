using System.Diagnostics;
#if LOUM_PROFILE
using System.Collections.Concurrent;
using System.Text;
using Loum.Ecs;
using Loum.Interop;
#endif

namespace Loum.Core;

/// <summary>
/// Loum's side of Tracy, in the Profile build (decisions 369 to 373): the zones Loum opens on its own
/// (a tick, each system, each worker's share), the tick's plots and frame mark, and the owner a game
/// zone is named after (<see cref="Profile.Zone"/>). Every entry point is conditional: outside the
/// Profile build the compiler drops its calls, their arguments with them.
/// </summary>
internal static class Tracy
{
    /// <summary>
    /// The names of the zones Loum opens outside a tick (<see cref="BeginZone"/>), each made before the first tick: a
    /// session's on its worker and on the presenter's thread (decision 517, #402).
    /// </summary>
    internal static class Zone
    {
        /// <summary>The snapshot copied and handed over after a tick, on the sim's worker.</summary>
        public const string Publish = "Snapshot published";

        /// <summary>The asks a frame handed over answered, on the sim's worker.</summary>
        public const string Answers = "Asks answered";

        /// <summary>The newest snapshot and answers taken, on the presenter's thread.</summary>
        public const string Take = "Snapshot taken";

        /// <summary>The snapshot built after a frame's ticks, with the sim on the presenter's thread (#416).</summary>
        public const string Build = "Snapshot built";
    }

#if LOUM_PROFILE
    // S1: the statics below are the profiler's, never the sim's: locations made once for the
    // process and each thread's open owners. No tick reads them to compute anything.
    private const int MostOwners = 64; // a thread's owners nested: LOUM_PROFILE_MAX_DEPTH

    private static readonly ConcurrentDictionary<string, ulong> Named = new(StringComparer.Ordinal);

    // Each type's location and name, read once: a type's Name is rebuilt after a collection (.NET
    // keeps its reflection cache weakly), so a tick reading it would allocate (decision 49).
    private static readonly ConcurrentDictionary<Type, (ulong Location, string Name)> Typed = new();

    // A short name's first type: another type of the same name goes by its full name.
    private static readonly ConcurrentDictionary<string, Type> ShortNames = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<(ulong Owner, string Member, int Line), ulong> Sites = new();

    // A presenter's frame zones (#416), by the node's type and its method: `UnitsView._Process`.
    private static readonly ConcurrentDictionary<(Type Owner, string Member), ulong> FrameSites = new();

    // The sim's thread's managed bytes at its last tick's end, Loum's workers' for its passes with them: that thread's
    // own, not the process's, which with the sim on a worker would count the presenter's frames (decision 517, #402).
    // A thread's first tick counts all since the thread started.
    [ThreadStatic]
    private static long _allocated;

    // Every zone and plot Loum opens on its own, made as Tracy is first used, before the first tick:
    // a tick then makes none (decision 49). A sim's systems' zones are made with it (Zones).
    private static readonly int Prepared = PrepareLoum();

    // The zones a thread's game zones are named after, innermost last: the systems' or shares' it runs in.
    [ThreadStatic]
    private static (ulong Location, string Name)[]? _owners;

    [ThreadStatic]
    private static int _depth;

    [ThreadStatic]
    private static bool _named;
#endif

    /// <summary>Begins a tick's zone, on a thread named for Tracy.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void BeginTick()
    {
#if LOUM_PROFILE
        NameThread("Loum sim");
        Begin(Location("Tick"));
#endif
    }

    /// <summary>Ends a tick's zone, plots the managed heap (decision 373) and marks the frame.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void EndTick()
    {
#if LOUM_PROFILE
        End();
        var allocated = Allocations.ManagedBytes;
        Plot(Location("Managed heap (bytes)"), GC.GetTotalMemory(forceFullCollection: false));
        Plot(Location("Managed bytes allocated in the tick"), allocated - _allocated);
        _allocated = allocated;
        Plot(Location("Gen 0 collections"), GC.CollectionCount(0));
        Plot(Location("Gen 1 collections"), GC.CollectionCount(1));
        Plot(Location("Gen 2 collections"), GC.CollectionCount(2));
        Status.Check(Native.loum_profile_frame(), "Marking a Tracy frame");
#endif
    }

    /// <summary>Begins <paramref name="owner"/>'s zone, a system or a pass's share: game zones inside it are named after it.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void BeginOwner(Type owner)
    {
#if LOUM_PROFILE
        var owners = _owners ??= new (ulong, string)[MostOwners];
        if (_depth == owners.Length)
        {
            throw new InvalidOperationException(
                "Tracy's owners nest too deep on this thread (one begun and never ended?)."
            );
        }
        var named = Location(owner);
        Begin(named.Location);
        owners[_depth++] = named;
#endif
    }

    /// <summary>Begins an owner's zone made beforehand (<c>Zones</c>, Profile build): a system's, by its place.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void BeginOwner((ulong Location, string Name) owner)
    {
#if LOUM_PROFILE
        var owners = _owners ??= new (ulong, string)[MostOwners];
        if (_depth == owners.Length)
        {
            throw new InvalidOperationException(
                "Tracy's owners nest too deep on this thread (one begun and never ended?)."
            );
        }
        Begin(owner.Location);
        owners[_depth++] = owner;
#endif
    }

    /// <summary>
    /// Ends a tick's zone on a path that already fails (decision 369): its status unchecked, so the
    /// tick's own error is the one thrown; no plot, no frame mark.
    /// </summary>
    [Conditional("LOUM_PROFILE")]
    internal static void AbandonTick()
    {
#if LOUM_PROFILE
        _ = Native.loum_profile_zone_end(); // B1: on a path that already fails, the tick's own error is the one thrown
#endif
    }

    /// <summary>
    /// Begins a zone of Loum's own outside a tick, named <paramref name="name"/>: one of <see cref="Zone"/>'s names,
    /// made before the first tick. Ended by <see cref="EndZone"/>.
    /// </summary>
    [Conditional("LOUM_PROFILE")]
    internal static void BeginZone(string name)
    {
#if LOUM_PROFILE
        Begin(Location(name));
#endif
    }

    /// <summary>
    /// Begins a presenter's zone in its frame (<c>Loum.Presentation.FrameProfile</c>, #416), named by
    /// <paramref name="owner"/>'s type and <paramref name="member"/>, <c>UnitsView._Process</c>: made the first time,
    /// a type's short name or its full one as a system's is. Ended by <see cref="EndZone"/>.
    /// </summary>
    [Conditional("LOUM_PROFILE")]
    internal static void BeginFrameZone(Type owner, string member)
    {
#if LOUM_PROFILE
        Begin(FrameSite(owner, member));
#endif
    }

#if LOUM_PROFILE
    /// <summary>
    /// The location of <paramref name="owner"/>'s frame zone in <paramref name="member"/>, made the first time.
    /// </summary>
    internal static ulong FrameSite(Type owner, string member) =>
        FrameSites.GetOrAdd((owner, member), static site => Location($"{NameOf(site.Owner)}.{site.Member}"));
#endif

    /// <summary>Ends the zone <see cref="BeginZone"/> or <see cref="BeginFrameZone"/> began.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void EndZone()
    {
#if LOUM_PROFILE
        End();
#endif
    }

    /// <summary>Ends the innermost owner's zone.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void EndOwner()
    {
#if LOUM_PROFILE
        _depth--;
        End();
#endif
    }

    /// <summary>
    /// Makes the calling thread's Tracy state now, which its first tick makes otherwise (decision 484): its name, its
    /// owners' table, and loum_native's state for its zones, made by one empty zone.
    /// <see cref="Sim.MoveToCurrentThread"/> calls it beside <see cref="Wakes.Prepare"/>, so a moved sim's first tick
    /// allocates nothing in the Profile build either. While Tracy isn't running the zone makes nothing, and no zone of
    /// a tick would.
    /// </summary>
    [Conditional("LOUM_PROFILE")]
    internal static void PrepareThread()
    {
#if LOUM_PROFILE
        NameThread("Loum sim");
        _owners ??= new (ulong, string)[MostOwners];
        Begin(Location("Thread prepared"));
        End();
#endif
    }

    /// <summary>Names this thread in Tracy, once.</summary>
    [Conditional("LOUM_PROFILE")]
    internal static void NameThread(string name)
    {
#if LOUM_PROFILE
        if (_named)
            return;
        Status.Check(Native.ProfileThreadName(Encoding.UTF8.GetBytes(name)), "Naming a thread for Tracy");
        _named = true;
#endif
    }

#if LOUM_PROFILE
    /// <summary>A game zone's location (decision 371): its owner's name, then its method and line.</summary>
    internal static ulong CallSite(string member, int line)
    {
        var (owner, name) = _depth > 0 ? _owners![_depth - 1] : (ulong.MaxValue, "Loum"); // !: made with the first owner
        return Sites.GetOrAdd(
            (owner, member, line),
            static (site, ownerName) => Location($"{ownerName}.{site.Member}:{site.Line}"),
            name
        );
    }

    internal static void Begin(ulong location) =>
        Status.Check(Native.loum_profile_zone_begin(location), "Beginning a Tracy zone");

    internal static void End() => Status.Check(Native.loum_profile_zone_end(), "Ending a Tracy zone");

    /// <summary>The location named <paramref name="name"/>, made the first time.</summary>
    internal static ulong Location(string name) => Named.GetOrAdd(name, static n => Make(n));

    /// <summary>
    /// Each system's zone, by its place in <paramref name="systems"/>: a type's second instance as
    /// <c>ThresholdsSystem #2</c>, so each pass shows as itself.
    /// </summary>
    internal static (ulong Location, string Name)[] Zones(IReadOnlyList<ISystem> systems)
    {
        _ = Prepared; // every Loum location made, once, before the first tick
        var zones = new (ulong, string)[systems.Count];
        var seen = new Dictionary<Type, int>(); // looked up only (D2)
        for (var i = 0; i < systems.Count; i++)
        {
            var type = systems[i].GetType();
            var count = seen[type] = seen.GetValueOrDefault(type) + 1;
            var first = Location(type);
            var name = count == 1 ? first.Name : $"{first.Name} #{count}";
            zones[i] = count == 1 ? first : (Location(name), name);
        }
        return zones;
    }

    // The location of a type's zones, made the first time, its name kept with it: its short name,
    // or its full one when another type took the short one first.
    private static (ulong Location, string Name) Location(Type type) =>
        Typed.GetOrAdd(
            type,
            static t =>
            {
                var name = NameOf(t);
                return (Location(name), name);
            }
        );

    // A type's zone name: its short name, or its full one when another type took the short one first.
    private static string NameOf(Type type) =>
        ShortNames.GetOrAdd(type.Name, type) == type ? type.Name : type.FullName ?? type.Name;

    // Decision 369: while Tracy's threads still run, so it sends what it holds and answers its viewer.
    // Windows kills them before the library's statics are destroyed. B1: the status goes unread, since
    // nothing catches a throw here, and .NET would abort a run that ended well.
    private static void StopAtExit(object? sender, EventArgs args) => _ = Native.loum_profile_stop();

    private static int PrepareLoum()
    {
        var made = 0;
        foreach (var type in typeof(Tracy).Assembly.GetTypes())
        {
            if (type.IsAbstract || !(typeof(ISystem).IsAssignableFrom(type) || typeof(IPartJob).IsAssignableFrom(type)))
                continue;
            _ = Location(type);
            made++;
        }
        // The tick's zone and plots (BeginTick, EndTick), the zone that prepares a thread (PrepareThread), and those
        // outside a tick (Zone).
        string[] names =
        [
            "Tick",
            "Thread prepared",
            "Managed heap (bytes)",
            "Managed bytes allocated in the tick",
            "Gen 0 collections",
            "Gen 1 collections",
            "Gen 2 collections",
            Zone.Publish,
            Zone.Answers,
            Zone.Take,
            Zone.Build,
        ];
        foreach (var name in names)
            _ = Location(name);
        AppDomain.CurrentDomain.ProcessExit += StopAtExit; // last: Tracy has answered by now
        return made + names.Length;
    }

    private static void Plot(ulong location, long value) =>
        Status.Check(Native.loum_profile_plot(location, value), "Plotting for Tracy");

    private static ulong Make(string name)
    {
        Status.Check(Native.ProfileLocation(Encoding.UTF8.GetBytes(name), out var location), "Making a Tracy location");
        return location;
    }
#endif
}
