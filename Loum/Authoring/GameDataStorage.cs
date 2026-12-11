using System.ComponentModel;
using Loum.Ecs;

namespace Loum.Authoring;

/// <summary>
/// A game's override of a named trait's storage (decision 511), <c>[assembly: TraitStorage&lt;Builder&gt;(Storage.Bits)]</c>,
/// as Loum.Generators writes it into the game's <c>LoumGame.Definition</c>: the trait's key, the storage, and where the
/// attribute is, so <c>check</c> lists it and refuses it there.
/// </summary>
/// <param name="Trait">The trait's key, <c>builder</c>.</param>
/// <param name="Storage">The storage the game asks for.</param>
/// <param name="At">Where the attribute is written, a path of the game's code and its line.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed record TraitStorageOverride(string Trait, Storage Storage, SourceRange At);

public sealed partial class GameData
{
    // Decision 511: each named trait's storage and why, by its index, settled at load.
    private (Storage Storage, string Why)[] _storages = [];

    /// <summary>How the named trait <paramref name="trait"/> is stored (decision 511): bits when a zone, a <c>while</c> or an effect can change it, or the game says so; a table otherwise.</summary>
    internal Storage StorageOf(int trait) => _storages[trait].Storage;

    /// <summary>Why <paramref name="trait"/> is stored as it is, for <c>check</c>: what makes it bits, the override's place, or empty for a table.</summary>
    internal string StorageWhy(int trait) => _storages[trait].Why;

    /// <summary>
    /// Settles each named trait's storage (decision 511): bits when a zone, a <c>while</c>'s grant or a data effect can
    /// change it, each with what it includes, a table otherwise; then the game's overrides, to bits only, one forcing a
    /// table on a trait the data makes bits said to <paramref name="error"/> at the attribute, nothing keeping a tag in
    /// step with what flips it. Loaded and built data alike, once its zones, includes and hooks are known.
    /// </summary>
    /// <param name="error">Where an override's error goes, at its place in the game's code.</param>
    internal void SettleStorages(Action<SourceRange, string> error)
    {
        var traits = _tables[typeof(TraitEntry)];
        var why = new string?[traits.Keys.Count];
        void Mark(int trait, string reason)
        {
            var reach = new SortedSet<int>();
            Reach(trait, reach);
            foreach (var t in reach)
                why[t] ??= t == trait ? reason : $"{reason}, through `{traits.Keys[trait]}`";
        }
        for (var g = 0; g < _gauges.Length; g++)
        {
            foreach (var zone in _gauges[g].ZoneTraits)
                Mark(zone, $"a zone of `{GaugeKey(g)}`");
        }
        foreach (var (section, index, block, shared) in HookBlocks())
        {
            var place = BlockName(section, index, shared);
            foreach (var rule in block.Whiles)
            {
                foreach (var grant in rule.Grants)
                {
                    foreach (var (trait, _) in grant.Traits.Includes)
                        Mark(trait, $"a `while` of {place}");
                }
            }
        }
        foreach (var (section, index, block, shared) in HookBlocks())
        {
            var place = BlockName(section, index, shared);
            foreach (var hook in block.Hooks)
            {
                foreach (var effect in hook.Effects)
                {
                    if (effect.TraitsAdded is { } added)
                    {
                        foreach (var id in added)
                            Mark(id.Index, $"an effect of {place}");
                    }
                    if (effect.TraitsRemoved is { } removed)
                    {
                        foreach (var id in removed)
                            Mark(id.Index, $"an effect of {place}");
                    }
                }
            }
        }
        _storages = new (Storage, string)[why.Length];
        for (var t = 0; t < why.Length; t++)
            _storages[t] = why[t] is { } reason ? (Storage.Bits, reason) : (Storage.Table, "");
        foreach (var @override in Game.TraitStorages)
        {
            if (!traits.TryIndex(@override.Trait, out var trait))
            {
                error(
                    @override.At,
                    $"`TraitStorage` names traits.{@override.Trait}, which the data has no trait of: the trait components are written from older data (decision 511); build again."
                );
                continue;
            }
            if (@override.Storage == Storage.Bits)
            {
                _storages[trait] = (
                    Storage.Bits,
                    _storages[trait].Storage == Storage.Bits
                        ? _storages[trait].Why
                        : $"the game's `TraitStorage` at {Place(@override.At)}"
                );
            }
            else if (_storages[trait].Storage == Storage.Bits)
            {
                error(
                    @override.At,
                    $"traits.{@override.Trait} is stored as bits, {_storages[trait].Why}: `TraitStorage` can't make it a table, nothing keeping its tag in step with what flips it (decision 511)."
                );
            }
        }
    }

    // A block of traits as a storage's reason names it: `units.grunt`, `traits.angry`, `units`' own, or one's `shared`.
    private string BlockName(Type section, int index, bool shared)
    {
        var shape = Shape(section);
        var name = index < 0 ? $"`{shape.Key}`' own block" : $"`{shape.Key}.{KeyAt(section, index)}`";
        return shared ? $"{name}'s `shared`" : name;
    }

    private static string Place(SourceRange at) => $"{at.File}({at.Line},{at.Column})";
}
