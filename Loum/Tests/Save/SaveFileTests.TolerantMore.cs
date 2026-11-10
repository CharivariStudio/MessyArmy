using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Loum.TestGame;

namespace Loum.Tests.Save;

/// <summary>
/// More of a tolerant load (s5a1's review): what's gone held by the build's own entities, what a forged header says
/// twice, and each remapping a test pins.
/// </summary>
public sealed partial class SaveFileTests
{
    private static Entity PrideKey(Sim sim) => sim.Content.KeyOf(Data.Stat(new StatKey("pride", "value")));

    private static int KindPlace(SaveHeader header, string name) =>
        header.EventKinds.AsValueEnumerable().Select(static k => k.Name).ToList().IndexOf(name);

    // Every effect a watcher sees fire.
    private sealed class Applied(WatchSetup setup) : IWatcher
    {
        private readonly WatchReader<EffectApplied> _applied = setup.Events<EffectApplied>();

        public List<EffectApplied> Seen { get; } = [];

        public void Watch(in Tick tick) => Seen.AddRange(_applied.Read());
    }

    // ---------- what an entity of the build gone held

    [Fact]
    public void A_named_row_of_an_entity_of_the_build_gone_is_dropped_with_what_it_held()
    {
        SavedPrideAndWaryHoldingOdds();
        var edited = Edited(PrideGone);

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Name, "key traits.pride.value"));
        var wary = loaded.Content.KeyOf(edited.Stat(new StatKey("wary", "value")));
        Assert.Equal(4, loaded.World.Get<Odds>(wary).Count); // the file's second row, after the hole the first left
        Steps(loaded, 2);
    }

    [Fact]
    public void A_gone_entity_of_the_build_in_a_group_of_templates_is_a_forged_header()
    {
        // Pride's key alone in its group: no other row of it for the group's kind to be checked against.
        SavedAt(20, play: static sim => sim.World.Set(PrideKey(sim), new Odds { Count = 3 }));
        var path = Forged(
            InFolder("a.sav"),
            "forged.sav",
            h => WithGroup(h, KeysGroup(h), static g => g with { Kind = SaveGroupKind.Companion })
        );

        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () =>
                Sim.Load(
                    path,
                    Edited(PrideGone),
                    SaveCheck.Tolerant,
                    static sim => Beasts.AddSystems(sim, Edited(PrideGone))
                )
        );
    }

    // Pride's and wary's keys holding Odds, one group of two named rows: pride's first by name, then wary's.
    private void SavedPrideAndWaryHoldingOdds()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                sim.World.Set(PrideKey(sim), new Odds { Count = 3 });
                sim.World.Set(sim.Content.KeyOf(Data.Stat(new StatKey("wary", "value"))), new Odds { Count = 4 });
            }
        );
        var header = HeaderOf("a.sav");
        var group = header.Groups[KeysGroup(header)];
        Assert.Equal(
            ["key traits.pride.value", "key traits.wary.value"],
            group.RowCells.AsValueEnumerable().Select(c => CellName(header, c)).ToArray()
        );
    }

    // The group whose named rows are pride's key and another.
    private static int KeysGroup(SaveHeader header) =>
        ValueEnumerable
            .Range(0, header.Groups.Count)
            .First(g =>
                header.Groups[g].RowCells.AsValueEnumerable().Any(c => CellName(header, c) == "key traits.pride.value")
            );

    [Fact]
    public void A_sparse_value_held_by_an_entity_of_the_build_gone_is_dropped()
    {
        SavedAt(
            20,
            play: static sim =>
            {
                sim.World.Set(PrideKey(sim), new Scent { Strength = 2 });
                sim.World.Set(Cub(sim, 3), new Scent { Strength = 5 });
            }
        );

        var load = Tolerant("a.sav", Edited(PrideGone));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Equal(5, loaded.World.Get<Scent>(Cub(loaded, 3)).Strength); // the others, kept
        var holders = loaded.World.SparseHolders(loaded.World.Id<Scent>(), Entity.None, sizeof(int)).Holders;
        Assert.Single(holders.AsValueEnumerable().ToArray()); // cub 3's alone
    }

    // ---------- a zone a save couldn't name

    [Fact]
    public void A_zone_held_with_no_gauge_of_its_own_and_on_no_gauge_is_refused_by_a_capture()
    {
        using var unpaired = Beasts.New(Data);
        unpaired.World.Set(Cub(unpaired, 1), TemplateAverage.Empty);
        using var paired = Beasts.New(Data);
        paired.World.Set(
            Cub(paired, 1),
            paired.Content.CompanionOf(Data.Find<ClanEntry>("wolves")),
            TemplateAverage.Empty
        );

        Assert.Contains(
            "with no pair",
            Assert.Throws<InvalidOperationException>(unpaired.Capture).Message,
            StringComparison.Ordinal
        );
        Assert.Contains(
            "isn't a gauge",
            Assert.Throws<InvalidOperationException>(paired.Capture).Message,
            StringComparison.Ordinal
        );
    }

    // ---------- decision 419: what a converted event takes

    [Fact]
    public void A_converted_event_kind_is_counted_at_this_builds_row_by_the_room_check()
    {
        SavedAt(TickWithEvents);
        var header = HeaderOf("a.sav");
        var place = KindPlace(header, "Loum::TestGame::Hatched");
        var entry = header.Events.AsValueEnumerable().First(e => e.Kind == place);
        Assert.True(entry.Rows > 0);
        var all = AllBlocks(header);
        var plain = FromAnotherBuild();
        LoadedAndCounted(plain);
        var counted = SaveLoader.LastNeeded;
        // The same rows said in a byte each, every field of this build's new to it: held at 24 bytes each all the same.
        var narrow = new byte[entry.Rows];
        var path = Forged(
            InFolder("a.sav"),
            "narrow.sav",
            h =>
                h with
                {
                    Builds = HeaderOf("other.sav").Builds,
                    EventKinds =
                    [
                        .. h
                            .EventKinds.AsValueEnumerable()
                            .Select(k =>
                                k.Name == "Loum::TestGame::Hatched"
                                    ? new SavedLayout(k.Name, null, k.Version, 1, [])
                                    : k
                            ),
                    ],
                    Events =
                    [
                        .. h
                            .Events.AsValueEnumerable()
                            .Select(e =>
                                e.Kind == place ? e with { Blocks = [new SaveBlockEntry(0, 0, narrow.Length)] } : e
                            ),
                    ],
                },
            blocks =>
            {
                var at = Array.IndexOf(all, entry.Blocks[0]);
                return
                [
                    .. blocks.AsValueEnumerable().Take(at),
                    CompressedRows(narrow),
                    .. blocks.AsValueEnumerable().Skip(at + entry.Blocks.Count),
                ];
            }
        );

        LoadedAndCounted(path);

        Assert.Equal(counted, SaveLoader.LastNeeded);
    }

    // Loaded tolerant, then freed: what it counted is SaveLoader.LastNeeded.
    private static void LoadedAndCounted(string path)
    {
        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));
        using var loaded = load.Sim;
        Assert.True(loaded is not null, $"Refused: {load.Refusal}");
    }

    // ---------- what a forged header says twice

    [Fact]
    public void A_gauge_listed_twice_is_a_forged_header_for_a_tolerant_load()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h => h with { Gauges = [.. h.Gauges, h.Gauges[0]] });

        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data))
        );
    }

    [Fact]
    public void A_reader_one_more_than_its_system_has_now_is_dropped_by_a_tolerant_load_and_refused_by_a_strict_one()
    {
        SavedAt(2);
        var nesting = typeof(Nesting).FullName!; // !: a declared type's
        static SaveHeader OneMore(SaveHeader h, string system) =>
            h with
            {
                Readers = [.. h.Readers, h.Readers.AsValueEnumerable().First(r => r.System == system)],
            };
        var path = FromAnotherBuild(h => OneMore(h, nesting));
        var strict = Forged(InFolder("a.sav"), "strict.sav", h => OneMore(h, nesting));

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        Assert.True(load.Sim is not null, $"Refused: {load.Refusal}");
        using var loaded = load.Sim;
        Noted(load, new LoadNote(LoadChange.Dropped, LoadItem.Reader, "Loum::Core::ZoneChanged", nesting));
        RefusedAndFreed(SaveRefusal.UnmatchedSystem, () => LoadOf(strict), nesting);
    }

    [Fact]
    public void A_bit_list_longer_than_its_words_is_a_forged_header_for_a_tolerant_load()
    {
        SavedAt(2);
        var path = FromAnotherBuild(static h =>
            WithComponent(
                h,
                "Loum::Traits",
                static t =>
                    WithFields(
                        t,
                        t.Size,
                        [
                            .. t
                                .Fields.AsValueEnumerable()
                                .Select(static f =>
                                    f with
                                    {
                                        Bits =
                                        [
                                            .. f.Bits!, // !: a field of bits
                                            .. ValueEnumerable
                                                .Range(0, (f.Width * 8) + 1 - f.Bits!.Count)
                                                .Select(static i => SavedText.Of($"forged {i}")),
                                        ],
                                    }
                                ),
                        ]
                    )
            )
        );

        RefusedAndFreed(
            SaveRefusal.HeaderCorrupt,
            () => Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data))
        );
    }

    // ---------- remappings

    [Fact]
    public void An_effect_moved_is_remapped_by_its_identity()
    {
        SavedAt(TickWithEvents); // every cub's serene effects just applied
        const string Moved = "Effect=clans.on_enter_traits.serene add traits.grit.value flat";
        Assert.Contains(Moved, Dump(InFolder("a.sav")), StringComparison.Ordinal);
        var edited = Edited(
            (
                "- add: { stat: grit.value, flat: 1 }",
                "- add: { stat: calm.value, amount: 1 }\n          - add: { stat: grit.value, flat: 1 }"
            )
        );

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(
            load,
            new LoadNote(LoadChange.New, LoadItem.Effect, "beasts.cub.on_enter_traits.uneasy add traits.calm.value")
        );
        Noted(
            load,
            new LoadNote(
                LoadChange.Remapped,
                LoadItem.Effect,
                "clans.on_enter_traits.serene add traits.grit.value flat"
            )
        );
        _ = Bytes(loaded, "b.sav");
        Assert.Contains(Moved, Dump(InFolder("b.sav")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_a_ref_names_moved_is_remapped_by_its_name()
    {
        SavedAt(2);
        var edited = Edited(("places: { types: { den:", "places: { types: { bay: { size: 1 }, den:"));
        Assert.NotEqual(Data.Find<PlaceEntry>("den").Index, edited.Find<PlaceEntry>("den").Index);

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Noted(load, new LoadNote(LoadChange.Remapped, LoadItem.Key, "places.den", "Loum.TestGame.PlaceEntry"));
        Assert.Equal(edited.Find<PlaceEntry>("den").AsRef, loaded.World.Get<Nest>(Cub(loaded, 1)).Home);
    }

    [Fact]
    public void A_component_tag_relationship_and_event_kind_the_build_lacks_are_dropped_and_those_the_file_lacks_new()
    {
        SavedAt(2);
        var original = HeaderOf("a.sav");
        var couples = original
            .Components.AsValueEnumerable()
            .Select(static c => c.Name)
            .ToList()
            .IndexOf("Loum::TestGame::Couples");
        Assert.DoesNotContain(original.Columns, c => c.Component == couples); // no unit holds it
        var asleep = original.Tags.AsValueEnumerable().ToList().IndexOf("Loum::TestGame::Asleep");
        Assert.DoesNotContain(original.Groups, g => g.Tags.AsValueEnumerable().Contains(asleep)); // nor Asleep
        var hatched = KindPlace(original, "Loum::TestGame::Hatched");
        var path = FromAnotherBuild(h =>
            h with
            {
                // What another build had and this one hasn't.
                Components =
                [
                    .. h
                        .Components.AsValueEnumerable()
                        .Select(c =>
                            c.Name == "Loum::TestGame::Couples"
                                ? new SavedLayout("Loum::TestGame::Gone", c.Kind, c.Version, c.Size, c.Fields)
                                : c
                        ),
                ],
                Tags =
                [
                    .. h
                        .Tags.AsValueEnumerable()
                        .Select(static t => t == "Loum::TestGame::Asleep" ? "Loum::TestGame::Slept" : t),
                ],
                Relationships =
                [
                    .. h.Relationships.AsValueEnumerable().Select(static r => r == "Loum::Type" ? "Loum::Typed" : r),
                ],
                EventKinds =
                [
                    .. h
                        .EventKinds.AsValueEnumerable()
                        .Select(k =>
                            k.Name == "Loum::TestGame::Hatched"
                                ? new SavedLayout("Loum::TestGame::Laid", null, k.Version, k.Size, k.Fields)
                                : k
                        ),
                ],
                // The readers of the kind it lacks start at an empty stream, as a new sim's.
                Readers =
                [
                    .. h
                        .Readers.AsValueEnumerable()
                        .Select(static r => r.Kind == "Loum::TestGame::Hatched" ? r with { Seen = 0 } : r),
                ],
            }
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.True(hatched >= 0);
        LoadNote[] expected =
        [
            new(LoadChange.Dropped, LoadItem.Component, "Loum::TestGame::Gone"),
            new(LoadChange.New, LoadItem.Component, "Loum::TestGame::Couples"),
            new(LoadChange.Dropped, LoadItem.Component, "Loum::TestGame::Slept"),
            new(LoadChange.New, LoadItem.Component, "Loum::TestGame::Asleep"),
            new(LoadChange.Dropped, LoadItem.Component, "Loum::Typed"),
            new(LoadChange.New, LoadItem.Component, "Loum::Type"),
            new(LoadChange.Dropped, LoadItem.EventKind, "Loum::TestGame::Laid"),
            new(LoadChange.New, LoadItem.EventKind, "Loum::TestGame::Hatched"),
        ];
        Assert.All(expected, note => Noted(load, note));
        Steps(loaded, 2);
    }

    [Fact]
    public void Events_dropped_among_kept_ones_move_each_reader_and_the_last_ticks_end_back_by_those_before_them()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, serene: { from: 60 }, elated: { from: 75 } }"
            )
        );
        var calm = before.Stat(new StatKey("calm", "value"));
        void Calm(Sim sim, long cub, int value) =>
            sim.World.Set(Cub(sim, cub), sim.Content.KeyOf(calm), new StatValue { Value = value });
        using (var sim = Beasts.New(before))
        {
            Calm(sim, 2, 6_500); // placed in serene, the others in elated
            Steps(sim, 5);
            Calm(sim, 1, 7_310); // tick 6: elated to serene, dropped
            Calm(sim, 2, 5_810); // tick 6: serene to uneasy, kept
            Steps(sim, 1);
            Calm(sim, 2, 6_100); // tick 7: uneasy to serene, kept
            Calm(sim, 3, 7_310); // tick 7: elated to serene, dropped
            Steps(sim, 1);
            _ = Bytes(sim);
        }
        var nesting = typeof(Nesting).FullName!; // !: a declared type's
        var saved = HeaderOf("a.sav");
        var place = KindPlace(saved, "Loum::Core::ZoneChanged");
        var entry = saved.Events.AsValueEnumerable().First(e => e.Kind == place);
        Assert.Equal((4L, 2L), (entry.Rows, entry.ThisTick)); // tick 6's two, then tick 7's
        // Nesting as if it had read tick 6's first change only, between a dropped one and a kept one.
        var path = Forged(
            InFolder("a.sav"),
            "mid.sav",
            h =>
                h with
                {
                    Readers =
                    [
                        .. h
                            .Readers.AsValueEnumerable()
                            .Select(r =>
                                r.System == nesting && r.Kind == "Loum::Core::ZoneChanged"
                                    ? r with
                                    {
                                        Seen = entry.First + 1,
                                    }
                                    : r
                            ),
                    ],
                }
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        _ = Bytes(loaded, "b.sav");
        var again = HeaderOf("b.sav");
        var kept = again.Events.AsValueEnumerable().First(e => e.Kind == KindPlace(again, "Loum::Core::ZoneChanged"));
        Assert.Equal((entry.First, 2L, 1L), (kept.First, kept.Rows, kept.ThisTick));
        var reader = again
            .Readers.AsValueEnumerable()
            .First(r => r.System == nesting && r.Kind == "Loum::Core::ZoneChanged");
        Assert.Equal(entry.First, reader.Seen); // the one it had read, dropped
        var effects = again
            .Readers.AsValueEnumerable()
            .First(static r => r.Kind == "Loum::Core::ZoneChanged" && r.System != typeof(Nesting).FullName);
        Assert.Equal(kept.First + kept.Rows, effects.Seen); // the effects pass's, at its stream's end
    }

    [Fact]
    public void A_sparse_value_and_a_prefabs_shared_value_are_read_field_by_field()
    {
        SavedAt(
            2,
            play: sim =>
            {
                sim.World.Set(Cub(sim, 3), new Scent { Strength = 5 });
                sim.World.SetShared(sim.Content.PrefabOf(Data.Find<ClanEntry>("wolves")), new Banner { Color = 9 });
            }
        );
        // As a build whose Scent and Banner had none of the fields these have wrote it.
        static SavedLayout Hollow(SavedLayout layout) =>
            WithFields(layout, layout.Size, [new SavedField("Old", SavedKind.I32, 0, 4)]);
        var path = FromAnotherBuild(static h =>
            WithComponent(WithComponent(h, "Loum::TestGame::Scent", Hollow), "Loum::TestGame::Banner", Hollow)
        );

        var load = Sim.Load(path, Data, SaveCheck.Tolerant, static sim => Beasts.AddSystems(sim, Data));

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Equal(0, loaded.World.Get<Scent>(Cub(loaded, 3)).Strength); // a sparse value's new field: 0
        Assert.Equal(7, loaded.World.Get<Banner>(loaded.Content.PrefabOf(Data.Find<ClanEntry>("wolves"))).Color); // the build's
    }

    [Fact]
    public void Bits_move_across_a_word_by_their_names()
    {
        SavedAt(82); // every cub uneasy and scarred, in the traits' first word
        var many = string.Join(
            "\n",
            ValueEnumerable
                .Range(0, 64)
                .Select(static i =>
                    string.Create(System.Globalization.CultureInfo.InvariantCulture, $"    aa_{i:D2}: {{}}")
                )
                .ToArray()
        );
        var edited = Edited(("    shaggy: {}", many + "\n    shaggy: {}"));
        Assert.True(edited.Find<TraitEntry>("scarred").Index >= 64); // in the second word now

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.True(HoldsTrait(loaded, 1, edited, "scarred"));
        Assert.True(HoldsTrait(loaded, 1, edited, "uneasy"));
        Assert.False(HoldsTrait(loaded, 1, edited, "aa_00"));
    }

    [Fact]
    public void Bits_moved_are_what_the_edited_data_would_have_given_every_unit_and_companion()
    {
        SavedAt(82);
        var edited = Edited(("    shaggy: {}", "    aloof: {}\n    shaggy: {}"));
        using var fresh = Beasts.New(edited);
        Steps(fresh, 82);

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        var bits = loaded.Content.Bits;
        var companions = loaded.Content.Companions;
        foreach (var id in (long[])[1, 2, 8])
        {
            foreach (var words in (WordsComponent[])[bits.Own, bits.Effects, bits.Seen, bits.Holds])
                Assert.Equal(WordsOf(fresh, Cub(fresh, id), words), WordsOf(loaded, Cub(loaded, id), words));
        }
        foreach (var companion in (string[])["wolves", "bears"])
        {
            var here = loaded.Content.CompanionOf(edited.Find<ClanEntry>(companion));
            var there = fresh.Content.CompanionOf(edited.Find<ClanEntry>(companion));
            WordsComponent[] held = [companions.Live, companions.Holds, companions.View, companions.Passed];
            foreach (var words in held)
                Assert.Equal(WordsOf(fresh, there, words), WordsOf(loaded, here, words));
        }
    }

    private static ulong[] WordsOf(Sim sim, Entity entity, WordsComponent words)
    {
        if (!sim.World.HasWords(entity, words))
            return [];
        var held = new ulong[words.Words];
        sim.World.GetWords(entity, words, held);
        return held;
    }

    [Fact]
    public void A_zone_deleted_fires_the_enter_hooks_of_the_zone_a_unit_is_placed_in_once()
    {
        var before = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );
        SavedAt(82, before); // every cub in tense

        using var loaded = TolerantLoaded("a.sav", Data);
        Applied? applied = null;
        loaded.Watch(setup => applied = new Applied(setup));

        Steps(loaded, 3);

        // The cub's own five lines on entering uneasy, each once, and nothing else of the cub's.
        var fired = applied!.Seen.AsValueEnumerable().Where(static e => e.Unit == new SimId(1)).ToArray(); // !: Watch made it
        Assert.Equal(5, fired.Length);
        Assert.Equal(5, fired.AsValueEnumerable().Select(static e => e.Effect).Distinct().Count());
    }

    [Fact]
    public void A_report_is_each_note_once_in_the_order_met()
    {
        SavedAt(20);
        var edited = Edited(
            (
                "zones: { uneasy: { from: 0 }, serene: { from: 60 } }",
                "zones: { uneasy: { from: 0 }, tense: { from: 30 }, serene: { from: 60 } }"
            )
        );

        var load = Tolerant("a.sav", edited);

        using var loaded = load.Sim!; // !: loads, or the next line fails
        Assert.Equal(ExpectedReport, load.Report);
    }

    // A zone inserted in calm's gauge: the zone and its trait new, every name after it at another place, the bits of
    // traits, thresholds and lines after it moved, and a template's own bits after the traits, each once, in the order
    // the load meets them: positions, then the components' fields in the header's order.
    private static readonly LoadNote[] ExpectedReport =
    [
        new(LoadChange.Remapped, LoadItem.Zone, "traits.serene", "traits.calm.value"),
        new(LoadChange.New, LoadItem.Zone, "traits.tense", "traits.calm.value"),
        new(LoadChange.Remapped, LoadItem.Key, "traits.uneasy", "Loum.Authoring.TraitEntry"),
        new(LoadChange.Remapped, LoadItem.Key, "traits.wary", "Loum.Authoring.TraitEntry"),
        new(LoadChange.New, LoadItem.Key, "traits.tense", "Loum.Authoring.TraitEntry"),
        new(LoadChange.Remapped, LoadItem.Bit, "traits.uneasy"),
        new(LoadChange.Remapped, LoadItem.Bit, "traits.wary"),
        new(LoadChange.Remapped, LoadItem.Bit, "threshold traits.calm.value at_least 5000 margin 0"),
        new(LoadChange.Remapped, LoadItem.Bit, "threshold traits.calm.value at_least 5000 margin 500"),
        new(LoadChange.Remapped, LoadItem.Bit, "threshold traits.calm.value below 5000 margin 0"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts.cub.on_enter_traits.uneasy add traits.grit.value flat#1"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts.cub.on_enter_traits.uneasy add traits.grit.value percent"),
        new(LoadChange.Remapped, LoadItem.Bit, "clans.on_enter_traits.serene add traits.grit.value flat"),
        new(LoadChange.New, LoadItem.Bit, "traits.tense"),
        new(LoadChange.Remapped, LoadItem.Bit, "evaluated"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts.cub"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts.pup"),
        new(LoadChange.Remapped, LoadItem.Bit, "clans.bears"),
        new(LoadChange.Remapped, LoadItem.Bit, "clans.wolves"),
        new(LoadChange.Remapped, LoadItem.Bit, "places.cave"),
        new(LoadChange.Remapped, LoadItem.Bit, "places.den"),
        new(LoadChange.Remapped, LoadItem.Bit, "beasts"),
        new(LoadChange.Remapped, LoadItem.Bit, "clans"),
        new(LoadChange.Remapped, LoadItem.Bit, "places"),
    ];

    // ---------- #97's case, reversed

    [Fact]
    public void A_reversed_save_whose_pair_a_build_chain_makes_too_long_loads_with_the_den_fitted_first()
    {
        using var sim = Beasts.New(Data);
        var den = Data.Find<PlaceEntry>("den");
        sim.World.Add<Asleep>(sim.Content.CompanionOf(den)); // so the save lists it, in a group of its own
        sim.World.Add(Cub(sim, 3), Clan(sim), sim.Content.CompanionOf(den)); // a pair its template doesn't give
        _ = Bytes(sim);
        Loum.TestSupport.SaveReversal.Write(InFolder("a.sav"), InFolder("reversed.sav"), Data, AddSystems);
        var groups = SaveLoader.GroupsShaped;
        var moved = SaveLoader.RowsMoved;

        using var loaded = Loaded("reversed.sav", before: GiveDenAChain);

        Assert.True(SaveLoader.GroupsShaped > groups); // the cub's, shaped...
        Assert.Equal(moved + 1, SaveLoader.RowsMoved); // ...and only the den moved, its link taken off first
        Assert.True(loaded.World.Has(Cub(loaded, 3), Clan(loaded), loaded.Content.CompanionOf(den)));
        Assert.Equal(sim.Checksum(), loaded.Checksum());
    }
}
