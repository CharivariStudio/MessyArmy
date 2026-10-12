// Friflo.Engine.ECS 3.6.0 + SoftwareBrewer.Events (IEventBus). Not part of Messy.sln.

// Presenter -> sim round trip: a "Build" click assigns workers to a new construction site.
//
//   Presenter (UI, engine side)          Sim (engine-agnostic, deterministic)
//   ---------------------------          ------------------------------------
//   click -> StartConstruction  ──────►  CommandQueue ──► Tick: validate + apply
//   ghost shown (optimistic)                              ConstructionSystem
//   reacts to events            ◄──────  IEventBus (SoftwareBrewer.Events)
//
// The presenter never touches entities or components: it sends commands carrying plain ids,
// and it reads results from events. The same command could come from the network or a replay.

using Friflo.Engine.ECS;
using SoftwareBrewer.Events;

// =====================================================================================
// Sim: data
// =====================================================================================
enum Stat { BuildSpeed }

struct Inherits : IComponent { public Entity Parent; }   // unit -> faction -> family
struct Faction  : IComponent { }                         // marks faction entities
struct Worker   : IComponent { public int BaseBuildRate; }  // work points per tick
struct AssignedTo : IComponent { public Entity Site; }

struct ConstructionSite : IComponent
{
    public string BuildingKey;
    public int X, Y;
    public int Progress, Required;
    public Entity Faction;
}

struct Building : IComponent { public string Key; public int X, Y; }

struct StatModifier : IRelation<Stat>
{
    public Stat Stat;
    public int Flat, Percent;
    public Stat GetRelationKey() => Stat;
}

/// From YAML: "sawmill: { work: 120, max_workers: 3 }".
record BuildingDef(string Key, int Work, int MaxWorkers);

// =====================================================================================
// Boundary: commands in, events out. Plain ids only: no Entity handles cross the boundary.
// =====================================================================================

/// RequestId lets the presenter match the result to its click (same idea as IActionPacket).
struct StartConstruction
{
    public ushort RequestId;
    public int FactionId;
    public string BuildingKey;
    public int X, Y;
    public int[] WorkerIds;
}

struct ConstructionStarted    : IEvent { public ushort RequestId; public int SiteId; public string BuildingKey; public int[] WorkerIds; }
struct CommandRejected        : IEvent { public ushort RequestId; public string Reason; }
struct ConstructionProgressed : IEvent { public int SiteId; public int Progress, Required; }
struct ConstructionCompleted  : IEvent { public int SiteId; public string BuildingKey; public int[] ReleasedWorkerIds; }

// =====================================================================================
// Sim
// =====================================================================================
sealed class Sim
{
    private readonly EntityStore _store = new();
    private readonly Dictionary<string, BuildingDef> _buildings;
    private readonly Queue<StartConstruction> _commands = new();
    private readonly IEventBus _events;

    public EntityStore Store => _store;   // setup only; the presenter doesn't use it
    public int Tick { get; private set; }

    public Sim(IEventBus events, IEnumerable<BuildingDef> buildings)
    {
        _events = events;
        _buildings = buildings.ToDictionary(b => b.Key);
    }

    /// Called by the presenter (or the network layer). Applied at the start of the next tick,
    /// in arrival order, so every peer applies the same commands in the same order.
    public void Enqueue(in StartConstruction command) => _commands.Enqueue(command);

    public void Step()
    {
        Tick++;
        // Commands are applied one by one, outside any query, so each sees the previous one's
        // effects (two clicks using the same worker in one tick: the second is rejected).
        while (_commands.TryDequeue(out var command))
            Apply(command);
        RunConstruction();
    }

    // ---------- command handling ----------
    private void Apply(in StartConstruction cmd)
    {
        var reason = Validate(cmd, out var faction, out var def);
        if (reason != null)
        {
            _events.Raise(new CommandRejected { RequestId = cmd.RequestId, Reason = reason });
            return;
        }

        var site = _store.CreateEntity(
            new EntityName($"site:{def!.Key}"),
            new ConstructionSite { BuildingKey = def.Key, X = cmd.X, Y = cmd.Y, Required = def.Work, Faction = faction });

        foreach (var id in cmd.WorkerIds)
            _store.GetEntityById(id).AddComponent(new AssignedTo { Site = site });

        _events.Raise(new ConstructionStarted
        {
            RequestId = cmd.RequestId, SiteId = site.Id, BuildingKey = def.Key, WorkerIds = cmd.WorkerIds,
        });
    }

    /// Returns null when valid, otherwise a reason the presenter can show.
    private string? Validate(in StartConstruction cmd, out Entity faction, out BuildingDef? def)
    {
        faction = default;
        if (!_buildings.TryGetValue(cmd.BuildingKey, out def))
            return $"unknown building '{cmd.BuildingKey}'";
        if (!_store.TryGetEntityById(cmd.FactionId, out faction) || faction.IsNull || !faction.HasComponent<Faction>())
            return "unknown faction";
        if (cmd.WorkerIds.Length == 0)
            return "no worker selected";
        if (cmd.WorkerIds.Length > def.MaxWorkers)
            return $"{def.Key} takes at most {def.MaxWorkers} workers";
        if (cmd.WorkerIds.Distinct().Count() != cmd.WorkerIds.Length)
            return "same worker selected twice";

        foreach (var id in cmd.WorkerIds)
        {
            if (!_store.TryGetEntityById(id, out var worker) || worker.IsNull || !worker.HasComponent<Worker>())
                return $"#{id} is not a worker";
            if (Parent(worker) != faction)
                return $"{worker.Name.value} is not yours";
            if (worker.HasComponent<AssignedTo>())
                return $"{worker.Name.value} is busy";
        }
        // A sim must also check occupancy, cost, tech... omitted here.
        return null;
    }

    // ---------- systems ----------
    private void RunConstruction()
    {
        // 1. Each assigned worker adds its (modified) build rate to its site.
        _store.Query<Worker, AssignedTo>().ForEachEntity((ref Worker worker, ref AssignedTo assigned, Entity e) =>
        {
            ref var site = ref assigned.Site.GetComponent<ConstructionSite>();
            site.Progress = Math.Min(site.Required, site.Progress + Modified(e, Stat.BuildSpeed, worker.BaseBuildRate));
        });

        // 2. Report progress; turn finished sites into buildings and release their workers.
        var buffer = _store.GetCommandBuffer();
        var raised = new List<Action>();   // raise after Playback: handlers never run mid-query
        _store.Query<ConstructionSite>().ForEachEntity((ref ConstructionSite site, Entity e) =>
        {
            var progressed = new ConstructionProgressed { SiteId = e.Id, Progress = site.Progress, Required = site.Required };
            raised.Add(() => _events.Raise(progressed));
            if (site.Progress < site.Required) return;

            var released = new List<int>();
            foreach (var worker in _store.Query<AssignedTo>().Entities)
            {
                if (worker.GetComponent<AssignedTo>().Site != e) continue;
                buffer.RemoveComponent<AssignedTo>(worker.Id);
                released.Add(worker.Id);
            }
            buffer.RemoveComponent<ConstructionSite>(e.Id);
            buffer.AddComponent(e.Id, new Building { Key = site.BuildingKey, X = site.X, Y = site.Y });

            var completed = new ConstructionCompleted { SiteId = e.Id, BuildingKey = site.BuildingKey, ReleasedWorkerIds = released.ToArray() };
            raised.Add(() => _events.Raise(completed));
        });
        buffer.Playback();
        foreach (var raise in raised) raise();
    }

    // ---------- read-only views for the presenter (plain data, no entities) ----------
    public IReadOnlyList<(int Id, string Name, bool Busy)> Workers(int factionId)
    {
        var faction = _store.GetEntityById(factionId);
        var result = new List<(int, string, bool)>();
        foreach (var e in _store.Query<Worker>().Entities)
            if (Parent(e) == faction)
                result.Add((e.Id, e.Name.value, e.HasComponent<AssignedTo>()));
        // Query order follows archetypes (it changes when AssignedTo is added/removed): sort for a stable UI.
        result.Sort((l, r) => l.Item1.CompareTo(r.Item1));
        return result;
    }

    // ---------- inheritance helpers (same as the ECS comparison samples) ----------
    private static Entity Parent(Entity e)
        => e.TryGetComponent<Inherits>(out var inherits) ? inherits.Parent : default;

    private static int Modified(Entity e, Stat stat, int baseValue)
    {
        int flat = 0, percent = 0;
        for (var host = e; !host.IsNull; host = Parent(host))
            foreach (var m in host.GetRelations<StatModifier>())
                if (m.Stat == stat) { flat += m.Flat; percent += m.Percent; }
        var value = baseValue + flat;
        return value + value * percent / 100;
    }
}

// =====================================================================================
// Presenter: stands in for a Unity/Godot UI. Only ids, commands and events.
// =====================================================================================
sealed class ConstructionPresenter
{
    private readonly Sim _sim;
    private readonly int _factionId;
    private readonly List<int> _selection = new();
    private readonly Dictionary<ushort, string> _ghosts = new();   // requestId -> ghost shown at click
    private ushort _nextRequestId = 1;                              // 0 = "no local origin"

    public ConstructionPresenter(Sim sim, IEventBus events, int factionId)
    {
        _sim = sim;
        _factionId = factionId;
        events.Subscribe(new EventBinding<ConstructionStarted>(OnStarted));
        events.Subscribe(new EventBinding<CommandRejected>(OnRejected));
        events.Subscribe(new EventBinding<ConstructionProgressed>(OnProgressed));
        events.Subscribe(new EventBinding<ConstructionCompleted>(OnCompleted));
    }

    public void ShowWorkerPanel()
    {
        foreach (var (id, name, busy) in _sim.Workers(_factionId))
            Ui($"  [{(busy ? "busy" : "idle")}] #{id} {name}");
    }

    public void SelectWorkers(params int[] ids)
    {
        _selection.Clear();
        _selection.AddRange(ids);
        Ui($"selected {string.Join(", ", ids.Select(i => "#" + i))}");
    }

    /// The emulated click: "Build <building>" with the current selection, on a tile.
    public void OnBuildButtonClicked(string buildingKey, int x, int y)
    {
        var requestId = _nextRequestId++;
        _ghosts[requestId] = $"{buildingKey} at ({x},{y})";
        Ui($"click Build {buildingKey} at ({x},{y}) -> request {requestId}, ghost shown");

        _sim.Enqueue(new StartConstruction
        {
            RequestId = requestId, FactionId = _factionId, BuildingKey = buildingKey,
            X = x, Y = y, WorkerIds = _selection.ToArray(),
        });
        _selection.Clear();
    }

    private void OnStarted(in ConstructionStarted e)
    {
        if (_ghosts.Remove(e.RequestId, out var ghost))
            Ui($"request {e.RequestId} accepted: ghost {ghost} -> scaffolding (site #{e.SiteId}), workers walk over");
    }

    private void OnRejected(in CommandRejected e)
    {
        if (_ghosts.Remove(e.RequestId, out var ghost))
            Ui($"request {e.RequestId} rejected: remove ghost {ghost}, toast \"{e.Reason}\"");
    }

    private void OnProgressed(in ConstructionProgressed e)
        => Ui($"site #{e.SiteId} progress bar {e.Progress}/{e.Required}");

    private void OnCompleted(in ConstructionCompleted e)
        => Ui($"site #{e.SiteId} done: show {e.BuildingKey} model, workers {string.Join(", ", e.ReleasedWorkerIds.Select(i => "#" + i))} idle again");

    private static void Ui(string message) => Console.WriteLine($"[UI ] {message}");
}

// =====================================================================================
// Setup + emulated session
// =====================================================================================
static class Program
{
    static void Main()
    {
        var events = new EventBusInstance();
        var sim = new Sim(events, [new BuildingDef("sawmill", Work: 120, MaxWorkers: 3), new BuildingDef("well", 60, 1)]);
        var store = sim.Store;

        // What the YAML loader would produce: the worker family builds 50% faster.
        var workerFamily = store.CreateEntity(new EntityName("family:worker"));
        workerFamily.AddRelation(new StatModifier { Stat = Stat.BuildSpeed, Percent = 50 });
        var bruteFamily = store.CreateEntity(new EntityName("family:brute"));

        var skeletons = store.CreateEntity(new EntityName("faction:skeleton"), new Faction(), new Inherits { Parent = workerFamily });
        var orcs      = store.CreateEntity(new EntityName("faction:orc"), new Faction(), new Inherits { Parent = bruteFamily });

        Entity Unit(string name, Entity faction)
            => store.CreateEntity(new EntityName(name), new Worker { BaseBuildRate = 10 }, new Inherits { Parent = faction });

        var s1 = Unit("Skeleton A", skeletons);
        var s2 = Unit("Skeleton B", skeletons);
        Unit("Skeleton C", skeletons);
        var grunt = Unit("Orc grunt", orcs);

        var ui = new ConstructionPresenter(sim, events, skeletons.Id);

        Console.WriteLine("== player opens the worker panel");
        ui.ShowWorkerPanel();

        Console.WriteLine("== player selects two skeletons and clicks Build sawmill");
        ui.SelectWorkers(s1.Id, s2.Id);
        ui.OnBuildButtonClicked("sawmill", 4, 2);

        Console.WriteLine("== same frame: player reuses Skeleton B for a well, and tries to grab an orc");
        ui.SelectWorkers(s2.Id);
        ui.OnBuildButtonClicked("well", 6, 2);
        ui.SelectWorkers(grunt.Id);
        ui.OnBuildButtonClicked("well", 7, 2);

        for (var i = 0; i < 5; i++)
        {
            sim.Step();
            Console.WriteLine($"-- end of tick {sim.Tick}");
        }

        Console.WriteLine("== worker panel after completion");
        ui.ShowWorkerPanel();
    }
}
