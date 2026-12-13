using Loum.Core;
using Loum.TestGame;
#if LOUM_NAMES
using Loum.Authoring;
using Loum.Ecs;
using Loum.TestSupport;
#endif

namespace Loum.Tests.Save;

/// <summary>
/// A hot reload (s5a2; decisions 396 and 422): the running sim saved to memory, a sim built from the edited data and the
/// save loaded into it as <c>Dev</c>, which takes every edit a tolerant load takes and drops a removed template's units
/// with a warning; the old sim runs on, untouched, whatever the outcome. Dev builds only.
/// </summary>
public sealed partial class SaveFileTests
{
#if LOUM_NAMES
    // A reload of `sim` on `data`, with the game's systems or those given, which must give a sim.
    private static SimLoad Reloaded(Sim sim, GameData data, Action<Sim>? systems = null)
    {
        var load = sim.Reload(data, systems ?? (s => Beasts.AddSystems(s, data)));
        Assert.True(
            load.Sim is not null,
            $"Refused: {load.Refusal} {load.Subject} {load.Field} {load.Saved} {load.Built}"
        );
        return load;
    }

    // A field of the report by its change and a word of its key: a component of words repeats a field for each stat
    // (decision 399), so a stat added or removed is a field added or removed.
    private static void NotedField(SimLoad load, LoadChange change, string word) =>
        Assert.Contains(
            load.Report,
            n => n.Item == LoadItem.Field && n.Change == change && n.Key.Contains(word, StringComparison.Ordinal)
        );

    [Fact]
    public void A_reload_on_the_same_data_is_a_strict_load_and_leaves_the_old_sim_running()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82);
        var checksum = sim.Checksum();

        var load = Reloaded(sim, Data);

        using var loaded = load.Sim!; // !: Reloaded checked
        Assert.Empty(load.Report);
        Assert.Equal(checksum, loaded.Checksum());
        Assert.Equal(82, loaded.Tick);
        Assert.Equal(checksum, sim.Checksum()); // untouched
        TickAlike(sim, loaded, 20);
    }

    [Fact]
    public void A_reload_whose_systems_throw_leaves_the_old_sim_as_it_was()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        var checksum = sim.Checksum();

        var error = Assert.Throws<InvalidOperationException>(() =>
            sim.Reload(Data, static _ => throw new InvalidOperationException("the game's systems failed"))
        );

        Assert.Equal("the game's systems failed", error.Message);
        Assert.Equal(checksum, sim.Checksum());
        Steps(sim, 2);
    }

    // ---------- step 11's edits, across a reload

    [Fact]
    public void A_reload_across_a_stat_added_gives_it_as_a_spawn_does_with_its_fields_new()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82);
        var edited = Edited(
            ("include: [ calm, grit ]", "include: [ calm, grit, cheer ]"),
            (
                "grit: { stats:",
                "cheer: { stats: { value: { start: 50, max: 100, zones: { glum: { from: 0 }, glad: { from: 40 } } } } }\n    grit: { stats:"
            )
        );
        var cheer = edited.Stat(new StatKey("cheer", "value"));

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Name, "key traits.cheer.value"));
        NotedField(load, LoadChange.New, "cheer"); // the companions' sums, a field per stat (decision 399)
        Assert.Equal(5_000, loaded.World.Get<StatValue>(Cub(loaded, 1), loaded.Content.KeyOf(cheer)).Value);
        Assert.True(loaded.State.Read().VisitEvery);
        var changes = Watching(loaded);

        Steps(loaded, 3);

        var placed = changes.Seen.AsValueEnumerable().Where(c => c.Gauge == edited.GaugeRefOf(cheer)).ToArray();
        Assert.Equal(8, placed.Length); // each cub's once, from none
        Assert.Equal(1, loaded.World.Get<GaugeZone>(Cub(loaded, 1), loaded.Content.GaugeOf(cheer)).Index); // glad
    }

    [Fact]
    public void A_reload_across_a_stat_removed_drops_its_fields_and_columns()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20); // the wolves' companion holds pride's value
        var edited = Edited(PrideGone);

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value"));
        NotedField(load, LoadChange.Dropped, "pride");
        var wolves = loaded.Content.CompanionOf(edited.Find<ClanEntry>("wolves"));
        Assert.DoesNotContain(loaded.World.TypeOf(wolves), t => t.First == loaded.World.Id<StatValue>());
        Steps(loaded, 2);
    }

    [Fact]
    public void A_reload_across_a_zone_inserted_leaves_a_unit_in_its_zone()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20); // every cub in serene
        var edited = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Remapped, LoadItem.Zone, "traits.serene", "traits.calm.value"));
        Assert.Equal(2, CalmZone(loaded, 1, edited)); // serene, moved
        var changes = Watching(loaded);

        Steps(loaded, 1);

        Assert.Empty(changes.Seen);
    }

    [Fact]
    public void A_reload_across_a_zone_deleted_places_a_unit_again_by_its_value()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );
        using var sim = Beasts.New(before);
        Steps(sim, 82); // calm 51.3: every cub in tense

        var load = Reloaded(sim, Data);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Zone, "traits.tense", "traits.calm.value"));
        Assert.Equal(-1, CalmZone(loaded, 1, Data));
        var changes = Watching(loaded);

        Steps(loaded, 2);

        var change = Assert.Single(
            changes.Seen.AsValueEnumerable().Where(static c => c.Unit == new SimId(1)).ToArray()
        );
        Assert.Equal(0, change.To.Index); // uneasy, by its value
    }

    [Fact]
    public void A_reload_across_a_bit_inserted_moves_every_later_bit_by_its_name()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82); // every cub uneasy and scarred
        var edited = Edited(("    shaggy: {}", "    aloof: {}\n    shaggy: {}"));

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Remapped, LoadItem.Bit, "traits.scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "uneasy"));
        Assert.False(HoldsTrait(loaded, 1, edited, "aloof"));
    }

    [Fact]
    public void A_reload_across_a_bit_removed_drops_it_and_keeps_the_others()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82); // every cub uneasy, scarred and fed
        var edited = Edited(
            ("    while: [ { when: { is: clans.wolves }, grants: { include: [ fed ] } } ]", ""),
            ("    fed: {}", "")
        );

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Bit, "traits.fed"));
        Assert.True(HoldsTrait(loaded, 1, edited, "scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "uneasy"));
    }

    [Fact]
    public void A_reload_across_a_system_removed_and_one_added_keeps_the_streams_matched()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        var nesting = typeof(Nesting).FullName!; // !: a declared type's
        var saved = sim.Streams.AsValueEnumerable().First(s => s.System == nesting).Random.Position;
        var edited = Edited(("    shaggy: {}", "    aloof: {}\n    shaggy: {}")); // on the same data a reload is strict

        var load = Reloaded(
            sim,
            edited,
            s =>
            {
                s.Add(setup => new Nesting(setup, edited.Find<PlaceEntry>("den").AsRef));
                s.Add(static setup => new Drawing(setup)); // and no Hatchery
            }
        );

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.System, HatcheryName));
        Noted(load, new LoadNote(LoadChange.New, LoadItem.System, typeof(Drawing).FullName!)); // !: as above
        var streams = loaded
            .Streams.AsValueEnumerable()
            .ToDictionary(static s => s.System, static s => s.Random.Position);
        Assert.Equal(saved, streams[nesting]);
        Assert.Equal((0UL, 0U), streams[typeof(Drawing).FullName!]); // !: as above
        Steps(loaded, 2);
    }

    [Fact]
    public void A_reload_across_an_event_whose_zone_is_gone_drops_the_event()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, serene: { from: 60 }, elated: { from: 75 } }"
            )
        );
        using var sim = Beasts.New(before);
        Steps(sim, TickWithEvents); // every cub just entered elated

        var load = Reloaded(sim, Data);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Event, "Loum::Core::ZoneChanged", "traits.elated"));
        _ = Bytes(loaded, "b.sav");
        var header = HeaderOf("b.sav");
        var changes = KindPlace(header, "Loum::Core::ZoneChanged");
        Assert.Equal(0, header.Events.AsValueEnumerable().First(e => e.Kind == changes).Rows);
        Steps(loaded, 2);
    }

    // ---------- decision 396: a template gone

    // Cubs and pups, the pups' clan's companion holding nothing a cub's doesn't.
    private static Sim CubsAndPups(GameData data, int pups)
    {
        var sim = new Sim(1, data, Beasts.Start(data).Spawn(data.Find<BeastEntry>("pup"), pups), threads: 1);
        Beasts.AddSystems(sim, data);
        return sim;
    }

    private static long UnitCount(Sim sim)
    {
        var count = 0L;
        using var query = sim.World.Query().With<SimId>(Access.Read).Build();
        foreach (var chunk in query)
            count += chunk.Count;
        return count;
    }

    [Fact]
    public void A_reload_removes_the_units_of_a_template_gone_and_warns_how_many()
    {
        using var sim = CubsAndPups(Data, 3);
        Steps(sim, 20);
        var edited = Edited(("    pup:", "    cubling:")); // a rename, before a release: one gone, one new (decision 396)

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Template, "beasts.pup", null, 3));
        Assert.DoesNotContain(
            load.Report,
            static n => n.Item == LoadItem.Name && n.Key.Contains("pup", StringComparison.Ordinal)
        );
        Assert.Equal(8, UnitCount(loaded)); // the cubs
        Assert.Equal(11, UnitCount(sim)); // the old sim, untouched
        Assert.Equal(sim.State.Read().NextSimId, loaded.State.Read().NextSimId); // past the pups' ids still
        Steps(loaded, 3);
        Assert.Empty(SaveKit.RoundTrip(loaded, edited, s => Beasts.AddSystems(s, edited)));
    }

    [Fact]
    public void A_reload_that_removes_a_templates_units_finds_none_by_their_ids_and_each_unit_kept_by_its()
    {
        using var sim = CubsAndPups(Data, 3);
        Steps(sim, 20);
        var edited = Edited(("    pup:", "    cubling:"));

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        for (var id = 1L; id <= 8; id++)
            Assert.Equal(Cub(loaded, id), loaded.SpawnSystem.Find(new SimId(id))); // the cubs, the loaded world's
        for (var id = 9L; id <= 11; id++)
        {
            Assert.True(loaded.SpawnSystem.Find(new SimId(id)).IsNone, $"the pup {id} found an entity");
            Assert.True(loaded.SpawnSystem.SlotOf(new SimId(id)).IsNone, $"the pup {id}'s slot holds one");
        }
    }

    [Fact]
    public void A_value_naming_a_unit_a_reload_removed_reads_as_a_dead_reference()
    {
        using var sim = CubsAndPups(Data, 2);
        Steps(sim, 2);
        var pup = Cub(sim, 9); // the first pup, spawned after the 8 cubs
        sim.World.Set(Cub(sim, 1), sim.World.Get<Nest>(Cub(sim, 1)) with { Mate = pup });
        sim.World.Set(pup, new Grudge { Against = Cub(sim, 2) }); // a sparse value a pup holds, gone with it
        var edited = Edited(("    pup:", "    cubling:"));

        var load = Reloaded(sim, edited);

        using var loaded = load.Sim!; // !: Reloaded checked
        var mate = loaded.World.Get<Nest>(Cub(loaded, 1)).Mate;
        Assert.False(mate.IsNone);
        Assert.False(loaded.World.IsAlive(mate));
        var holders = loaded.World.SparseHolders(loaded.World.Id<Grudge>(), Entity.None, 8).Holders;
        Assert.Empty(holders.AsValueEnumerable().ToArray());
        Steps(loaded, 2); // the nest cold: a widowed cub lays nothing
    }

    [Fact]
    public void A_dev_load_of_a_file_drops_a_templates_units_where_a_tolerant_one_refuses()
    {
        using (var sim = CubsAndPups(Data, 3))
        {
            Steps(sim, 2);
            _ = Bytes(sim);
        }
        var edited = Edited(("    pup:", "    cubling:"));

        var tolerant = Tolerant("a.sav", edited);
        var dev = Sim.Load(InFolder("a.sav"), edited, SaveCheck.Dev, sim => Beasts.AddSystems(sim, edited));

        Assert.Equal((SaveRefusal.TemplateRemoved, "beasts.pup"), (tolerant.Refusal, tolerant.Subject));
        using var loaded = dev.Sim!; // !: loads, or the next line fails
        Assert.Null(dev.Refusal);
        Noted(dev, new LoadNote(LoadChange.Dropped, LoadItem.Template, "beasts.pup", null, 3));
        Assert.Equal(8, UnitCount(loaded));
    }

    [Fact]
    public void A_dev_load_on_the_same_build_and_data_is_a_strict_one()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 20);
        _ = Bytes(sim);

        var load = Sim.Load(InFolder("a.sav"), Data, SaveCheck.Dev, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Empty(load.Report);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }
#endif

    [Fact]
    public void Dev_is_a_dev_builds_check_and_a_release_build_has_none()
    {
        var names = Enum.GetNames<SaveCheck>();
#if LOUM_NAMES
        Assert.Contains("Dev", names);
#else
        Assert.DoesNotContain("Dev", names);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sim.Load(InFolder("none.sav"), Data, (SaveCheck)3, static sim => Beasts.AddSystems(sim, Data)) // Dev's value: Strict is 1
        );
#endif
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            Sim.Load(InFolder("none.sav"), Data, (SaveCheck)4, static sim => Beasts.AddSystems(sim, Data))
        );
    }
}
