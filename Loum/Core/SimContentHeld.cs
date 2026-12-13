using System.Runtime.CompilerServices;
using Loum.Authoring;
using Loum.Ecs;

namespace Loum.Core;

internal sealed partial class SimContent
{
    // Decision 511: each named trait stored as a table that has a component, by its bit and its tag, known before any
    // prefab is made; then the named traits each prefab's tags hold. Looked up only (D2).
    private (int Bit, ulong Tag)[] _tableTags = [];
    private readonly Dictionary<Entity, ulong[]> _prefabHeld = [];

    /// <summary>
    /// What the sim keeps of decision 511 from its data and its game's components: each named trait stored as a table
    /// that has a component, by its bit and its tag; each grant, by the granting component and the granted trait's bit;
    /// and the named traits each prefab's tags hold, its template's and those its type holds through <c>shared</c> from
    /// load. Null on a sim whose game names no trait and grants none.
    /// </summary>
    public HeldData? Held { get; private set; }

    /// <summary>The static part of <see cref="TraitHoldingSystem"/>: what <see cref="Held"/> says.</summary>
    /// <param name="Tables">Each named trait stored as a table with a component: its bit, its tag.</param>
    /// <param name="Grants">Each grant: the granting component's id, its bit in the tag words for a code tag held as bits (-1 for none), the granted trait's bit, the component's saved name.</param>
    /// <param name="PrefabHeld">Each prefab's named traits its tags hold, <see cref="TraitBits.Own"/>'s words; looked up only.</param>
    internal sealed record HeldData(
        (int Bit, ulong Tag)[] Tables,
        (ulong Granter, int TagBit, int Trait, string Name)[] Grants,
        Dictionary<Entity, ulong[]> PrefabHeld
    );

    // Decision 511: the named traits stored as tables that have a component, before any prefab: each prefab gets their
    // tags as it's made, a prefab's components being fixed once it spawns.
    private void FindTableTags(World world)
    {
        var traits = _tables[typeof(TraitEntry)];
        var tables = new List<(int, ulong)>();
        foreach (var (_, id, _, key, _) in world.TraitComponents)
        {
            if (traits.TryIndex(key, out var trait) && _data.StorageOf(trait) == Storage.Table)
                tables.Add((trait, id));
        }
        _tableTags = [.. tables];
    }

    // Decision 511: the prefab tagged with each table trait it holds, its template's (its chain's includes) and those its
    // type holds through `shared` from load, each level of its chain's; copied to each unit at spawn, owned.
    private void TagPrefab(World world, Entity prefab, Type section, int index)
    {
        if (_tableTags.Length == 0 && world.Grants.Count == 0 && world.Jobs.Count == 0)
            return;
        var words = new ulong[Bits.Own.Words];
        _templates[prefab].AsSpan(0, words.Length).CopyTo(words);
        foreach (var (level, at) in Chain(_data, section, index))
        {
            foreach (var trait in _data.TypeSharedOf(level, at)?.Static ?? [])
                TraitBits.Set(words, trait);
        }
        _prefabHeld[prefab] = words;
        foreach (var (bit, tag) in _tableTags)
        {
            if (TraitBits.Test(words, bit))
                world.AddId(prefab, tag);
        }
    }

    // Decision 511: each named trait's component held as the data stores it, its stats resolved, and the grants by bit.
    private HeldData? BuildHeld(World world)
    {
        // A query reads a chunk's prefab from its OwnPrefab as an entity's id, Loum.Ecs not naming Loum.Core's struct.
        if (Unsafe.SizeOf<OwnPrefab>() != sizeof(ulong))
            throw new InvalidOperationException("OwnPrefab is a prefab's id alone, read as one (decision 511).");
        var traits = _tables[typeof(TraitEntry)];
        var stats = _data.KeyNames(StatData.Trait);
        var bits = new Dictionary<int, int>(); // a trait component's ComponentIndex: its trait's bit
        foreach (var (index, id, _, key, names) in world.TraitComponents)
        {
            if (!traits.TryIndex(key, out var trait))
                continue; // a trait gone from the data (a hot reload): a query naming it is refused when built
            bits[index] = trait;
            var storage = _data.StorageOf(trait);
            var columns = new List<ulong>();
            string? missing = null;
            foreach (var name in names)
            {
                var at = -1;
                for (var k = 0; k < stats.Count && at < 0; k++)
                {
                    if (stats[k] == $"{key}.{name}" && _data.Declares(k))
                        at = k;
                }
                if (at < 0)
                {
                    missing ??=
                        $"traits.{key} declares no stat `{name}` in this sim's data: its component is from older data (decision 511)";
                    continue;
                }
                var stat = _keys[typeof(StatData)][at];
                columns.Add(world.Pair<StatValue>(stat));
                columns.Add(world.Pair<StatMin>(stat));
                columns.Add(world.Pair<StatMax>(stat));
                columns.Add(world.Pair<StatFlat>(stat));
                columns.Add(world.Pair<StatPercent>(stat));
            }
            // As conditions read it (decision 331): its own bits, its template's, what its type passes down.
            BitSource[] sources = [new(Bits.Own, 0), new(Bits.Template, 0), new(Companions.Passed, 0)];
            var owners = columns.Count > 0 ? Owners(world, columns[0]) : new Dictionary<ulong, ulong>();
            world.Hold(
                index,
                new Held
                {
                    Name = $"traits.{key}",
                    Storage = storage,
                    Tag = storage == Storage.Table ? id : 0,
                    Bit = trait,
                    Sources = storage == Storage.Bits ? sources : [],
                    Stats = columns,
                    Missing = missing,
                    Up = Companions.Type,
                    Prefab = world.Id<OwnPrefab>(),
                    Owners = owners,
                }
            );
        }
        var grants = new List<(ulong, int, int, string)>();
        foreach (var (granter, granterIndex, name, trait) in world.Grants)
        {
            if (!bits.TryGetValue(trait, out var bit))
                continue;
            RefuseStats(name, bit);
            grants.Add((granter, world.IsBitsTag(granterIndex) ? world.BitsTagBitOf(granterIndex) : -1, bit, name));
        }
        AddJobGrants(grants); // decision 512: a job's `grants`, held as its component is
        if (_tableTags.Length == 0 && grants.Count == 0)
            return null;
        return new HeldData(_tableTags, [.. grants], _prefabHeld);
    }

    // Decision 511: a granted trait with stats is refused for now, its columns coming and going in play; the generator
    // refuses one declaring stats itself (LOUM1012), this one including a trait that does, which only the data says.
    private void RefuseStats(string granter, int trait)
    {
        var reach = new ulong[Bits.Own.Words];
        Reach(trait, reach);
        for (var t = TraitBits.Next(reach, 0); t >= 0; t = TraitBits.Next(reach, t + 1))
        {
            if (t < Bits.NamedCount && _data.DeclaredStats(t).Count > 0)
            {
                var traits = _tables[typeof(TraitEntry)];
                throw new InvalidOperationException(
                    $"{granter} grants traits.{traits.Keys[trait]}, which includes traits.{traits.Keys[t]}, a trait with stats: a granted trait's columns would come and go in play, so one with stats isn't granted for now (decision 511): take traits.{traits.Keys[t]} out of what traits.{traits.Keys[trait]} includes, or give it to the units that need it through their template."
                );
            }
        }
    }

    // Decision 334: for each prefab whose table lacks a trait's stat (its first column, `value`), the companion holding
    // it, the nearest type up its chain with it, through `shared`: what its units read.
    private Dictionary<ulong, ulong> Owners(World world, ulong value)
    {
        var owners = new Dictionary<ulong, ulong>();
        foreach (var (prefab, (section, index)) in _entries) // D2: fills a map looked up only, whatever the order
        {
            if (world.HasId(prefab, value))
                continue; // its units hold the stat themselves
            foreach (var (level, at) in Chain(_data, section, index))
            {
                if (_companions.TryGetValue(level, out var made) && world.HasId(made[at], value))
                {
                    owners.Add(prefab.Id, made[at].Id);
                    break;
                }
            }
        }
        return owners;
    }
}
