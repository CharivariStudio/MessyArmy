using Loum.Ecs;

namespace Loum.Core;

/// <summary>
/// What a save of a sim holds, by name, independent of any file (decisions 376, 387, 391 and 392): every
/// saved component's and event kind's fields, every random stream and event reader by its system, and
/// the names that say what a number in a value means, so a save survives a data edit and reads as text
/// on any version. Built once when asked, from what the sim's build fixed: the same data and systems
/// give the same description.
/// </summary>
internal sealed record SaveDescription
{
    /// <summary>Every component a save holds, typed or of words, by name; a <see cref="ComponentKind.Derived"/> or a shared fixed one never.</summary>
    public required IReadOnlyList<SavedLayout> Components { get; init; }

    /// <summary>Every event kind the sim streams, by name (decision 392).</summary>
    public required IReadOnlyList<SavedLayout> Events { get; init; }

    /// <summary>Each random stream's system, by its type's full name (decision 62), in the order added.</summary>
    public required IReadOnlyList<string> Streams { get; init; }

    /// <summary>Each event reader: its system, by its type's full name, and the kind it reads (decision 162), in the order made.</summary>
    public required IReadOnlyList<(string System, string Kind)> Readers { get; init; }

    /// <summary>Each gauge's stat and zones' names, by its place (decision 392): what a <see cref="SavedKind.Gauge"/> and a <see cref="SavedKind.Zone"/> mean.</summary>
    public required IReadOnlyList<SavedGauge> Gauges { get; init; }

    /// <summary>Each effect's identity, by its number (decision 398): what a <see cref="SavedKind.Effect"/> means.</summary>
    public required IReadOnlyList<SavedText> Effects { get; init; }

    /// <summary>Each section's entries and keyed trait's keys, by place: what a <see cref="SavedKind.Ref"/> means.</summary>
    public required IReadOnlyList<SavedKeys> Keys { get; init; }

    /// <summary>
    /// What may be named in a value or as a pair's target with no <see cref="SimId"/> (decision 392): each
    /// entity the build made, the sim's own among them, by a name a data edit moves only if it changes that entity.
    /// </summary>
    public required IReadOnlyList<(Entity Entity, SavedText Name)> Entities { get; init; }

    /// <summary>
    /// What play invented, written out in full under a <c>play:</c> prefix (decision 393). Nothing invents
    /// yet: the code filling it comes with the first generator.
    /// </summary>
    public required IReadOnlyList<string> Invented { get; init; }

    /// <summary>Every name that can have a twin, with the block writing it: twins are of one block, and two blocks reading alike a collision (decision 391).</summary>
    public required IReadOnlyList<SavedName> Written { get; init; }

    /// <summary>Every tag, by its name, in that order: what a group's tags are numbers into (decision 392).</summary>
    public required IReadOnlyList<string> Tags { get; init; }

    /// <summary>Every named relationship, by its name, in that order: what a group's relationships are numbers into (decision 392).</summary>
    public required IReadOnlyList<string> Relationships { get; init; }

    /// <summary>The code's own words the names read through, one to a line (decision 399): what the schema snapshot pins, no data edit moving them.</summary>
    public required IReadOnlyList<string> CodeWords { get; init; }

    /// <summary>
    /// The table of keys every name here reads through (decision 399): a rename changes one line, however
    /// many names use it, and nothing parses a name. By line number; which number is this build's, a save
    /// holding its own.
    /// </summary>
    public required IReadOnlyList<SavedKey> KeyTable { get; init; }
}

/// <summary>A name that can have a twin, and where it came from (decision 391).</summary>
/// <param name="Name">The name as it's saved, a twin's with its number.</param>
/// <param name="Block">The block writing it, as nothing but the data's own places can say it: two blocks never share one.</param>
internal sealed record SavedName(SavedText Name, string Block);

/// <summary>Gives each name its number among what reads alike, and keeps what it gave.</summary>
internal sealed class SavedNameBook
{
    private readonly SavedKeyTable _table;
    private readonly Dictionary<string, int> _alike = new(StringComparer.Ordinal); // looked up only (D2)
    private readonly List<SavedName> _all = [];

    /// <param name="table">The table its names' holes are lines of.</param>
    public SavedNameBook(SavedKeyTable table) => _table = table;

    /// <summary>Every name given so far, in that order.</summary>
    public IReadOnlyList<SavedName> All => _all;

    /// <summary>The name <paramref name="alike"/>, written by <paramref name="block"/>: the second and later of what reads alike are numbered <c>#1</c>, <c>#2</c>.</summary>
    public SavedText Add(SavedText alike, string block)
    {
        var whole = alike.Alike(_table.Keys);
        var twin = _alike.GetValueOrDefault(whole);
        _alike[whole] = twin + 1;
        var name = alike.WithTwin(twin);
        _all.Add(new SavedName(name, block));
        return name;
    }
}

/// <summary>A gauge in a save (decision 392): its stat's key and its zones' names, by place.</summary>
/// <param name="Stat">Its stat: <c>traits.hunger.value</c>.</param>
/// <param name="Zones">Its zones, in their order.</param>
internal sealed record SavedGauge(SavedText Stat, IReadOnlyList<SavedText> Zones);

/// <summary>The keys a <see cref="SavedKind.Ref"/> to one data struct points among (decision 394).</summary>
/// <param name="Target">The data struct, by full name, as a field's <see cref="SavedField.Target"/> says it.</param>
/// <param name="Keys">Each entry's or key's name, by place.</param>
internal sealed record SavedKeys(string Target, IReadOnlyList<SavedText> Keys);
