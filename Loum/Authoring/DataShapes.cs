using System.ComponentModel;

namespace Loum.Authoring;

/// <summary>
/// A struct declared with <see cref="SectionDataAttribute"/>: the generator implements it with the
/// struct's field list (decision 88).
/// </summary>
public interface ISectionData<T>
    where T : struct, ISectionData<T>
{
    /// <summary>The section's key and fields, written by the generator.</summary>
    static abstract SectionShape<T> Shape { get; }
}

/// <summary>
/// A section whose entries are things in the world, <c>[SectionData("units", Spawns = true)]</c>: the
/// generator adds it, and only its ids can be spawned (decision 109).
/// </summary>
public interface ISpawnData<T> : ISectionData<T>
    where T : struct, ISpawnData<T>;

/// <summary>A struct declared with <see cref="TraitDataAttribute"/>: the generator implements it with its field list.</summary>
public interface ITraitData<T>
    where T : struct, ITraitData<T>
{
    /// <summary>The trait's key, sections and fields, written by the generator.</summary>
    static abstract TraitShape<T> Shape { get; }
}

/// <summary>A struct declared with <see cref="BlockDataAttribute"/>: the generator implements it with its field list (decision 501).</summary>
public interface IBlockData<T>
    where T : struct, IBlockData<T>
{
    /// <summary>The block's fields and the fields a value writes, written by the generator.</summary>
    static abstract BlockShape<T> Shape { get; }
}

/// <summary>Fills one field of a data struct; generated (decision 88).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void Setter<T, in TValue>(ref T target, TValue value);

/// <summary>Reads one field of a data struct back, for the dump and the bake (decisions 114 and 119); generated.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate TValue Getter<T, out TValue>(in T source);

/// <summary>
/// A game's own check of one entry, run once every file is read and every id resolved (decision 94).
/// </summary>
/// <param name="entry">The entry, as read.</param>
/// <param name="self">Its id, to compare with what it points to.</param>
/// <param name="check">Reports errors at the place of a field or of an id in it.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void EntryCheck<T>(in T entry, Id<T> self, DataCheck check)
    where T : struct, ISectionData<T>;

/// <summary>
/// A game's own check of a one-block section (<c>map:</c>), run once every file is read and every id resolved, as an
/// entry's is (decision 94). It has no id: nothing points at a one-block section.
/// </summary>
/// <param name="block">The section, as read.</param>
/// <param name="check">Reports errors at the section's key, where it's written.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void BlockCheck<T>(in T block, DataCheck check)
    where T : struct, ISectionData<T>;

/// <summary>
/// A trait's own <c>Bake</c> (decision 104): writes one value of the trait onto the prefab of the
/// entry it's on, through <paramref name="bake"/>.
/// </summary>
/// <param name="data">The trait's value, as read: one per key for a keyed trait.</param>
/// <param name="bake">Writes to the prefab being baked, and only during the call.</param>
[EditorBrowsable(EditorBrowsableState.Never)]
public delegate void TraitBaker<T>(in T data, TraitBake bake)
    where T : struct, ITraitData<T>;

/// <summary>A section's key, kind and fields, for the reader, <c>check</c> and the language server.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class SectionShape
{
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> isn't snake_case (decision 131; the generator's LOUM1204),
    /// <paramref name="scope"/> isn't a word a scope can be (decision 208; LOUM1220), or there are
    /// more than <see cref="MaxFields"/> fields (LOUM1221).
    /// </exception>
    private protected SectionShape(string key, bool single, Type type, IReadOnlyList<FieldShape> fields, string? scope)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(fields);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        if (fields.Count > MaxFields)
        {
            throw new ArgumentException(
                $"`{key}` declares {fields.Count} fields: at most {MaxFields}.",
                nameof(fields)
            );
        }
        if (scope is not null && (single || !DataKeys.IsSnakeCase(scope) || IsLoumScope(scope)))
        {
            throw new ArgumentException(
                $"`{scope}` can't name `{key}` in a scope: a snake_case word, not `self`, `type` or `camp`, on a section of entries (decision 208).",
                nameof(scope)
            );
        }
        Key = key;
        Single = single;
        Type = type;
        Fields = fields;
        Scope = scope;
    }

    /// <summary>The most fields a section or a trait declares: the reader marks those written in one 64-bit word (decision 292).</summary>
    internal const int MaxFields = 64;

    /// <summary>The scopes Loum names itself (decision 205): no section takes them.</summary>
    internal static bool IsLoumScope(string scope) => scope is "self" or "type" or "camp";

    /// <summary>The word a scope names this section's level of a chain by (decision 208), or null.</summary>
    public string? Scope { get; }

    /// <summary>The section's key in the data.</summary>
    public string Key { get; }

    /// <summary>True for one block across all files, false for entries keyed by id.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The data's word for a one-block section, not the type System.Single."
    )]
    public bool Single { get; }

    /// <summary>The struct its entries are read into.</summary>
    public Type Type { get; }

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    /// <summary>
    /// True for a section that may have its own block of traits (decision 285): entries keyed by
    /// id, written under <c>types:</c>, holding traits; never named traits (decision 291) nor a
    /// one-block section.
    /// </summary>
    internal bool HoldsBlock =>
        !Single
        && Type != typeof(TraitEntry)
        && Fields.AsValueEnumerable().Any(static fieldShape => fieldShape.HoldsTraits);

    /// <summary>
    /// True for a section of templates (decision 206): entries units spawn from or sit below in an <c>is</c> chain, each
    /// with its prefab and its companion, what <c>is: factions.goblin</c> and <c>scope:</c> name. Never named traits
    /// (decision 165), jobs (decision 512, a unit's task, nothing spawned from it) nor a one-block section.
    /// </summary>
    internal bool OfTemplates => !Single && Type != typeof(TraitEntry) && Type != typeof(JobEntry);

    /// <summary>
    /// True for a section whose entries have a shared side (decision 327): it declares a
    /// <c>Shared</c> field, so its own <c>shared:</c> block beside <c>types:</c> is allowed too.
    /// </summary>
    internal bool HoldsShared =>
        HoldsBlock && Fields.AsValueEnumerable().Any(static fieldShape => fieldShape.HoldsShared);

    internal abstract SectionTable CreateTable(IReadOnlyList<string> keys);
}

/// <summary>The shape of one section's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class SectionShape<T> : SectionShape
    where T : struct, ISectionData<T>
{
    /// <summary>The section <paramref name="key"/>, read into <typeparamref name="T"/> by <paramref name="fields"/>.</summary>
    /// <param name="check">The game's own check of each entry (decision 94), or null; a section of entries' only.</param>
    /// <param name="scope">The word a scope names this section by (decision 208), or null.</param>
    /// <param name="blockCheck">The game's own check of the one block, or null; a one-block section's only.</param>
    /// <exception cref="ArgumentException">
    /// A one-block section is given an entry's check, or a section of entries a block's (the generator's LOUM1211).
    /// </exception>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Naming",
        "CA1720",
        Justification = "The data's word for a one-block section, not the type System.Single."
    )]
    public SectionShape(
        string key,
        bool single,
        IReadOnlyList<FieldShape<T>> fields,
        EntryCheck<T>? check = null,
        string? scope = null,
        BlockCheck<T>? blockCheck = null
    )
        : base(key, single, typeof(T), fields, scope)
    {
        if (single ? check is not null : blockCheck is not null)
        {
            throw new ArgumentException(
                single
                    ? $"`{key}` is one block: its check is a BlockCheck, `Check(in {typeof(T).Name} block, DataCheck check)`."
                    : $"`{key}` has entries: its check is an EntryCheck, `Check(in {typeof(T).Name} entry, Id<{typeof(T).Name}> self, DataCheck check)`.",
                single ? nameof(check) : nameof(blockCheck)
            );
        }
        TypedFields = fields;
        Check = check;
        BlockCheck = blockCheck;
    }

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    internal EntryCheck<T>? Check { get; }

    internal BlockCheck<T>? BlockCheck { get; }

    internal override SectionTable CreateTable(IReadOnlyList<string> keys) => new SectionTable<T>(this, keys);
}

/// <summary>A trait's key, how it's keyed, where it may appear, and its fields.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public abstract class TraitShape
{
    /// <exception cref="ArgumentException">
    /// <paramref name="key"/> isn't snake_case (decision 131; the generator's LOUM1204), is
    /// `include`, `look` or `while` (decisions 167 and 196; LOUM1219), there are more than
    /// <see cref="SectionShape.MaxFields"/> fields (LOUM1221), or a line trait is keyed (LOUM1222).
    /// </exception>
    private protected TraitShape(
        string key,
        string? keyedBy,
        IReadOnlyList<Type> on,
        Type type,
        IReadOnlyList<FieldShape> fields,
        bool lines,
        Sharing sharing
    )
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(fields);
        if (!DataKeys.IsSnakeCase(key))
            throw new ArgumentException(DataKeys.Refusal(key), nameof(key));
        if (fields.Count > SectionShape.MaxFields)
        {
            throw new ArgumentException(
                $"`{key}` declares {fields.Count} fields: at most {SectionShape.MaxFields}.",
                nameof(fields)
            );
        }
        if (lines && keyedBy is not null)
        {
            throw new ArgumentException(
                $"`{key}` is written as lines: it isn't keyed too (decision 318).",
                nameof(lines)
            );
        }
        Key = key;
        KeyedBy = keyedBy;
        On = on;
        Type = type;
        Fields = fields;
        Lines = lines;
        // Decision 501: each field inside a block by its path, numbered after the trait's own fields.
        List<string> paths = [.. fields.AsValueEnumerable().Select(static f => f.Name)];
        foreach (var field in fields)
        {
            if (field.Inner is { } inner)
                Leaves($"{field.Name}.", inner.Fields, paths);
        }
        _paths = [.. paths];
        Sharing = sharing;
        if (Reserved(key))
        {
            throw new ArgumentException(
                $"No trait is named `{key}`: `include` lists a block's named traits, `while` its conditional traits and `look` is an entry's (decisions 167 and 196).",
                nameof(key)
            );
        }
    }

    /// <summary>
    /// The keys a block of traits or a named trait gives a meaning of its own (decisions 167 and
    /// 196): no trait declared in C#, and no named trait, takes one as its name. <c>modifiers</c> is
    /// Loum's own trait (decision 318), taken by no other.
    /// </summary>
    internal static bool Reserved(string key) => key is DataReader.Include or DataReader.Look or DataReader.While;

    /// <summary>The trait's key in the data.</summary>
    public string Key { get; }

    /// <summary>What a key is, "need", for a keyed trait; null for one value.</summary>
    public string? KeyedBy { get; }

    /// <summary>The entry types of the sections it may appear in (decision 95); none for Loum's own traits written in any block.</summary>
    public IReadOnlyList<Type> On { get; }

    /// <summary>True for a line trait (decision 318): a list of values that add up, <c>modifiers</c>.</summary>
    public bool Lines { get; }

    /// <summary>Whether it can be written in a type's <c>shared</c> block (decision 316).</summary>
    public Sharing Sharing { get; }

    /// <summary>
    /// True when a <c>shared</c> block reads it: a trait saying a type can hold it as one (decision
    /// 316), an average (decision 327), a modifier (decision 332) or a game's, baked on the type's
    /// companion (decision 289).
    /// </summary>
    internal bool ReadInShared => Sharing == Sharing.Yes;

    /// <summary>
    /// True for a trait meaningful only in a <c>shared</c> block (decision 328): an average, which a
    /// block units hold has nothing below to average.
    /// </summary>
    internal bool SharedOnly => Type == typeof(AverageData);

    /// <summary>
    /// True when the trait may be on <paramref name="section"/>'s entries (decision 95):
    /// <see cref="StatData"/>, a named trait's stats (decision 304), goes wherever the trait does,
    /// and a trait of Loum's with no section (<c>modifiers</c>) in any block.
    /// </summary>
    internal bool IsOn(Type section) =>
        Type == typeof(StatData) || On.Count == 0 || On.AsValueEnumerable().Contains(section);

    /// <summary>
    /// What one of its lines is called in messages (decision 318): its key in the singular,
    /// <c>modifier</c>, as the generator names a trait's struct (decision 91).
    /// </summary>
    internal string LineNoun => DataKeys.Singular(Key).Replace('_', ' ');

    /// <summary>
    /// A key's value as the designer writes it, <c>needs.joy</c>; a named trait's stat under the
    /// trait's name (decision 304), <c>hunger.stats.value</c> for the key <c>hunger.value</c>.
    /// </summary>
    internal string KeyPath(string key)
    {
        if (Type != typeof(StatData))
            return $"{Key}.{key}";
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? $"{Key}.{key}" : $"{key[..dot]}.{Key}.{key[(dot + 1)..]}";
    }

    /// <summary>The struct its value is read into.</summary>
    public Type Type { get; }

    /// <summary>Its fields, in declaration order.</summary>
    public IReadOnlyList<FieldShape> Fields { get; }

    /// <summary>True when the trait has a <c>Bake</c>: without one it's read and checked, and not in the sim (decision 108).</summary>
    public abstract bool Bakes { get; }

    /// <summary>
    /// True for a trait the game's code reads from the data itself (decision 513), never baked: in the sim with no
    /// <c>Bake</c>, and a zone's trait may hold it.
    /// </summary>
    public bool ReadByGame { get; private protected init; }

    /// <summary>
    /// Reads the trait under one entry's <c>traits:</c> into <paramref name="traits"/>; false when a
    /// line was left out, its stat new (decision 308), so a grant holding it leaves its `while` out.
    /// </summary>
    internal abstract bool Read(DataPair trait, TraitsData traits, DataReader reader);

    /// <summary>Makes the load's keys of a keyed trait, one object each, and gives every entry's values theirs.</summary>
    internal abstract TraitKeys NumberKeys(IReadOnlyList<TraitsData> all);

    /// <summary>
    /// Bakes the trait's values on one entry, if it writes the trait, through <paramref name="bake"/>:
    /// once, or once per key with that key's entity from <paramref name="keyEntities"/>; only the
    /// trait, or the keys, <paramref name="only"/> writes, when given.
    /// </summary>
    internal abstract void Bake(
        TraitsData traits,
        TraitBake bake,
        IReadOnlyList<Ecs.Entity> keyEntities,
        TraitsData? only = null
    );

    /// <summary>
    /// Bakes one key's value of a keyed trait, if <paramref name="traits"/> holds it, with that key's
    /// entity: a linked stat on a prefab whose units can gain its trait (decision 305).
    /// </summary>
    internal abstract void BakeKey(TraitsData traits, TraitBake bake, Ecs.Entity keyEntity, int key);

    /// <summary>
    /// Leaves unset each of the trait's stat fields in <paramref name="traits"/> naming a stat that
    /// didn't resolve (decision 306); a line whose required field didn't goes whole.
    /// </summary>
    internal abstract void Unbind(TraitsData traits);

    /// <summary>True when a line in <paramref name="traits"/> has a required stat field that didn't resolve: what leaves a grant's `while` out (decision 306).</summary>
    internal abstract bool HasUnbound(TraitsData traits);

    /// <summary>True when <paramref name="traits"/> holds the trait: a value, keys, or for a line trait a line at least.</summary>
    internal abstract bool Has(TraitsData traits);

    /// <summary>
    /// The traits Loum's sim reads itself, with no <c>Bake</c> (decisions 152, 318 and 326):
    /// modifiers, summed per trait and applied through its bit, so their lines come and go with
    /// what holds them; averages, taken by the threshold pass (decision 313).
    /// </summary>
    internal static bool ReadBySim(Type type) => type == typeof(ModifierData) || type == typeof(AverageData);

    /// <summary>Adds the lines <paramref name="from"/> writes after those of <paramref name="into"/> (decisions 153 and 318); nothing for another trait.</summary>
    internal abstract void AddLines(TraitsData into, TraitsData from);

    /// <summary>
    /// Each line <paramref name="traits"/> writes as people read it (decision 325), an inline map
    /// in design units, <c>{ stat: happiness.value, flat: 5 }</c>, or its first field alone when
    /// only that is written; nothing for another trait.
    /// </summary>
    internal abstract IEnumerable<(string Text, SourceRange At)> LineTexts(TraitsData traits, GameData data);

    /// <summary>Writes the trait's values on one entry, if it writes the trait, as lines of the dump under <paramref name="path"/>.</summary>
    internal abstract void Dump(TraitsData traits, string path, DataDump dump);

    /// <summary>The trait's values on one entry as the bake's C# (<c>builder.Trait(...)</c>), or null when it doesn't write the trait.</summary>
    internal abstract string? Code(TraitsData traits, ContentCode code);

    /// <summary>
    /// What the trait writes in this block: each value, by its key's place (-1 for a trait holding
    /// one value) with field -1, then each field it writes, by its place (decision 292), a block by the
    /// fields written inside it, each by its path's place after the trait's own fields (decision 501,
    /// <see cref="FieldName"/>); nothing when it isn't there, and nothing for a line trait, whose
    /// lines add up and never collide.
    /// </summary>
    internal abstract IEnumerable<(int Key, int Field)> Writes(TraitsData traits);

    /// <summary>
    /// Gives each value of what an entry holds (<paramref name="held"/>, its chain merged) that no
    /// level writes a required field of (decision 292): the nearest place writing the value, its
    /// path (<c>needs.hunger</c>, a stat's <c>hunger.stat</c>) and what to write, quoted: the
    /// field's key, or a choice's keys (<c>`flat` or `percent`</c>).
    /// </summary>
    /// <param name="keyNames">The trait's keys, by their place: the load's.</param>
    internal abstract void CheckWhole(
        TraitsData held,
        IReadOnlyList<string> keyNames,
        Action<SourceRange, string, string> missing
    );

    /// <summary>A field's name by its place, <c>start</c>, or a field's inside a block by its path's place after the trait's own fields, <c>needs.tier.level</c> (decision 501).</summary>
    internal string FieldName(int field) => _paths[field];

    // Each field's name, then each field inside a block by its path (decision 501): what a collision names.
    private readonly string[] _paths;

    // The place of a field inside a block, by its path (decision 501), as FieldName names it.
    private protected int PathOf(string path) => Array.IndexOf(_paths, path, Fields.Count);

    // Every field inside a block at any depth, by its path from the trait (`needs.tier.level`), blocks themselves left out.
    private static void Leaves(string prefix, IReadOnlyList<FieldShape> fields, List<string> into)
    {
        foreach (var field in fields)
        {
            if (field.Inner is { } inner)
                Leaves($"{prefix}{field.Name}.", inner.Fields, into);
            else
                into.Add($"{prefix}{field.Name}");
        }
    }

    /// <summary>
    /// Merges what <paramref name="from"/>, written further up, writes of the trait into
    /// <paramref name="into"/>, field by field: each field <paramref name="into"/> writes wins
    /// (decisions 165 and 292), a map keyed by ids or names merging key by key (decision 293).
    /// Nothing for a line trait, whose lines add up (<see cref="AddLines"/>).
    /// </summary>
    internal abstract void Fill(TraitsData into, TraitsData from);
}

/// <summary>A trait's keys in one load: their text in ordinal order, and the one key object of each (decision 106).</summary>
internal sealed record TraitKeys(IReadOnlyList<string> Names, Array Objects);

/// <summary>The shape of one trait's struct; built by generated code only.</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class TraitShape<T> : TraitShape
    where T : struct, ITraitData<T>
{
    /// <summary>The trait <paramref name="key"/>, allowed in the sections of <paramref name="on"/>.</summary>
    /// <param name="bake">The trait's own <c>Bake</c> (decision 104), or null: not in the sim yet (decision 108).</param>
    /// <exception cref="ArgumentException">A key a block or a named trait reserves, `include`, `look` or `while`; or a line trait keyed, or with a <c>Bake</c> (decision 326).</exception>
    public TraitShape(
        string key,
        string? keyedBy,
        IReadOnlyList<Type> on,
        IReadOnlyList<FieldShape<T>> fields,
        TraitBaker<T>? bake = null,
        bool lines = false,
        Sharing sharing = Sharing.NotYet,
        bool readByGame = false
    )
        : base(key, keyedBy, on, typeof(T), fields, lines, sharing)
    {
        if (readByGame && bake is not null)
        {
            throw new ArgumentException(
                $"`{key}` is read by the game's code from the data: it has no Bake (decision 513).",
                nameof(bake)
            );
        }
        ReadByGame = readByGame;
        if (lines && bake is not null)
        {
            throw new ArgumentException(
                $"`{key}` is written as lines: its lines reach the sim through the traits a unit holds, never a Bake (decision 326).",
                nameof(bake)
            );
        }
        TypedFields = fields;
        Baker = bake;
    }

    internal IReadOnlyList<FieldShape<T>> TypedFields { get; }

    private TraitBaker<T>? Baker { get; }

    /// <inheritdoc/>
    /// <remarks>A trait Loum's sim reads itself (<see cref="TraitShape.ReadBySim"/>) is in the sim with no <c>Bake</c>.</remarks>
    public override bool Bakes => Baker is not null || ReadBySim(typeof(T)) || ReadByGame;

    internal override bool Read(DataPair trait, TraitsData traits, DataReader reader)
    {
        if (Lines)
            return ReadLines(trait, traits, reader);
        var values = new TraitValues<T>(KeyedBy is not null) { At = trait.Key.Range };
        if (KeyedBy is null)
        {
            // Decision 513: a trait of one field takes it alone, its short form, as a line does its first
            // (decision 318): `interrupts: order` for `interrupts: { level: order }`.
            var fields =
                trait.Value is DataValue { IsNull: false } scalar && TypedFields.Count == 1
                    ? new DataMap(
                        scalar.Range,
                        [new DataPair(new DataValue(scalar.Range, TypedFields[0].Name, quoted: false), scalar)]
                    )
                    : trait.Value;
            values.Value = reader.ReadTraitFields(trait.Key, fields, TypedFields, Key, Key, out var written);
            values.Written = written;
        }
        else if (trait.Value is DataMap keys)
        {
            foreach (var (key, fields) in keys.Pairs)
            {
                DataKeys.Check(key, reader.Diagnostics); // decision 131
                var data = reader.ReadTraitFields(key, fields, TypedFields, Key, $"{Key}.{key.Text}", out var written);
                values.AddPending(key.Text, data, written, key.Range);
            }
        }
        else if (trait.Value is not DataValue { IsNull: true })
        {
            reader.Diagnostics.Error(
                trait.Value.Range,
                $"`{Key}` is a map with one entry per {KeyedBy}: `{Key}: {{ <{KeyedBy}>: {{ ... }} }}`."
            );
        }
        traits.Add(values);
        return true;
    }

    // Decision 318: a list, each item the struct, a scalar the short form of its first field. A line
    // naming what has no code yet is left out, new; false then, so a grant leaves its `while` out.
    private bool ReadLines(DataPair trait, TraitsData traits, DataReader reader)
    {
        if (trait.Value is DataValue { IsNull: true })
            return true;
        var first = TypedFields[0].Name;
        if (trait.Value is not DataList list)
        {
            reader.Diagnostics.Error(
                trait.Value.Range,
                $"`{Key}` is a list, a {LineNoun} each: `{Key}: [ {{ {first}: ... }} ]`."
            );
            return true; // said: an error
        }
        var bound = true;
        foreach (var item in list.Items)
        {
            DataNode fields = item switch
            {
                DataValue { IsNull: false } scalar => new DataMap(
                    item.Range,
                    [new DataPair(new DataValue(item.Range, first, quoted: false), scalar)]
                ),
                _ => item,
            };
            if (fields is not DataMap)
            {
                reader.Diagnostics.Error(
                    item.Range,
                    $"A {LineNoun} is a map of its fields, or its `{first}` alone: `{{ {first}: ... }}`."
                );
                continue;
            }
            var data = reader.ReadLine(trait.Key, fields, TypedFields, Key, LineNoun, out var written, out var kept);
            if (!kept)
            {
                bound = false;
                continue;
            }
            // Made with its first line: a block whose lines all went holds none of the trait.
            if (traits.Find<T>() is not { } values)
                traits.Add(values = new TraitValues<T>(keyed: false) { At = trait.Key.Range });
            values.Lines.Add((data, written, item.Range));
        }
        return bound;
    }

    internal override IEnumerable<(int Key, int Field)> Writes(TraitsData traits)
    {
        if (Lines || traits.Find<T>() is not { } trait)
            return [];
        var writes = new List<(int, int)>();
        if (!trait.Keyed)
        {
            Each(-1, trait.Value, trait.Written);
            return writes;
        }
        var items = trait.Items;
        for (var i = 0; i < items.Length; i++)
            Each(items[i].Key.Index, items[i].Data, trait.ItemsWritten[i].Written);
        return writes;

        void Each(int key, in T value, ulong written)
        {
            writes.Add((key, -1));
            for (var f = 0; f < TypedFields.Count; f++)
            {
                if ((written & (1UL << f)) == 0)
                    continue;
                // A block writes the fields inside it, each by its path (decision 501): two includes collide on one.
                if (TypedFields[f].WrittenInside(in value) is { } inside)
                {
                    foreach (var path in inside)
                        writes.Add((key, PathOf($"{TypedFields[f].Name}.{path}")));
                }
                else
                {
                    writes.Add((key, f));
                }
            }
        }
    }

    // Decision 292: `near` keeps every field it writes and takes the others `above` writes (a map
    // keyed by ids or names merging key by key, decision 293); where `near` is written stays.
    private ulong Merge(ref T near, ulong nearWritten, in T above, ulong aboveWritten)
    {
        for (var f = 0; f < TypedFields.Count; f++)
        {
            var bit = 1UL << f;
            if ((aboveWritten & bit) == 0)
                continue;
            TypedFields[f].Merge(ref near, in above, (nearWritten & bit) != 0);
            nearWritten |= bit;
        }
        return nearWritten;
    }

    internal override void Fill(TraitsData into, TraitsData from)
    {
        if (Lines || from.Find<T>() is not { } trait)
            return;
        var have = into.Find<T>();
        if (!trait.Keyed)
        {
            if (have is null)
            {
                into.Add(
                    new TraitValues<T>(keyed: false)
                    {
                        Value = trait.Value,
                        Written = trait.Written,
                        At = trait.At,
                    }
                );
                return;
            }
            var value = have.Value;
            var above = trait.Value;
            have.Written = Merge(ref value, have.Written, in above, trait.Written);
            have.Value = value;
            return;
        }
        List<(TraitKey<T> Key, T Data, ulong Written, SourceRange At)> merged = [.. have?.All() ?? []];
        foreach (var (key, data, written, at) in trait.All())
        {
            var kept = merged.FindIndex(item => item.Key.Index == key.Index);
            if (kept < 0)
            {
                merged.Add((key, data, written, at));
                continue;
            }
            var near = merged[kept];
            var value = near.Data;
            var nearWritten = Merge(ref value, near.Written, in data, written);
            merged[kept] = (near.Key, value, nearWritten, near.At);
        }
        if (have is null)
        {
            have = new TraitValues<T>(keyed: true) { At = trait.At };
            into.Add(have);
        }
        have.SetItems([.. merged]);
    }

    internal override void CheckWhole(
        TraitsData held,
        IReadOnlyList<string> keyNames,
        Action<SourceRange, string, string> missing
    )
    {
        if (Lines || held.Find<T>() is not { } trait)
            return; // a line is checked whole as read (decision 318)
        if (!trait.Keyed)
        {
            Check(Key, trait.Value, trait.Written, trait.At);
            return;
        }
        var items = trait.Items;
        for (var i = 0; i < items.Length; i++)
        {
            Check(
                KeyPath(keyNames[items[i].Key.Index]),
                items[i].Data,
                trait.ItemsWritten[i].Written,
                trait.ItemsWritten[i].At
            );
        }

        void Check(string path, in T value, ulong written, SourceRange at)
        {
            for (var f = 0; f < TypedFields.Count; f++)
            {
                if (TypedFields[f].Required && (written & (1UL << f)) == 0)
                    missing(at, path, TypedFields[f].Wanted); // a choice's keys, `flat` or `percent`
                else if ((written & (1UL << f)) != 0)
                    TypedFields[f].CheckWhole(in value, path, at, missing); // a block's own (decision 501)
            }
        }
    }

    internal override TraitKeys NumberKeys(IReadOnlyList<TraitsData> all)
    {
        if (KeyedBy is null)
            return new TraitKeys([], Array.Empty<TraitKey<T>>());
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var traits in all)
        {
            if (traits.Find<T>() is { } trait)
            {
                foreach (var (key, _, _, _) in trait.Pending)
                    names.Add(key);
            }
        }

        List<string> ordered = [.. names];
        var objects = new TraitKey<T>[ordered.Count];
        var byName = new Dictionary<string, TraitKey<T>>(StringComparer.Ordinal);
        for (var i = 0; i < ordered.Count; i++)
            byName.Add(ordered[i], objects[i] = new TraitKey<T>(i));
        foreach (var traits in all)
            traits.Find<T>()?.Number(byName);
        return new TraitKeys(ordered, objects);
    }

    internal override void Bake(
        TraitsData traits,
        TraitBake bake,
        IReadOnlyList<Ecs.Entity> keyEntities,
        TraitsData? only = null
    )
    {
        if (Baker is null || traits.Find<T>() is not { } trait)
            return;
        var given = only is null ? trait : only.Find<T>();
        if (given is null)
            return;
        if (!trait.Keyed)
        {
            var value = trait.Value;
            bake.Run(Baker, in value, Ecs.Entity.None);
            return;
        }
        foreach (ref readonly var item in trait.Items.AsSpan())
        {
            var key = item.Key.Index;
            if (given.Items.AsValueEnumerable().Any(g => g.Key.Index == key))
                bake.Run(Baker, in item.Data, keyEntities[key]);
        }
    }

    internal override void BakeKey(TraitsData traits, TraitBake bake, Ecs.Entity keyEntity, int key)
    {
        if (Baker is null || traits.Find<T>() is not { Keyed: true } trait)
            return;
        foreach (ref readonly var item in trait.Items.AsSpan())
        {
            if (item.Key.Index == key)
                bake.Run(Baker, in item.Data, keyEntity);
        }
    }

    internal override void Unbind(TraitsData traits)
    {
        if (traits.Find<T>() is not { } trait)
            return;
        if (Lines)
        {
            // Decision 306: a line naming a stat that didn't resolve goes whole, said where it's
            // written; an optional field naming one is left unset.
            trait.Lines.RemoveAll(Unbound);
            if (trait.Lines.Count == 0)
            {
                traits.Remove<T>(); // its lines all went: none of the trait (decision 318)
                return;
            }
            for (var i = 0; i < trait.Lines.Count; i++)
            {
                var (data, written, at) = trait.Lines[i];
                for (var f = 0; f < TypedFields.Count; f++)
                {
                    if (TypedFields[f].Unbind(ref data))
                        written &= ~(1UL << f);
                }
                trait.Lines[i] = (data, written, at);
            }
            return;
        }
        // A field left unset isn't written any more: its chain's value applies (decision 292).
        if (!trait.Keyed)
        {
            var value = trait.Value;
            for (var f = 0; f < TypedFields.Count; f++)
            {
                if (TypedFields[f].Unbind(ref value))
                    trait.Written &= ~(1UL << f);
            }
            trait.Value = value;
            return;
        }
        var items = trait.Items;
        for (var i = 0; i < items.Length; i++)
        {
            for (var f = 0; f < TypedFields.Count; f++)
            {
                if (TypedFields[f].Unbind(ref items[i].Data))
                    trait.Unwrite(i, 1UL << f);
            }
        }
    }

    internal override bool HasUnbound(TraitsData traits) =>
        Lines && traits.LinesOf<T>().AsValueEnumerable().Any(line => Unbound(line));

    internal override bool Has(TraitsData traits) => traits.Find<T>() is { } trait && (!Lines || trait.Lines.Count > 0);

    // A line whose required field names a stat that didn't resolve.
    private bool Unbound((T Data, ulong Written, SourceRange At) line)
    {
        for (var f = 0; f < TypedFields.Count; f++)
        {
            if (TypedFields[f].UnbindsRequired(in line.Data)) // a required field, or one inside a block (decision 501)
                return true;
        }
        return false;
    }

    internal override void AddLines(TraitsData into, TraitsData from)
    {
        if (!Lines || from.Find<T>() is not { Lines.Count: > 0 } trait)
            return;
        if (into.Find<T>() is not { } lines)
            into.Add(lines = new TraitValues<T>(keyed: false) { At = trait.At });
        lines.Lines.AddRange(trait.Lines);
    }

    internal override IEnumerable<(string Text, SourceRange At)> LineTexts(TraitsData traits, GameData data)
    {
        if (!Lines)
            yield break;
        foreach (var (line, written, at) in traits.LinesOf<T>())
            yield return (LineText(in line, written, data), at);
    }

    /// <summary>One line as people read it (decision 325): its fields as written, in design units, or its first field alone.</summary>
    internal string LineText(in T line, ulong written, GameData data)
    {
        var fields = FieldShape<T>.TextsOf(in line, written, TypedFields, data);
        return written == 1 && fields.Count == 1
            ? fields[0][(fields[0].IndexOf(':', StringComparison.Ordinal) + 2)..] // the short form: its first field alone
            : $"{{ {string.Join(", ", fields)} }}";
    }

    // Decision 292: the fields a value writes, as written; none it doesn't, whatever its default.
    internal override void Dump(TraitsData traits, string path, DataDump dump)
    {
        if (traits.Find<T>() is not { } trait)
            return;
        if (Lines)
        {
            dump.Entry(path);
            for (var i = 0; i < trait.Lines.Count; i++)
            {
                var (line, written, _) = trait.Lines[i];
                var at = $"{path}[{i}]";
                dump.Entry(at);
                DumpWritten(in line, written, at, dump);
            }
            return;
        }
        if (!trait.Keyed)
        {
            dump.Entry(path);
            var value = trait.Value;
            DumpWritten(in value, trait.Written, path, dump);
            return;
        }
        dump.Entry(path); // written with no key at all is still written
        var items = trait.Items;
        for (var i = 0; i < items.Length; i++)
        {
            var at = $"{path}.{DataDump.Key(dump.Data.Key(items[i].Key))}";
            dump.Entry(at);
            DumpWritten(in items[i].Data, trait.ItemsWritten[i].Written, at, dump);
        }
    }

    private void DumpWritten(in T value, ulong written, string path, DataDump dump)
    {
        for (var f = 0; f < TypedFields.Count; f++)
        {
            if ((written & (1UL << f)) != 0)
                TypedFields[f].Dump(in value, path, dump);
        }
    }

    // The bake gives each value with the fields it writes (decision 292), so the builder merges as the load does.
    internal override string? Code(TraitsData traits, ContentCode code)
    {
        if (traits.Find<T>() is not { } trait)
            return null;
        if (Lines)
        {
            var lines = trait
                .Lines.AsValueEnumerable()
                .Select(line => $"({code.Struct(in line.Data, TypedFields)}, {Mask(line.Written)})")
                .JoinToString(", ");
            return $"{ContentCode.Builder}.Lines<{ContentCode.TypeName(typeof(T))}>([{lines}])";
        }
        if (!trait.Keyed)
        {
            var value = trait.Value;
            return $"{ContentCode.Builder}.Trait({code.Struct(in value, TypedFields)}, {Mask(trait.Written)})";
        }
        var items = new List<string>();
        var all = trait.All();
        foreach (var (key, data, written, _) in all)
            items.Add($"({code.Key(key)}, {code.Struct(in data, TypedFields)}, {Mask(written)})");
        return $"{ContentCode.Builder}.Keyed<{ContentCode.TypeName(typeof(T))}>([{string.Join(", ", items)}])";
    }

    private static string Mask(ulong written) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"0x{written:X}UL");

    /// <summary>The fields <paramref name="value"/> holds, as the bake's builder takes a value given whole.</summary>
    internal ulong SetFields(in T value)
    {
        ulong written = 0;
        for (var f = 0; f < TypedFields.Count; f++)
        {
            if (TypedFields[f].IsSet(in value))
                written |= 1UL << f;
        }
        return written;
    }
}

/// <summary>
/// Every section and trait a game declares: the generated <c>LoumData.Shapes</c> of its assembly
/// (decision 89), part of its <see cref="GameDefinition"/> (decision 111). Loum adds its own (<c>sim:</c>).
/// </summary>
public sealed class DataShapes
{
    /// <summary>The sections, traits, effects' forms and events of one assembly; built by generated code.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public DataShapes(
        IReadOnlyList<SectionShape> sections,
        IReadOnlyList<TraitShape> traits,
        IReadOnlyList<EffectShape>? effects = null,
        IReadOnlyList<HookEventShape>? events = null
    )
    {
        Sections = sections;
        TraitShapes = traits;
        Effects = effects ?? [];
        Events = events ?? [];
    }

    /// <summary>The effects' forms (decision 341), by verb then struct once combined.</summary>
    public IReadOnlyList<EffectShape> Effects { get; }

    /// <summary>The events hooks answer (decision 342), by name once combined; Loum's zone events aren't listed.</summary>
    public IReadOnlyList<HookEventShape> Events { get; }

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static EffectShape Effect<T>()
        where T : struct, IEffectData<T> => T.Shape;

    /// <summary>The event <paramref name="name"/>, published as <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static HookEventShape Event<T>(string name)
        where T : unmanaged, IHookEvent => new HookEventShape<T>(name);

    /// <summary>The sections, in order of their keys once combined.</summary>
    public IReadOnlyList<SectionShape> Sections { get; }

    /// <summary>The traits declared in C#, in order of their keys once combined.</summary>
    public IReadOnlyList<TraitShape> TraitShapes { get; }

    /// <summary>
    /// The entry types of the sections a quota names (decision 502), in a section's, a trait's or an effect's fields or
    /// in a block's at any depth (decision 501): <c>any</c> is reserved in them. Looked up only (D2).
    /// </summary>
    internal HashSet<Type> QuotaSections()
    {
        var named = new HashSet<Type>();
        foreach (var section in Sections)
            Add(section.Fields);
        foreach (var trait in TraitShapes)
            Add(trait.Fields);
        foreach (var effect in Effects)
            Add(effect.Fields);
        return named;

        // A block can't hold itself (C#'s CS0523), so this ends.
        void Add(IReadOnlyList<FieldShape> fields)
        {
            foreach (var field in fields)
            {
                if (field is { IsQuota: true, Target: { } section })
                    named.Add(section);
                else if (field.Inner is { } block)
                    Add(block.Fields);
            }
        }
    }

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static SectionShape Section<T>()
        where T : struct, ISectionData<T> => T.Shape;

    /// <summary>The shape of <typeparamref name="T"/>, for the generated list.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static TraitShape Trait<T>()
        where T : struct, ITraitData<T> => T.Shape;

    /// <summary>
    /// The declarations of several assemblies together, in order of their keys.
    /// </summary>
    /// <exception cref="ArgumentException">Two declarations share a key: each key is declared once.</exception>
    public static DataShapes Combine(params DataShapes[] parts)
    {
        List<SectionShape> sections = [.. parts.AsValueEnumerable().SelectMany(part => part.Sections)];
        List<TraitShape> traits = [.. parts.AsValueEnumerable().SelectMany(part => part.TraitShapes)];
        List<EffectShape> effects = [.. parts.AsValueEnumerable().SelectMany(part => part.Effects)];
        List<HookEventShape> events = [.. parts.AsValueEnumerable().SelectMany(part => part.Events)];
        effects.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Verb, b.Verb) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        events.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Name, b.Name) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        // By key, then type: two declarations of one key are named in the same order every time (D5).
        sections.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Key, b.Key) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        traits.Sort(
            static (a, b) =>
                string.CompareOrdinal(a.Key, b.Key) is var order and not 0
                    ? order
                    : string.CompareOrdinal(a.Type.FullName, b.Type.FullName)
        );
        for (var i = 1; i < sections.Count; i++)
        {
            if (sections[i].Key == sections[i - 1].Key)
            {
                throw new ArgumentException(
                    $"The section `{sections[i].Key}` is declared by both {sections[i - 1].Type} and {sections[i].Type}: declare each key once.",
                    nameof(parts)
                );
            }
        }

        // Decision 208: a scope word names one section.
        for (var i = 0; i < sections.Count; i++)
        {
            for (var j = i + 1; j < sections.Count; j++)
            {
                if (sections[i].Scope is { } scope && sections[j].Scope == scope)
                {
                    throw new ArgumentException(
                        $"The scope `{scope}` names both `{sections[i].Key}` and `{sections[j].Key}`: each scope word names one section.",
                        nameof(parts)
                    );
                }
            }
        }

        for (var i = 1; i < traits.Count; i++)
        {
            if (traits[i].Key == traits[i - 1].Key)
            {
                throw new ArgumentException(
                    $"The trait `{traits[i].Key}` is declared by both {traits[i - 1].Type} and {traits[i].Type}: declare each key once.",
                    nameof(parts)
                );
            }
        }

        for (var i = 1; i < events.Count; i++)
        {
            if (events[i].Name == events[i - 1].Name)
            {
                throw new ArgumentException(
                    $"The event `{events[i].Name}` is declared by both {events[i - 1].Type} and {events[i].Type}: declare each name once.",
                    nameof(parts)
                );
            }
        }
        // Decision 399: a save's table has one line for a key, so a section, a keyed trait and an event's
        // hook share none; a one-block section's key is in no name. Looked up only (D2).
        var lines = sections
            .AsValueEnumerable()
            .Where(static s => !s.Single)
            .ToDictionary(static s => s.Key, static s => s.Type);
        void TakeLine(string key, Type type)
        {
            if (!lines.TryAdd(key, type))
            {
                throw new ArgumentException(
                    $"`{key}` is declared by both {lines[key]} and {type}: a save's table has one line for a key (decision 399), so declare each key once.",
                    nameof(parts)
                );
            }
        }
        foreach (var trait in traits)
        {
            if (trait.KeyedBy is not null)
                TakeLine(trait.Key, trait.Type);
        }
        foreach (var hook in events)
            TakeLine($"{Hook.Prefix}{hook.Name}", hook.Type);

        // Decision 341: a verb's forms are told apart by their fields: two that some keys would both
        // match, each one's required fields all among the other's, can't be.
        for (var i = 0; i < effects.Count; i++)
        {
            for (var j = i + 1; j < effects.Count && effects[j].Verb == effects[i].Verb; j++)
            {
                if (Overlap(effects[i], effects[j]) && Overlap(effects[j], effects[i]))
                {
                    throw new ArgumentException(
                        $"`{effects[i].Verb}`'s forms {effects[i].Type} and {effects[j].Type} take the same fields: the loader couldn't tell them apart (decision 341).",
                        nameof(parts)
                    );
                }
            }
        }
        return new DataShapes(sections, traits, effects, events);
    }

    // True when every required field of `form` is a field of `other`.
    private static bool Overlap(EffectShape form, EffectShape other)
    {
        foreach (var field in form.Fields)
        {
            if (
                field.Required
                && !field
                    .Names.AsValueEnumerable()
                    .Any(n => other.Fields.AsValueEnumerable().Any(f => f.Names.AsValueEnumerable().Contains(n)))
            )
            {
                return false;
            }
        }
        return true;
    }
}

/// <summary>
/// The shape of one block's struct (decision 501): its fields, and the fields a value of it writes, a bit each in its
/// fields' order, kept in the value itself (a hidden field the generator adds) so a block written in part at two levels
/// merges field by field (decision 292). Built by generated code only.
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public sealed class BlockShape<T>
    where T : struct, IBlockData<T>
{
    /// <summary>The block's <paramref name="fields"/>, with the generated accessors of the bits a value writes.</summary>
    /// <param name="fields">Its fields, at most 64 (decision 292).</param>
    /// <param name="written">Reads the fields a value writes, a bit each.</param>
    /// <param name="setWritten">Sets them.</param>
    /// <exception cref="ArgumentException">More than 64 fields.</exception>
    public BlockShape(IReadOnlyList<FieldShape<T>> fields, Getter<T, ulong> written, Setter<T, ulong> setWritten)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(setWritten);
        if (fields.Count > SectionShape.MaxFields)
        {
            throw new ArgumentException(
                $"`{typeof(T).Name}` has {fields.Count} fields: a block holds at most {SectionShape.MaxFields}, a bit each (decision 292).",
                nameof(fields)
            );
        }
        Fields = fields;
        Written = written;
        SetWritten = setWritten;
    }

    /// <summary>The block's fields, in the order a value's bits are.</summary>
    internal IReadOnlyList<FieldShape<T>> Fields { get; }

    /// <summary>Reads the fields a value writes, a bit each in <see cref="Fields"/>' order.</summary>
    internal Getter<T, ulong> Written { get; }

    /// <summary>Sets the fields a value writes, a bit each in <see cref="Fields"/>' order.</summary>
    internal Setter<T, ulong> SetWritten { get; }
}

/// <summary>What the bake's generated code gives a block with (decision 501).</summary>
[EditorBrowsable(EditorBrowsableState.Never)]
public static class BlockShape
{
    /// <summary>
    /// <paramref name="block"/>, writing the fields <paramref name="written"/> says, a bit each: how the bake gives a
    /// block (decision 114), so the builder merges it as the load does (decision 292).
    /// </summary>
    public static T With<T>(T block, ulong written)
        where T : struct, IBlockData<T>
    {
        T.Shape.SetWritten(ref block, written);
        return block;
    }
}
