using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;
using Loum.TestSupport;

namespace Loum.Tests.Save;

/// <summary>
/// A tolerant load across a data edit or another build's save (s5a1; decisions 376, 378, 381, 388, 397, 398 and 421):
/// the test game's data saved, then loaded on an edited copy, one rule a test, what it matched in its report.
/// </summary>
public sealed partial class SaveFileTests
{
    // The test game's data edited: an edit that no longer matches its text fails here, not later.
    private static GameData Edited(params (string From, string To)[] edits)
    {
        var text = Beasts.Text;
        foreach (var (from, to) in edits)
        {
            Assert.Contains(from, text, StringComparison.Ordinal);
            text = text.Replace(from, to, StringComparison.Ordinal);
        }
        var load = GameData.Load([("beasts.yaml", text)], Loum.TestGame.LoumGame.Definition, Assets);
        Assert.True(load.Data is not null, string.Join("\n", load.Diagnostics));
        return load.Data;
    }

    // A note of the report, its count too when the note gives one (decision 424).
    private static void Noted(SimLoad load, LoadNote note) =>
        Assert.Contains(
            load.Report,
            n => (n with { Count = 0 }) == (note with { Count = 0 }) && (note.Count == 0 || n.Count == note.Count)
        );

    // A tolerant load of a file on `data`, with the game's systems, or those given.
    private SimLoad Tolerant(string name, GameData data, Action<Sim>? systems = null) =>
        Sim.Load(InFolder(name), data, SaveCheck.Tolerant, systems ?? (sim => Beasts.AddSystems(sim, data)));

    private Sim TolerantLoaded(string name, GameData data, Action<Sim>? systems = null)
    {
        var load = Tolerant(name, data, systems);
        Assert.True(
            load.Sim is not null,
            $"Refused: {load.Refusal} {load.Subject} {load.Field} {load.Saved} {load.Built}"
        );
        return load.Sim;
    }

    // A save of the test game's data, or of `data`, played that many ticks.
    private void SavedAt(int ticks, GameData? data = null, Action<Sim>? play = null)
    {
        using var sim = Beasts.New(data ?? Data);
        Steps(sim, ticks);
        play?.Invoke(sim);
        _ = Bytes(sim);
    }

    // The same file as another build would have written it: the test game's assembly at another version.
    private string FromAnotherBuild(Func<SaveHeader, SaveHeader>? edit = null) =>
        Forged(
            InFolder("a.sav"),
            "other.sav",
            h =>
                (edit ?? (static x => x))(
                    h with
                    {
                        Builds =
                        [
                            .. h
                                .Builds.AsValueEnumerable()
                                .Select(static b => b.Assembly == "Loum.TestGame" ? b with { Version = "0-older" } : b),
                        ],
                    }
                )
        );

    private static SavedLayout WithFields(SavedLayout layout, int size, params SavedField[] fields) =>
        new(layout.Name, layout.Kind, layout.Version, size, fields);

    private static SaveHeader WithComponent(SaveHeader header, string name, Func<SavedLayout, SavedLayout> edit) =>
        header with
        {
            Components = [.. header.Components.AsValueEnumerable().Select(c => c.Name == name ? edit(c) : c)],
        };

    // The zone a cub is in, in calm's gauge, from 0, -1 for none.
    private static int CalmZone(Sim sim, long cub, GameData data) =>
        sim.World.Get<GaugeZone>(Cub(sim, cub), sim.Content.GaugeOf(data.Stat(new StatKey("calm", "value")))).Index;

    private static bool HoldsTrait(Sim sim, long cub, GameData data, string trait)
    {
        var own = new ulong[sim.Content.Bits.Own.Words];
        sim.World.GetWords(Cub(sim, cub), sim.Content.Bits.Own, own);
        return TraitBits.Test(own, data.Find<TraitEntry>(trait).Index);
    }

    // Every zone change a tick publishes, as a watcher reads them.
    private sealed class Changes(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<ZoneChanged> _changes = setup.Events<ZoneChanged>();

        public List<ZoneChanged> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.AddRange(_changes.Read());
    }

    private static Changes Watching(Sim sim)
    {
        Changes? made = null;
        sim.Watch(setup => made = new Changes(setup));
        return made!; // !: Watch made it
    }

    // ---------- the same build and data: Strict's load

    [Fact]
    public void A_tolerant_load_of_the_same_build_and_data_is_a_strict_one()
    {
        using var sim = Beasts.New(Data);
        Steps(sim, 82);
        _ = Bytes(sim);

        var load = Tolerant("a.sav", Data);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Null(load.Refusal);
        Assert.Empty(load.Report);
        Assert.Equal(sim.Checksum(), loaded.Checksum());
        Assert.False(loaded.State.Read().VisitEvery); // as a strict load leaves it
        TickAlike(sim, loaded, 20);
    }

    [Fact]
    public void A_header_that_differs_from_the_same_build_and_data_is_forged_for_a_tolerant_load_too()
    {
        SavedAt(2);
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            static h =>
                WithComponent(
                    h,
                    "Loum::TestGame::Nest",
                    static n =>
                        WithFields(n, n.Size, [.. n.Fields.AsValueEnumerable().Where(static f => f.Name != "Eggs")])
                )
        );

        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data))
        );
    }

    // ---------- step 5: a stat added

    [Fact]
    public void A_stat_added_to_the_data_starts_as_a_spawn_gives_it_and_hears_its_zones_hooks_once()
    {
        SavedAt(82);
        var edited = Edited(
            ("include: [ calm, grit ]", "include: [ calm, grit, cheer ]"),
            (
                "grit: { stats:",
                "cheer: { stats: { value: { start: 50, max: 100, zones: { glum: { from: 0 }, glad: { from: 40 } } } } }\n    grit: { stats:"
            )
        );
        var cheer = edited.Stat(new StatKey("cheer", "value"));

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Null(load.Refusal);
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Name, "key traits.cheer.value"));
        var gauge = loaded.Content.GaugeOf(cheer);
        Assert.Equal(5_000, loaded.World.Get<StatValue>(Cub(loaded, 1), loaded.Content.KeyOf(cheer)).Value);
        Assert.Equal(-1, loaded.World.Get<GaugeZone>(Cub(loaded, 1), gauge).Index); // no zone yet, as a spawn's
        Assert.True(loaded.State.Read().VisitEvery); // decision 386: what `while`s hold may have changed
        Assert.NotEqual(HeaderOf("a.sav").ValuesChecksum, loaded.Checksum()); // values differ on purpose: not compared
        var changes = Watching(loaded);

        Steps(loaded, 3);

        var placed = changes.Seen.AsValueEnumerable().Where(c => c.Gauge == edited.GaugeRefOf(cheer)).ToArray();
        Assert.Equal(8, placed.Length); // each cub's once, from none
        Assert.All(placed, static c => Assert.True(c.From.IsNone));
        Assert.Equal(1, loaded.World.Get<GaugeZone>(Cub(loaded, 1), gauge).Index); // glad
    }

    [Theory]
    [InlineData(8)]
    [InlineData(0)] // the egg alone: every unit with a stat comes marked
    public void A_type_gaining_its_first_stat_across_a_load_has_it_computed_by_the_first_tick(int cubs)
    {
        // #167's review: across a data edit a load's marks aren't only a spawn's. An egg, a type with no stat, gains
        // cheer: loaded from its new prefab, marked, with nothing telling the next tick's first pass to look. The
        // rebuild computes it (decision 451 sets units aside only on the same build and data), so it decays at its
        // rate and its modifier: 20 + 20 a second, 2 points a tick.
        const string Pup = "    pup:\n";
        var old = Edited((Pup, "    egg: { is: bears, traits: {} }\n" + Pup));
        var edited = Edited(
            (
                Pup,
                "    egg: { is: bears, traits: { include: [ cheer ], modifiers: [ { stat: cheer.value.decay, flat: 20 } ] } }\n"
                    + Pup
            ),
            (
                "grit: { stats:",
                "cheer: { stats: { value: { start: 50, max: 100, decay: { amount: 20, every: 1s } } } }\n    grit: { stats:"
            )
        );
        SimId egg;
        using (var sim = cubs > 0 ? Beasts.New(old, cubs) : new Sim(1, old, SimStart.Empty, threads: 1))
        {
            if (cubs == 0)
                Beasts.AddSystems(sim, old);
            Steps(sim, 10);
            egg = SimUnits.Spawn(sim, old.Find<BeastEntry>("egg"));
            Steps(sim, 5);
            _ = Bytes(sim);
        }
        var cheer = edited.Stat(new StatKey("cheer", "value"));

        using var loaded = TolerantLoaded("a.sav", edited);
        var key = loaded.Content.KeyOf(cheer);
        Assert.Equal(5_000, loaded.World.Get<StatValue>(Cub(loaded, egg.Value), key).Value);
        loaded.Step();

        Assert.Equal(4_800, loaded.World.Get<StatValue>(Cub(loaded, egg.Value), key).Value);
        Assert.False(loaded.World.Get<StatsDirty>(Cub(loaded, egg.Value)).Value);
    }

    // ---------- step 3: zones by name

    [Fact]
    public void A_zone_inserted_leaves_a_unit_in_its_zone_with_nothing_firing()
    {
        SavedAt(20); // every cub in serene
        var edited = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Remapped, LoadItem.Zone, "traits.serene", "traits.calm.value"));
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Zone, "traits.tense", "traits.calm.value"));
        Assert.Equal(2, CalmZone(loaded, 1, edited)); // serene, moved
        var changes = Watching(loaded);

        Steps(loaded, 1);

        Assert.Empty(changes.Seen);
    }

    [Fact]
    public void A_zone_deleted_leaves_a_unit_in_no_zone_placed_by_its_value_and_hearing_its_hooks_once()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );
        SavedAt(82, before); // calm 51.3: every cub in tense

        var load = Tolerant("a.sav", Data);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Zone, "traits.tense", "traits.calm.value"));
        Assert.Equal(-1, CalmZone(loaded, 1, Data)); // treated as new
        var changes = Watching(loaded);

        Steps(loaded, 2);

        var placed = changes.Seen.AsValueEnumerable().Where(static c => c.Unit == new SimId(1)).ToArray();
        var change = Assert.Single(placed);
        Assert.True(change.From.IsNone);
        Assert.Equal(0, change.To.Index); // uneasy, by its value
    }

    // ---------- step 2: bits by name

    [Fact]
    public void A_bit_inserted_moves_every_later_bit_by_its_name()
    {
        SavedAt(82); // every cub uneasy and scarred
        var edited = Edited(("    shaggy: {}", "    aloof: {}\n    shaggy: {}"));
        Assert.NotEqual(Data.Find<TraitEntry>("scarred").Index, edited.Find<TraitEntry>("scarred").Index);

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Bit, "traits.aloof"));
        Noted(load, new LoadNote(LoadChange.Remapped, LoadItem.Bit, "traits.scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "uneasy"));
        Assert.False(HoldsTrait(loaded, 1, edited, "aloof"));
    }

    [Fact]
    public void A_bit_removed_is_dropped_and_the_others_kept_by_their_names()
    {
        SavedAt(82); // every cub uneasy, scarred and fed
        var edited = Edited(
            ("    while: [ { when: { is: clans.wolves }, grants: { include: [ fed ] } } ]", ""),
            ("    fed: {}", "")
        );

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Bit, "traits.fed"));
        Assert.True(HoldsTrait(loaded, 1, edited, "scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "uneasy"));
        Assert.False(HoldsTrait(loaded, 1, edited, "serene"));
    }

    // ---------- step 1: fields by name

    [Fact]
    public void A_field_added_starts_as_the_template_gives_it()
    {
        SavedAt(2, play: sim => sim.World.Set(Cub(sim, 1), sim.World.Get<Nest>(Cub(sim, 1)) with { Eggs = 9 }));
        // As a build whose Nest had no Eggs wrote it: the bytes where Eggs is now hold nothing it knew.
        var path = FromAnotherBuild(static h =>
            WithComponent(
                h,
                "Loum::TestGame::Nest",
                static n => WithFields(n, n.Size, [.. n.Fields.AsValueEnumerable().Where(static f => f.Name != "Eggs")])
            )
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Field, "Eggs", "Loum::TestGame::Nest"));
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Build, "Loum.TestGame"));
        var nest = loaded.World.Get<Nest>(Cub(loaded, 1));
        Assert.Equal(1, nest.Eggs); // the template's
        Assert.Equal(Data.Find<PlaceEntry>("den").AsRef, nest.Home);
    }

    [Fact]
    public void A_field_removed_is_dropped_and_the_others_kept_by_their_names()
    {
        SavedAt(2, play: sim => sim.World.Set(Cub(sim, 1), sim.World.Get<Nest>(Cub(sim, 1)) with { Eggs = 9 }));
        var header = HeaderOf("a.sav");
        var nest = Column(header, "Loum::TestGame::Nest");
        var all = AllBlocks(header);
        var rows = RawBlock(InFolder("a.sav"), nest.Blocks[0]);
        // As a build whose Nest held a Ward first wrote it: every field 8 bytes on, the row 8 longer.
        const int Wider = 32;
        var wide = new byte[rows.Length / 24 * Wider];
        for (var r = 0; r < rows.Length / 24; r++)
        {
            BitConverter.TryWriteBytes(wide.AsSpan(r * Wider), 0x5EED_5EEDL);
            rows.AsSpan(r * 24, 24).CopyTo(wide.AsSpan((r * Wider) + 8));
        }
        var path = Forged(
            InFolder("a.sav"),
            "other.sav",
            h =>
                WithComponent(
                    h,
                    "Loum::TestGame::Nest",
                    static n =>
                        WithFields(
                            n,
                            Wider,
                            [
                                new SavedField("Ward", SavedKind.I64, 0, 8),
                                .. n.Fields.AsValueEnumerable().Select(static f => f with { Offset = f.Offset + 8 }),
                            ]
                        )
                ) with
                {
                    ContentHash = h.ContentHash + 1, // other data, as an edit gives
                    Columns =
                    [
                        .. h
                            .Columns.AsValueEnumerable()
                            .Select(c =>
                                c.Component == nest.Component && c.Target == nest.Target
                                    ? c with
                                    {
                                        Blocks = [new SaveBlockEntry(0, 0, wide.Length)],
                                    }
                                    : c
                            ),
                    ],
                },
            blocks =>
            {
                blocks[Array.IndexOf(all, nest.Blocks[0])] = CompressedRows(wide);
                return blocks;
            }
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Field, "Ward", "Loum::TestGame::Nest"));
        Assert.Equal(9, loaded.World.Get<Nest>(Cub(loaded, 1)).Eggs);
        Assert.Equal(Data.Find<PlaceEntry>("den").AsRef, loaded.World.Get<Nest>(Cub(loaded, 2)).Home);
    }

    // ---------- decision 421: a meaning changed

    [Fact]
    public void A_component_whose_version_changed_is_refused_naming_both()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            WithComponent(h, "Loum::TestGame::Pace", static p => new SavedLayout(p.Name, p.Kind, 2, p.Size, p.Fields))
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        Assert.Null(load.Sim);
        Assert.Equal(SaveRefusal.ComponentChanged, load.Refusal);
        Assert.Equal(("Loum::TestGame::Pace", null, "2", "3"), (load.Subject, load.Field, load.Saved, load.Built));
    }

    [Fact]
    public void A_field_whose_kind_changed_is_refused_naming_both()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            WithComponent(
                h,
                "Loum::TestGame::Nest",
                static n =>
                    WithFields(
                        n,
                        n.Size,
                        [
                            .. n
                                .Fields.AsValueEnumerable()
                                .Select(static f => f.Name == "Eggs" ? f with { Kind = SavedKind.U32 } : f),
                        ]
                    )
            )
        );

        RefusedAndFreed(
            SaveRefusal.ComponentChanged,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data)),
            "Loum::TestGame::Nest"
        );
        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));
        Assert.Equal(("Eggs", "U32", "I32"), (load.Field, load.Saved, load.Built));
    }

    // ---------- step 4: a template removed

    [Fact]
    public void A_template_removed_from_the_data_is_refused_naming_its_key()
    {
        SavedAt(2);
        var edited = Edited(("    pup:", "    cubling:")); // a rename, before a release: one gone, one new (decision 396)

        RefusedAndFreed(SaveRefusal.TemplateRemoved, () => Tolerant("a.sav", edited), "beasts.pup");
    }

    // ---------- step 7: systems

    // A system new to the build: a stream, and nothing it reads.
    private sealed class Drawing(SystemSetup setup) : ISystem
    {
        private readonly SimRandom _random = setup.Random;

        public void Run(in Tick tick) => _ = _random.NextUInt();
    }

    [Fact]
    public void A_system_removed_is_dropped_and_one_added_gets_its_fresh_stream()
    {
        SavedAt(20);
        var path = FromAnotherBuild();
        var saved = HeaderOf("a.sav")
            .Streams.AsValueEnumerable()
            .First(static s => s.System == typeof(Nesting).FullName);

        var load = Sim.Load(
            path,
            Data,
            SaveCheck.Tolerant,
            sim =>
            {
                var den = Data.Find<PlaceEntry>("den").AsRef;
                sim.Add(setup => new Nesting(setup, den));
                sim.Add(static setup => new Drawing(setup)); // and no Hatchery
            }
        );

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.System, HatcheryName));
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Reader, "Loum::TestGame::Hatched", HatcheryName));
        var (drawing, nesting) = (typeof(Drawing).FullName!, typeof(Nesting).FullName!); // !: declared types'
        Noted(load, new LoadNote(LoadChange.New, LoadItem.System, drawing));
        var streams = loaded
            .Streams.AsValueEnumerable()
            .ToDictionary(static s => s.System, static s => s.Random.Position);
        Assert.Equal((saved.Block, saved.Word), streams[nesting]);
        Assert.Equal((0UL, 0U), streams[drawing]);
        Steps(loaded, 2);
    }

    // A system new to the build that reads what the save's systems publish.
    private sealed class Listening(SystemSetup setup) : ISystem
    {
        private readonly EventReader<Hatched> _hatches = setup.Events<Hatched>();

        public void Run(in Tick tick) => _ = _hatches.Read();
    }

    [Fact]
    public void A_stream_listed_twice_is_a_forged_header_for_a_tolerant_load_too()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h => h with { Streams = [.. h.Streams, h.Streams[0]] });

        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data))
        );
    }

    // Decision 424: a reader the save holds none of starts at its stream's end.
    [Fact]
    public void A_reader_of_a_system_new_to_the_build_starts_at_its_streams_end()
    {
        SavedAt(TickWithEvents);
        var path = FromAnotherBuild();

        var load = Sim.Load(
            path,
            Data,
            SaveCheck.Tolerant,
            static sim =>
            {
                Beasts.AddSystems(sim, Data);
                sim.Add(static setup => new Listening(setup)); // its reader in no save
            }
        );

        using var loaded = load.Sim!; // !: loads, or the next line fails
        var listening = typeof(Listening).FullName!; // !: a declared type's
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Reader, "Loum::TestGame::Hatched", listening));
        _ = Bytes(loaded, "b.sav");
        var header = HeaderOf("b.sav");
        var hatched = header
            .Events.AsValueEnumerable()
            .First(e => header.EventKinds[e.Kind].Name == "Loum::TestGame::Hatched");
        Assert.True(hatched.Rows > 0);
        var reader = header.Readers.AsValueEnumerable().First(r => r.System == listening);
        Assert.Equal(hatched.First + hatched.Rows, reader.Seen);
    }

    [Fact]
    public void A_reader_a_system_gains_starts_at_its_streams_end()
    {
        SavedAt(TickWithEvents);
        var hatchery = HatcheryName;
        // As a build whose Hatchery read with one reader wrote it: its second is new.
        var path = FromAnotherBuild(h =>
            h with
            {
                Readers =
                [
                    .. h.Readers.AsValueEnumerable().Where(r => r.System != hatchery),
                    h.Readers.AsValueEnumerable().First(r => r.System == hatchery),
                ],
            }
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.New, LoadItem.Reader, "Loum::TestGame::Hatched", hatchery));
        _ = Bytes(loaded, "b.sav");
        var header = HeaderOf("b.sav");
        var hatched = header
            .Events.AsValueEnumerable()
            .First(e => header.EventKinds[e.Kind].Name == "Loum::TestGame::Hatched");
        var seen = header
            .Readers.AsValueEnumerable()
            .Where(r => r.System == hatchery)
            .Select(static r => r.Seen)
            .ToArray();
        Assert.Equal([hatched.First + hatched.Rows, hatched.First + hatched.Rows], seen); // the saved one, and the new at the end
    }

    // ---------- step 4: what else of the build is gone

    private static readonly (string, string)[] PrideGone =
    [
        ("include: [ pride ]", "include: [ fed ]"),
        ("    pride: { stats: { value: { start: 5, max: 9 } } }", ""),
    ];

    [Fact]
    public void A_stat_removed_is_dropped_with_its_columns()
    {
        SavedAt(20); // the wolves' companion holds pride's value
        var edited = Edited(PrideGone);

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value"));
        var wolves = loaded.Content.CompanionOf(edited.Find<ClanEntry>("wolves"));
        Assert.Empty(
            loaded
                .World.TypeOf(wolves)
                .AsValueEnumerable()
                .Where(t => t.First == loaded.World.Id<StatValue>())
                .ToArray()
        );
        Steps(loaded, 2);
    }

    // Decision 424: a value naming an entity of the build gone reads as a dead reference (decision 400).
    [Fact]
    public void A_value_naming_an_entity_of_the_build_gone_loads_as_a_dead_reference()
    {
        SavedAt(
            2,
            play: sim =>
                sim.World.Set(
                    Cub(sim, 1),
                    sim.World.Get<Nest>(Cub(sim, 1)) with
                    {
                        Mate = sim.Content.KeyOf(Data.Stat(new StatKey("pride", "value"))),
                    }
                )
        );

        var load = Tolerant("a.sav", Edited(PrideGone));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        var mate = loaded.World.Get<Nest>(Cub(loaded, 1)).Mate;
        Assert.False(mate.IsNone);
        Assert.False(loaded.World.IsAlive(mate));
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value", null, 2)); // the wolves' companion, its columns, and this cub
    }

    // ---------- step 6: events

    [Fact]
    public void An_event_whose_zone_is_gone_is_dropped_and_its_readers_kept_in_step()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, serene: { from: 60 }, elated: { from: 75 } }"
            )
        );
        SavedAt(TickWithEvents, before); // every cub just entered elated

        var load = Tolerant("a.sav", Data);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Event, "Loum::Core::ZoneChanged", "traits.elated"));
        _ = Bytes(loaded, "b.sav");
        var header = HeaderOf("b.sav");
        var changes = header
            .EventKinds.AsValueEnumerable()
            .Select(static k => k.Name)
            .ToList()
            .IndexOf("Loum::Core::ZoneChanged");
        Assert.Equal(0, header.Events.AsValueEnumerable().First(e => e.Kind == changes).Rows);
        Steps(loaded, 2); // the effects pass's reader at its stream's end, as a load needs it
    }
}
