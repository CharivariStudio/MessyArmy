using Microsoft.CodeAnalysis;

namespace Loum.Generators.Data;

/// <summary>
/// The data generator's errors (LOUM1201 and up): each says what's wrong and what to do; listed in
/// AnalyzerReleases.Unshipped.md.
/// </summary>
internal static class Diagnostics
{
    private const string Category = "Loum.Data";

    public static readonly DiagnosticDescriptor NotPartial = new(
        "LOUM1201",
        "A data declaration is a partial struct",
        "{0} is a [Section] or a [Word]: make it a partial struct (not a record), so the generator can add its field list",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Placement = new(
        "LOUM1202",
        "A data declaration is a top-level, non-generic, public struct",
        "{0} is nested, generic, not public or file-local: declare it public at the top of a namespace, so the baked content in another assembly can name it (decision 114)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor Name = new(
        "LOUM1203",
        "A data declaration is named after its key",
        "{0} declares `{1}`: name it {2}, the key in PascalCase and singular plus Entry for a section, Settings for a one-block section, Data for a word (decision 91)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadKey = new(
        "LOUM1204",
        "A data key is snake_case",
        "`{0}` isn't a data key: write it in snake_case, lowercase letters and digits joined by `_`",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SameKey = new(
        "LOUM1205",
        "A data key is declared once",
        "`{0}` is declared by both {1} and {2}: declare each key once",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor FieldType = new(
        "LOUM1206",
        "A data field has a type the reader knows",
        "{0}.{1}: a data field is a long with [Count] or [Percent], a Rate with [Rate], an Id<…>, an IdMap<…, long> (with [Count] for its bounds), a Stat, a NameMap with [Count] or [Percent], or Traits, each one nullable when optional, with at most one unit attribute",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoUnit = new(
        "LOUM1207",
        "A data number says its unit",
        "{0}.{1} is a number: say its unit with [Count] or [Percent] (a Rate with [Rate(UnitKind.…)])",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotASection = new(
        "LOUM1208",
        "An id points to a section of entries",
        "{0} names {1}, which isn't a [Section] of entries: an id, an IdMap or a word's On names a section's Entry type",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ChainOrTraits = new(
        "LOUM1209",
        "Is and Traits are an entry's chain and words",
        "{0}.{1}: the chain is a field named Is of type Id<…>, the words a field named Traits of type Words, both only in a section of entries (decision 96)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NoSections = new(
        "LOUM1210",
        "A word names its sections",
        "{0} is a [Word] with no section: name where it may appear, On = [typeof(UnitEntry)] (decision 95)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor CheckSignature = new(
        "LOUM1211",
        "A data check has the generator's signature",
        "{0}.Check: an entry of a section checks itself with `static void Check(in {0} entry, Id<{0}> self, DataCheck check)` (decision 94); a word or a one-block section has none yet",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor NotAField = new(
        "LOUM1212",
        "Data is held in public fields",
        "{0}.{1} isn't a public, writable field: the reader fills public instance fields that aren't readonly; make it one, or move it out of the data struct",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor KeyTaken = new(
        "LOUM1213",
        "A data field has a key of its own",
        "{0}.{1} would be read from `{2}`, which is {3} key: rename the field",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SingleSpawns = new(
        "LOUM1214",
        "Only a section of entries spawns",
        "{0} is a one-block section: Spawns is for a section of entries that are things in the world (decision 109)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BakeSignature = new(
        "LOUM1215",
        "A word's Bake has the generator's signature",
        "{0}.Bake: a word bakes itself with `static void Bake(in {0} data, WordBake bake)` (decision 104); a section has none",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor SpawnsByHand = new(
        "LOUM1216",
        "A section spawns through its attribute",
        "{0} implements ISpawnData itself: write [Section(..., Spawns = true)] instead, so whether a section spawns is said in one place (decision 109)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BakedKey = new(
        "LOUM1217",
        "A section leaves the bake its class's name",
        "{0} declares `baked_content`: its handles would be a class BakedContent, the bake's own (decision 129); pick another key",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor ReservedWord = new(
        "LOUM1219",
        "A word isn't named include, look, modifiers or while",
        "{0} declares the word `{1}`: `include` lists a block's named traits, `modifiers` its modifiers, `while` its conditional traits and `look` is an entry's (decisions 152, 167 and 196), so no word takes these names",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor BadScope = new(
        "LOUM1220",
        "A section's scope word is a snake_case word of its own",
        "{0} names its scope `{1}`: a scope word is snake_case, not `self`, `type` or `camp` (Loum's, decision 205), and names a section of entries, not a one-block one (decision 208)",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor TooManyFields = new(
        "LOUM1221",
        "A section or a word declares at most 64 fields",
        "{0} declares {1} fields: at most 64, each value marking the ones it writes in one 64-bit word so a value written in part merges field by field (decision 292); split it",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );

    public static readonly DiagnosticDescriptor StatsUnkeyed = new(
        "LOUM1218",
        "A word of stats is keyed",
        "{0} says Stats but holds one value: each stat is a key of its word, named `word.key` (decision 160); give it a KeyedBy",
        Category,
        DiagnosticSeverity.Error,
        isEnabledByDefault: true
    );
}
