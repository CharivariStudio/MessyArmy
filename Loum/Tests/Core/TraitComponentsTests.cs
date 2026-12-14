using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.Tests.Authoring;
using Loum.TestSupport;

namespace Loum.Tests.Core;

/// <summary>
/// Named traits as components (decision 511), as a game's file the bake writes declares them, here by hand: a query
/// reads a trait as one term whatever its storage, its stats through its component with their modifiers; a component
/// grants a trait; a code tag held as bits; each storage's walk, its conditions and its saves.
/// </summary>
public sealed class TraitComponentsTests
{
    // A mason builds at 30, an idler doesn't build; calm sorts both into zones, the mason serene (70), the idler tense
    // (30); busy, granted by a mason's job, gives 5 more rate; eager, from the units' `while` reading busy, 10 more.
    internal const string Text = """
        sim: { ticks_per_second: 20 }
        families:
          types:
            brute: { traits: {} }
        factions:
          types:
            orc: { is: brute, traits: {} }
        units:
          types:
            mason: { is: orc, traits: { include: [ builder, calm ], builder: { stats: { rate: { start: 30 } } }, calm: { stats: { value: { start: 70 } } }, while: [ { when: { has: busy }, grants: { include: [ lazy ], modifiers: [ { stat: builder.rate, flat: 10 } ] } } ] } }
            idler: { is: orc, traits: { include: [ calm, lazy ], calm: { stats: { value: { start: 30 } } } } }
        traits:
          types:
            builder: { stats: { rate: { start: 10, max: 100 } } }
            busy: { modifiers: [ { stat: builder.rate, flat: 5 } ] }
            lazy: {}
            calm:
              stats:
                value:
                  start: 0
                  max: 100
                  zones:
                    tense: { from: 0 }
                    serene: { from: 50 }
        """;

    private static readonly GameData Data = TestSims.Load(Text);

    private static Sim Units(int masons = 2, int idlers = 2) =>
        new(
            1,
            Data,
            SimStart.Empty.Spawn(Data.Find<UnitEntry>("mason"), masons).Spawn(Data.Find<UnitEntry>("idler"), idlers),
            threads: 1
        );

    // A named trait's storage as `check` says it: `table`, or `bits, ` and why.
    private static string StorageOf(GameData data, string key)
    {
        var trait = data.Ids<TraitEntry>().ToArray().AsValueEnumerable().First(t => data.Key(t) == key).Index;
        return data.StorageOf(trait) == Storage.Bits ? $"bits, {data.StorageWhy(trait)}" : "table";
    }

    [Fact]
    public void The_data_says_each_traits_storage()
    {
        Assert.Equal("table", StorageOf(Data, "builder"));
        Assert.Equal("table", StorageOf(Data, "busy"));
        Assert.Equal("bits, a zone of `calm.value`", StorageOf(Data, "serene"));
        Assert.Equal("bits, a zone of `calm.value`", StorageOf(Data, "tense"));
    }

    [Fact]
    public void Check_lists_each_named_traits_storage_and_why()
    {
        var folder = Directory.CreateTempSubdirectory("loum-storage-");
        try
        {
            File.WriteAllText(Path.Combine(folder.FullName, "data.yaml"), Text);

            var (code, output) = DataKit.Check(
                folder.FullName,
                WithStorage("busy", Storage.Bits),
                Path.Combine(Path.GetTempPath(), "loum-no-assets")
            );

            Assert.True(code == 0, output);
            var lines = output.ReplaceLineEndings("\n").Split('\n');
            var title = Array.IndexOf(lines, "The named traits' storage (6), decision 511:");
            Assert.True(title >= 0, output);
            Assert.Equal(
                [
                    "  builder: table",
                    "  busy: bits, the game's `TraitStorage` at Storage.cs(1,1)",
                    "  calm: table",
                    "  lazy: bits, a `while` of `units.mason`",
                    "  serene: bits, a zone of `calm.value`",
                    "  tense: bits, a zone of `calm.value`",
                ],
                lines[(title + 1)..(title + 7)]
            );
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_trait_is_read_by_its_component_its_stat_a_Bounded()
    {
        using var sim = Units();
        sim.Step();
        var seen = new List<(long Id, int Rate)>();

        foreach (var row in BuilderQuery.Build(sim.World))
            seen.Add((row.SimId.Value, row.Builder.Rate.Value));

        Assert.Equal([(1, 3_000), (2, 3_000)], seen);
    }

    [Fact]
    public void A_unit_holding_a_trait_through_its_type_reads_its_types_stat_and_one_holding_it_too_its_own()
    {
        // Decision 334: the orcs' morale is their faction's, 80; a chief holds his own, 30, his type's never in his sums.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ], morale: { stats: { value: { start: 80 } } } } } } }
            units:
              types:
                grunt: { is: orc, traits: {} }
                chief: { is: orc, traits: { include: [ morale ], morale: { stats: { value: { start: 30 } } } } }
            traits:
              types:
                morale: { stats: { value: { start: 0, max: 100 } } }
            """
        );
        using var sim = new Sim(
            1,
            data,
            SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 2).Spawn(data.Find<UnitEntry>("chief"), 1),
            threads: 1
        );
        sim.Step();
        var seen = new List<(long Id, int Value)>();

        foreach (var row in MoraleQuery.Build(sim.World))
            seen.Add((row.SimId.Value, row.Morale.Value.Value));

        Assert.Equal([(1, 8_000), (2, 8_000), (3, 3_000)], seen.AsValueEnumerable().Order().ToArray());
        var refused = Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var row in MoraleWriteQuery.Build(sim.World))
                row.Morale.Value.Change(1);
        });
        Assert.Contains("its type's, held through `shared`", refused.Message);
    }

    [Fact]
    public void A_trait_written_through_its_component_changes_its_stored_value()
    {
        using var sim = Units();
        sim.Step();

        foreach (var row in BuilderWriteQuery.Build(sim.World))
            row.Builder.Rate.Change(-1_000);
        var seen = new List<(int Value, int Base)>();
        foreach (var row in BuilderQuery.Build(sim.World))
            seen.Add((row.Builder.Rate.Value, row.Builder.Rate.Base));

        Assert.Equal([(2_000, 2_000), (2_000, 2_000)], seen);
    }

    [Fact]
    public void An_optional_trait_says_which_rows_hold_it()
    {
        using var sim = Units();
        sim.Step();
        var seen = new List<(long Id, bool Has, int Rate)>();

        foreach (var row in MaybeBuilderQuery.Build(sim.World))
            seen.Add((row.SimId.Value, row.HasBuilder, row.HasBuilder ? row.Builder.Rate.Value : -1));

        Assert.Equal(
            [(1, true, 3_000), (2, true, 3_000), (3, false, -1), (4, false, -1)],
            seen.AsValueEnumerable().Order().ToArray()
        );
    }

    [Fact]
    public void A_trait_stored_as_bits_is_read_by_its_bit_its_zone_changing_with_no_table()
    {
        using var sim = Units();
        sim.Step(); // the zones placed
        var serene = new List<long>();
        var other = new List<long>();
        var holders = SereneQuery.Build(sim.World);
        var others = NotSereneQuery.Build(sim.World);

        foreach (var row in holders)
            serene.Add(row.SimId.Value);
        foreach (var row in others)
            other.Add(row.SimId.Value);

        Assert.Equal([1, 2], serene.AsValueEnumerable().Order().ToArray());
        Assert.Equal([3, 4], other.AsValueEnumerable().Order().ToArray());
        Assert.Equal(2, holders.Count());
        Assert.Equal(2, others.Count());
    }

    [Fact]
    public void A_bits_trait_its_template_holds_takes_or_leaves_out_its_chunks_whole_and_a_grant_adds_rows()
    {
        // lazy: the idlers' template's, and a busy mason's through the `while` reading busy; bits, that `while` changing it.
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        sim.Send(0, new Change(1, How.GiveJob));
        sim.Step(); // busy granted, the `while` holding the tick after its mark: lazy given by the evaluation
        var lazy = new List<long>();
        var other = new List<long>();
        var holders = LazyQuery.Build(sim.World);
        var others = NotLazyQuery.Build(sim.World);

        foreach (var row in holders)
            lazy.Add(row.SimId.Value);
        foreach (var row in others)
            other.Add(row.SimId.Value);

        Assert.Equal("bits, a `while` of `units.mason`", StorageOf(Data, "lazy"));
        Assert.Equal([1, 3, 4], lazy.AsValueEnumerable().Order().ToArray());
        Assert.Equal([2], other.AsValueEnumerable().Order().ToArray());
        Assert.Equal(3, holders.Count());
        Assert.Equal(1, others.Count());
    }

    [Fact]
    public void A_grant_gives_its_trait_and_its_modifiers_and_takes_them_when_its_component_goes()
    {
        using var sim = Units();
        Changer? made = null;
        sim.Add(setup => made = new Changer(setup));
        var changer = made!; // !: made as it was added
        sim.Step();

        sim.Send(0, new Change(1, How.GiveJob));
        sim.Step();
        var given = Busy(sim);
        var rates = Rates(sim);
        sim.Send(0, new Change(1, How.TakeJob));
        sim.Step();

        Assert.Empty(changer.Refused);
        Assert.Equal([1L], given);
        // busy's 5 and the `while` reading it, 10: the trait held, its modifiers and conditions with it.
        Assert.Equal([(1L, 4_500), (2L, 3_000)], rates);
        Assert.Empty(Busy(sim));
        Assert.Equal([(1L, 3_000), (2L, 3_000)], Rates(sim));
    }

    [Fact]
    public void A_trait_two_components_grant_stays_while_either_does()
    {
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();

        sim.Send(0, new Change(1, How.GiveJob));
        sim.Send(0, new Change(1, How.Rush));
        sim.Step();
        sim.Send(0, new Change(1, How.TakeJob));
        sim.Step();
        var kept = Busy(sim);
        sim.Send(0, new Change(1, How.Calm));
        sim.Step();

        Assert.Equal([1L], kept);
        Assert.Empty(Busy(sim));
    }

    [Fact]
    public void Rows_a_bit_scatters_in_a_chunk_are_walked_by_runs_each_rows_stats_with_it()
    {
        // Five masons in one table, each building at its own rate, the second and fourth marked: a run of one row at
        // a time, the rows between skipped, each row's stat the one at its place.
        using var sim = Units(masons: 5, idlers: 1);
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        foreach (var row in BuilderWriteQuery.Build(sim.World))
            row.Builder.Rate.Change(row.SimId.Value * 100);
        sim.Send(0, new Change(2, How.Mark));
        sim.Send(0, new Change(4, How.Mark));
        sim.Step();
        var marked = new List<(long Id, int Rate)>();
        var other = new List<(long Id, int Rate)>();
        var holding = MarkedBuildersQuery.Build(sim.World);

        foreach (var row in holding)
            marked.Add((row.SimId.Value, row.Builder.Rate.Value));
        foreach (var row in UnmarkedBuildersQuery.Build(sim.World))
            other.Add((row.SimId.Value, row.Builder.Rate.Value));

        Assert.Equal([(2, 3_200), (4, 3_400)], marked);
        Assert.Equal([(1, 3_100), (3, 3_300), (5, 3_500)], other);
        Assert.Equal(2, holding.Count());
    }

    [Fact]
    public void Count_is_refused_inside_the_loop_of_a_query_naming_a_bit()
    {
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        sim.Send(0, new Change(3, How.Mark));
        sim.Step();
        var marked = MarkedQuery.Build(sim.World);

        var refused = Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var _ in marked)
                marked.Count();
        });

        Assert.Contains("its own running loop forbids", refused.Message);
        Assert.Equal(1, marked.Count()); // after the loop, the walk counts
    }

    [Fact]
    public void A_bits_term_takes_a_types_companion_another_term_matches_as_holding_nothing()
    {
        // The orcs' morale is their faction's, on its companion, a row of a stat query; calm sorts the grunts, tense.
        var data = TestSims.Load(
            """
            sim: { ticks_per_second: 20 }
            families: { types: { brute: { traits: {} } } }
            factions: { types: { orc: { is: brute, traits: {}, shared: { include: [ morale ], morale: { stats: { value: { start: 80 } } } } } } }
            units: { types: { grunt: { is: orc, traits: { include: [ calm ], calm: { stats: { value: { start: 30 } } } } } } }
            traits:
              types:
                morale: { stats: { value: { start: 0, max: 100 } } }
                calm: { stats: { value: { start: 0, max: 100, zones: { tense: { from: 0 }, serene: { from: 50 } } } } }
            """
        );
        using var sim = new Sim(1, data, SimStart.Empty.Spawn(data.Find<UnitEntry>("grunt"), 2), threads: 1);
        sim.Step();
        var values = new List<int>();

        foreach (var row in StatsNotSereneQuery.Build(sim.World))
            values.Add(row.Bounded.Value);

        Assert.Equal([3_000, 3_000, 8_000], values.AsValueEnumerable().Order().ToArray());
    }

    [Fact]
    public void A_component_granting_a_trait_that_includes_one_with_stats_is_refused_when_the_sim_is_built()
    {
        var data = TestSims.Load(
            Text.Replace("busy: { modifiers:", "busy: { include: [ builder ], modifiers:", StringComparison.Ordinal)
        );

        var refused = Assert.Throws<InvalidOperationException>(() => new Sim(1, data, SimStart.Empty));

        Assert.Contains("grants traits.busy, which includes traits.builder, a trait with stats", refused.Message);
    }

    [Fact]
    public void A_tag_held_as_bits_is_flipped_at_the_slot_and_read_by_its_bit()
    {
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        var unit = sim.SpawnSystem.Find(new SimId(3));
        var before = sim.World.TypeOf(unit);

        sim.Send(0, new Change(3, How.Mark));
        sim.Step();
        var marked = Marked(sim);
        var after = sim.World.TypeOf(unit);
        sim.Send(0, new Change(3, How.Unmark));
        sim.Step();

        Assert.Equal([3L], marked);
        Assert.Equal(before, after); // no table moved: a bit in the tag words
        Assert.Empty(Marked(sim));
    }

    [Fact]
    public void Code_never_adds_nor_removes_a_traits_component()
    {
        using var sim = Units();
        Changer? made = null;
        sim.Add(setup => made = new Changer(setup));
        var changer = made!; // !: made as it was added
        sim.Step();

        sim.Send(0, new Change(1, How.AddBusy));
        sim.Send(0, new Change(1, How.RemoveBuilder));
        sim.Step();

        Assert.Equal(2, changer.Refused.Count);
        Assert.All(changer.Refused, refused => Assert.Contains("named trait's component", refused));
    }

    [Fact]
    public void A_save_keeps_the_bits_and_a_load_sets_the_tags_again()
    {
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        sim.Send(0, new Change(1, How.GiveJob));
        sim.Send(0, new Change(3, How.Mark));
        sim.Step();

        Assert.Empty(SaveKit.RoundTrip(sim, Data, static loaded => loaded.Add(static setup => new Changer(setup))));
        var folder = Directory.CreateTempSubdirectory("loum-trait-components-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(sim, path);
            using var loaded = Sim.Load(
                path,
                Data,
                SaveCheck.Strict,
                static loaded => loaded.Add(static setup => new Changer(setup)),
                threads: 1
            ).Sim!; // !: a save of this build and data loads

            Assert.Equal(Busy(sim), Busy(loaded));
            Assert.Equal(Marked(sim), Marked(loaded));
            Assert.Equal(Rates(sim), Rates(loaded));
            Assert.Equal(sim.Checksum(), loaded.Checksum());
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_load_under_data_storing_a_trait_otherwise_sets_its_tags_from_its_bits()
    {
        // busy a table, then, the game asking, bits: the same save, its bits the truth either way.
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        sim.Send(0, new Change(1, How.GiveJob));
        sim.Step();
        var bits = Overridden("busy");
        Assert.Equal("bits, the game's `TraitStorage` at Storage.cs(1,1)", StorageOf(bits, "busy"));
        var folder = Directory.CreateTempSubdirectory("loum-trait-components-");
        try
        {
            var path = Path.Combine(folder.FullName, "a.sav");
            Save(sim, path);
            using var loaded = Sim.Load(
                path,
                bits,
                SaveCheck.Tolerant,
                static loaded => loaded.Add(static setup => new Changer(setup)),
                threads: 1
            ).Sim!; // !: the same save, the storage alone changed

            Assert.Equal([1L], Busy(loaded));
            Assert.Equal(Rates(sim), Rates(loaded));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public void A_trait_a_zone_changes_is_never_forced_to_a_table()
    {
        var load = GameData.Load(
            [("data.yaml", Text)],
            WithStorage("serene", Storage.Table),
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );

        var error = Assert.Single(
            load.Diagnostics.AsValueEnumerable().Where(static d => d.Severity == Severity.Error).ToArray()
        );
        Assert.Equal("Storage.cs", error.Range.File);
        Assert.Contains("traits.serene is stored as bits, a zone of `calm.value`", error.Message);
    }

    [Fact]
    public void A_query_naming_a_trait_the_data_lacks_is_refused_when_built()
    {
        using var sim = new Sim(1, TestSims.Minimal, SimStart.Empty);

        var refused = Assert.Throws<InvalidOperationException>(() => BuilderQuery.Build(sim.World));

        Assert.Contains("traits.builder, which this sim's data has no trait of", refused.Message);
    }

    [Fact]
    public void The_inspector_says_what_grants_a_trait()
    {
        using var sim = Units();
        sim.Add(static setup => new Changer(setup));
        sim.Step();
        sim.Send(0, new Change(1, How.GiveJob));
        sim.Step();

        var lines = sim.TraitsOf(sim.SpawnSystem.Find(new SimId(1)));

        Assert.Contains(lines, line => line.Text == "busy" && line.Source == "granted by Loum::Tests::Core::Job");
    }

    // The data's game, its storage of `trait` overridden as a game's `[assembly: TraitStorage<T>]` does.
    private static GameDefinition WithStorage(string trait, Storage storage) =>
        new(LoumGame.Definition.Shapes, LoumComponents.Register, typeof(LoumGame), LoumComponents.Describe)
        {
            TraitStorages = [new TraitStorageOverride(trait, storage, new SourceRange("Storage.cs", 1, 1, 1, 40))],
        };

    private static GameData Overridden(string trait)
    {
        var load = GameData.Load(
            [("data.yaml", Text)],
            WithStorage(trait, Storage.Bits),
            Path.Combine(Path.GetTempPath(), "loum-no-assets")
        );
        return load.Data!; // !: an override to bits is never an error
    }

    // The ids of the units holding busy, by the query reading its tag or its bit.
    private static long[] Busy(Sim sim)
    {
        var ids = new List<long>();
        foreach (var row in BusyQuery.Build(sim.World))
            ids.Add(row.SimId.Value);
        return ids.AsValueEnumerable().Order().ToArray();
    }

    private static long[] Marked(Sim sim)
    {
        var ids = new List<long>();
        foreach (var row in MarkedQuery.Build(sim.World))
            ids.Add(row.SimId.Value);
        return ids.AsValueEnumerable().Order().ToArray();
    }

    private static (long Id, int Rate)[] Rates(Sim sim)
    {
        var rates = new List<(long, int)>();
        foreach (var row in BuilderQuery.Build(sim.World))
            rates.Add((row.SimId.Value, row.Builder.Rate.Value));
        return rates.AsValueEnumerable().Order().ToArray();
    }

    // On the sim's thread, which an await would leave.
    private static void Save(Sim sim, string path)
    {
        using var capture = sim.Capture();
        capture.WriteAsync(path).GetAwaiter().GetResult();
    }

    internal enum How
    {
        GiveJob, // a [State] granting busy
        TakeJob,
        Rush, // a [Tag] held as bits granting busy too
        Calm,
        Mark, // a [Tag] held as bits granting nothing
        Unmark,
        AddBusy, // refused: a trait's component
        RemoveBuilder, // refused too
    }

    [ConsoleHidden, ConsoleName("change_trait")]
    internal readonly record struct Change(long Id, How How);

    // Asks the SpawnSystem what its commands say, and keeps each refusal.
    private sealed class Changer : ISystem, ICommandHandler<Change>
    {
        private readonly SpawnSystem _spawning;

        public Changer(SystemSetup setup)
        {
            _spawning = setup.SpawnSystem();
            setup.Handle(this);
        }

        public List<string> Refused { get; } = [];

        public void Handle(in Tick tick, in Command<Change> command)
        {
            var id = new SimId(command.Value.Id);
            try
            {
                switch (command.Value.How)
                {
                    case How.GiveJob:
                        _spawning.Add(id, new Job(7));
                        break;
                    case How.TakeJob:
                        _spawning.Remove<Job>(id);
                        break;
                    case How.Rush:
                        _spawning.Add<Rushed>(id);
                        break;
                    case How.Calm:
                        _spawning.Remove<Rushed>(id);
                        break;
                    case How.Mark:
                        _spawning.Add<Marked>(id);
                        break;
                    case How.Unmark:
                        _spawning.Remove<Marked>(id);
                        break;
                    case How.AddBusy:
                        _spawning.Add<Busy>(id);
                        break;
                    default:
                        _spawning.Remove<Builder>(id);
                        break;
                }
            }
            catch (InvalidOperationException refused)
            {
                Refused.Add(refused.Message);
            }
        }

        public void Run(in Tick tick) { }
    }
}

// Decision 511's components, as the bake writes them for this data.
[TraitComponent("builder", "rate")]
public readonly partial struct Builder;

[TraitComponent("busy")]
public readonly partial struct Busy;

[TraitComponent("serene")]
public readonly partial struct Serene;

/// <summary>A mason's job: holding it grants busy.</summary>
[State, Grants<Busy>]
public record struct Job(int Spot);

/// <summary>A unit hurried: held as a bit, it grants busy too.</summary>
[Tag(Storage = Storage.Bits), Grants<Busy>]
public struct Rushed;

/// <summary>A unit marked: held as a bit, granting nothing.</summary>
[Tag(Storage = Storage.Bits)]
public struct Marked;

[Read<SimId>, Read<Builder>]
internal readonly partial struct BuilderQuery;

[Read<SimId>, Write<Builder>]
internal readonly partial struct BuilderWriteQuery;

[Read<SimId>, Read<Builder>(Optional = true), With<Calm>]
internal readonly partial struct MaybeBuilderQuery;

[Read<SimId>, With<Serene>]
internal readonly partial struct SereneQuery;

[Read<SimId>, Without<Serene>, With<Calm>]
internal readonly partial struct NotSereneQuery;

[Read<SimId>, With<Busy>]
internal readonly partial struct BusyQuery;

[Read<SimId>, With<Marked>]
internal readonly partial struct MarkedQuery;

[TraitComponent("calm", "value")]
public readonly partial struct Calm;

[TraitComponent("morale", "value")]
public readonly partial struct Morale;

[Read<SimId>, Read<Morale>]
internal readonly partial struct MoraleQuery;

[Read<SimId>, Write<Morale>]
internal readonly partial struct MoraleWriteQuery;

[TraitComponent("lazy")]
public readonly partial struct Lazy;

[Read<SimId>, With<Lazy>]
internal readonly partial struct LazyQuery;

[Read<SimId>, Without<Lazy>, With<Calm>]
internal readonly partial struct NotLazyQuery;

[Read<SimId>, Read<Builder>, With<Marked>]
internal readonly partial struct MarkedBuildersQuery;

[Read<SimId>, Read<Builder>, Without<Marked>]
internal readonly partial struct UnmarkedBuildersQuery;

[Read<Loum.Values.Bounded>("$stat"), Without<Serene>]
internal readonly partial struct StatsNotSereneQuery;
