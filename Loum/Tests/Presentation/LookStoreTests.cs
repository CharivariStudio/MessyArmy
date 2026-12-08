using Loum.Presentation.Looks;

namespace Loum.Tests.Presentation;

/// <summary>
/// The looks a presenter asked for (decision 504), the engine's loading a fake: each loaded the first time it's asked for
/// and kept; a set preloaded in the background, its progress reported up to 1, a later ask taking each, finished or
/// not; what's missing or of another type said once and given empty.
/// </summary>
public sealed class LookStoreTests
{
    private static readonly LookId Warehouse = new("buildings", "warehouse");
    private static readonly LookId Farm = new("buildings", "farm");
    private static readonly LookId Gone = new("buildings", "gone");

    private class Look;

    private sealed class BuildingLook : Look;

    private sealed class UnitLook : Look;

    // A loader whose looks are made on demand, counting each load; a background load takes `Frames` frames, its
    // progress a share of them.
    private sealed class Loader : ILookLoader<Look>
    {
        private readonly Dictionary<LookId, int> _started = [];

        public List<LookId> Loads { get; } = [];

        public List<LookId> Starts { get; } = [];

        public List<LookId> Finishes { get; } = [];

        public HashSet<LookId> Missing { get; } = [Gone];

        public int Frames { get; init; } = 2;

        public int Frame { get; private set; }

        public Look? Load(LookId id)
        {
            Loads.Add(id);
            return Missing.Contains(id) ? null : new BuildingLook();
        }

        public bool Start(LookId id)
        {
            if (Missing.Contains(id))
                return false;
            Starts.Add(id);
            _started[id] = Frame;
            return true;
        }

        public float? Progress(LookId id) =>
            Frame - _started[id] >= Frames ? null : (float)(Frame - _started[id]) / Frames;

        public Look? Finish(LookId id)
        {
            Finishes.Add(id);
            return new BuildingLook();
        }

        public Task NextFrame()
        {
            Frame++;
            return Task.CompletedTask;
        }
    }

    private sealed class Reports : IProgress<float>
    {
        public List<float> Values { get; } = [];

        public void Report(float value) => Values.Add(value);
    }

    [Fact]
    public void A_look_is_loaded_the_first_time_it_is_asked_for_and_kept()
    {
        var loader = new Loader();
        var store = new LookStore<Look>(loader, _ => Assert.Fail("nothing to say"));

        var first = store.Of<BuildingLook>(Warehouse);

        Assert.Same(first, store.Of<BuildingLook>(Warehouse));
        Assert.NotSame(first, store.Of<BuildingLook>(Farm));
        Assert.Equal([Warehouse, Farm], loader.Loads);
    }

    [Fact]
    public async Task A_preload_loads_in_the_background_its_progress_reported_up_to_one_and_the_looks_kept()
    {
        var loader = new Loader { Frames = 4 };
        var store = new LookStore<Look>(loader, _ => Assert.Fail("nothing to say"));
        var reports = new Reports();

        await store.Preload([Warehouse, Farm, Warehouse], reports);

        Assert.Equal([Warehouse, Farm], loader.Starts);
        Assert.Equal([0f, 0.25f, 0.5f, 0.75f, 1f], reports.Values);
        Assert.Equal([Warehouse, Farm], loader.Finishes);
        _ = store.Of<BuildingLook>(Warehouse);
        _ = store.Of<BuildingLook>(Farm);
        Assert.Empty(loader.Loads); // kept by the preload
    }

    [Fact]
    public async Task A_preload_of_looks_kept_already_starts_nothing_and_reports_done()
    {
        var loader = new Loader();
        var store = new LookStore<Look>(loader, _ => Assert.Fail("nothing to say"));
        _ = store.Of<BuildingLook>(Warehouse);
        var reports = new Reports();

        await store.Preload([Warehouse], reports);

        Assert.Empty(loader.Starts);
        Assert.Equal([1f], reports.Values);
    }

    [Fact]
    public async Task A_look_asked_for_before_its_preload_ends_is_taken_from_it_once()
    {
        var loader = new SlowLoader();
        var store = new LookStore<Look>(loader, _ => Assert.Fail("nothing to say"));

        var preload = store.Preload([Warehouse, Farm]);
        var taken = store.Of<BuildingLook>(Warehouse); // the preload awaits a frame: its load still running
        loader.Frame.SetResult();
        await preload;

        Assert.Same(taken, store.Of<BuildingLook>(Warehouse));
        Assert.Equal([Warehouse, Farm], loader.Finishes); // the warehouse's once, by Of
        Assert.Empty(loader.Loads);
    }

    // A loader whose loads run until its frame is let through.
    private sealed class SlowLoader : ILookLoader<Look>
    {
        public TaskCompletionSource Frame { get; } = new();

        public List<LookId> Loads { get; } = [];

        public List<LookId> Finishes { get; } = [];

        public Look? Load(LookId id)
        {
            Loads.Add(id);
            return new BuildingLook();
        }

        public bool Start(LookId id) => true;

        public float? Progress(LookId id) => Frame.Task.IsCompleted ? null : 0.5f;

        public Look? Finish(LookId id)
        {
            Finishes.Add(id);
            return new BuildingLook();
        }

        public Task NextFrame() => Frame.Task;
    }

    [Fact]
    public async Task A_look_with_nothing_to_load_is_said_once_and_given_empty()
    {
        var loader = new Loader();
        var said = new List<string>();
        var store = new LookStore<Look>(loader, said.Add);

        await store.Preload([Gone]);
        var empty = store.Of<BuildingLook>(Gone);

        Assert.Same(empty, store.Of<BuildingLook>(Gone));
        Assert.Equal(
            [
                "`buildings.gone` has no look to load: write the looks (Write looks, decision 504), or check its entry is in the data",
            ],
            said
        );
    }

    [Fact]
    public async Task A_preloaded_look_that_fails_is_said_and_left_for_a_later_ask()
    {
        var loader = new FailingLoader();
        var said = new List<string>();
        var store = new LookStore<Look>(loader, said.Add);

        await store.Preload([Warehouse]);
        _ = store.Of<BuildingLook>(Warehouse);

        Assert.Single(said);
        Assert.Equal([Warehouse], loader.Loads);
    }

    // A loader whose background loads all fail, and loads now bring nothing.
    private sealed class FailingLoader : ILookLoader<Look>
    {
        public List<LookId> Loads { get; } = [];

        public Look? Load(LookId id)
        {
            Loads.Add(id);
            return null;
        }

        public bool Start(LookId id) => true;

        public float? Progress(LookId id) => null;

        public Look? Finish(LookId id) => null;

        public Task NextFrame() => Task.CompletedTask;
    }

    [Fact]
    public void A_look_of_another_type_is_said_once_and_given_empty_each_time()
    {
        var loader = new Loader();
        var said = new List<string>();
        var store = new LookStore<Look>(loader, said.Add);
        var kept = store.Of<BuildingLook>(Warehouse);

        var wrong = store.Of<UnitLook>(Warehouse);

        Assert.NotSame(wrong, store.Of<UnitLook>(Warehouse));
        Assert.Same(kept, store.Of<BuildingLook>(Warehouse));
        Assert.Equal(
            [
                "`buildings.warehouse`'s look is a BuildingLook, not a UnitLook: write the looks again (Write looks), then build",
            ],
            said
        );
    }

    [Fact]
    public async Task A_look_named_by_no_id_is_refused_before_anything_loads()
    {
        var loader = new Loader();
        var store = new LookStore<Look>(loader, _ => { });

        _ = Assert.Throws<ArgumentException>(() => store.Of<BuildingLook>(default));
        _ = await Assert.ThrowsAsync<ArgumentException>(() => store.Preload([Warehouse, default]));
        _ = await Assert.ThrowsAsync<ArgumentException>(() => store.Preload([new LookId("buildings", "")]));
        Assert.Empty(loader.Starts);
        Assert.Empty(loader.Loads);
    }

    [Fact]
    public void A_look_is_named_by_the_bakes_handle_as_the_data_names_its_entry()
    {
        var id = LookId.Of(new Loum.Authoring.EntryKey<Loum.Tests.Authoring.CritterEntry>("rat"));

        Assert.Equal(new LookId("critters", "rat"), id);
        Assert.Equal("critters.rat", id.ToString());
        Assert.True(id.IsValid);
        Assert.False(default(LookId).IsValid);
    }
}
