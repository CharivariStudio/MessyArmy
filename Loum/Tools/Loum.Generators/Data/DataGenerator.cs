using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Loum.Generators.Components;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Data;

/// <summary>
/// Writes, for each struct marked [SectionData] or [TraitData], its field list (decision 88), the
/// assembly's <c>LoumData.Shapes</c> listing them in order of full name (decision 89), and its
/// <c>LoumGame.Definition</c>, the shapes with the assembly's components (decision 111). It checks
/// what the reader relies on: the type named after its key (decision 91), each field a kind the
/// reader knows, optional when nullable (decision 90), <c>Is</c> and <c>Traits</c> (decision 96),
/// a trait's sections (decision 95), an entry's or a one-block section's <c>Check</c> (decision 94), a trait's <c>Bake</c>
/// (decision 104), a section that spawns (decision 109). A declaration that breaks a rule is an
/// error on it, and is left out. A [BlockData] struct (decision 501) gets its field list too, and a
/// hidden field keeping the fields a value writes; it's no section or trait, so it isn't listed.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class DataGenerator : IIncrementalGenerator
{
    private const string Ns = "global::Loum.Authoring.";
    private const string SectionDataAttribute = "Loum.Authoring.SectionDataAttribute";
    private const string TraitDataAttribute = "Loum.Authoring.TraitDataAttribute";
    private const string EffectDataAttribute = "Loum.Authoring.EffectDataAttribute";
    private const string HookEventAttribute = "Loum.Authoring.HookEventAttribute";
    private const string BlockDataAttribute = "Loum.Authoring.BlockDataAttribute";

    // The hidden field a block keeps the fields a value writes in (decision 501).
    private const string WrittenField = "__LoumWritten";

    // What a declaration declares: a section, a trait, an effect's form (decision 341), an event (decision 342) or a
    // block (decision 501).
    private enum Mark
    {
        Section,
        Trait,
        Effect,
        Event,
        Block,
    }

    /// <summary>A data key's form, snake_case (decision 131): the data's, and a job's key in <c>[Job]</c> (decision 512).</summary>
    internal static readonly Regex KeyPattern = new(@"\A[a-z][a-z0-9]*(_[a-z0-9]+)*\z"); // \z: `$` lets a final line break through

    /// <summary>Sets up the pipeline: the marked structs, then their files and the assembly's list.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var sections = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                SectionDataAttribute,
                static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (attributed, token) => Describe(attributed, Mark.Section, token)
            )
            .Collect();
        var traits = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                TraitDataAttribute,
                static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (attributed, token) => Describe(attributed, Mark.Trait, token)
            )
            .Collect();
        var effects = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                EffectDataAttribute,
                static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (attributed, token) => Describe(attributed, Mark.Effect, token)
            )
            .Collect();
        var events = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                HookEventAttribute,
                static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (attributed, token) => Describe(attributed, Mark.Event, token)
            )
            .Collect();
        var blocks = context
            .SyntaxProvider.ForAttributeWithMetadataName(
                BlockDataAttribute,
                static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                static (attributed, token) => Describe(attributed, Mark.Block, token)
            )
            .Collect();
        var found = sections
            .Combine(traits)
            .Select(static (pair, _) => pair.Left.AddRange(pair.Right))
            .Combine(effects)
            .Select(static (pair, _) => pair.Left.AddRange(pair.Right))
            .Combine(events)
            .Select(static (pair, _) => pair.Left.AddRange(pair.Right))
            .Combine(blocks)
            .Select(static (pair, _) => pair.Left.AddRange(pair.Right));

        var assembly = context.CompilationProvider.Select(
            static (compilation, _) =>
                new Target(
                    compilation.AssemblyName ?? "",
                    compilation.Assembly.GetTypeByMetadataName("Loum.Ecs.World") != null
                )
        );

        context.RegisterSourceOutput(
            found.Combine(assembly),
            static (output, input) => Emit(output, input.Left, input.Right)
        );
    }

    // Plain values only (G1): a symbol or a Location would keep the whole compilation in the cache.
    private sealed record Declaration(
        string FullName,
        string Display,
        string Namespace,
        string Name,
        Mark Kind,
        string Key,
        bool Single,
        bool Spawns,
        string? KeyedBy,
        bool Lines,
        string? Sharing,
        string? Scope,
        EquatableArray<string> On,
        EquatableArray<string> Fields,
        bool HasCheck,
        bool HasBake,
        Place Place,
        EquatableArray<Problem> Problems
    )
    {
        public bool IsTrait => Kind == Mark.Trait;

        // Decision 513: a trait the game's code reads from the data itself, never baked.
        public bool ReadByGame { get; init; }
    }

    private sealed record Problem(string Id, EquatableArray<string> Arguments, Place Place);

    private sealed record Target(string AssemblyName, bool IsEngine);

    private sealed record Place(string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public Location ToLocation() => Location.Create(Path, Span, Lines);

        public static Place Of(SyntaxToken token, CancellationToken cancel) =>
            new(
                token.SyntaxTree?.FilePath ?? "",
                token.Span,
                token.SyntaxTree?.GetLineSpan(token.Span, cancel).Span ?? default
            );

        public static Place Of(ISymbol symbol, Place fallback, CancellationToken cancel)
        {
            var location = symbol.Locations.FirstOrDefault(l => l.IsInSource);
            if (location?.SourceTree is not { } tree)
                return fallback;
            return new Place(tree.FilePath, location.SourceSpan, tree.GetLineSpan(location.SourceSpan, cancel).Span);
        }
    }

    private static Declaration Describe(GeneratorAttributeSyntaxContext attributed, Mark mark, CancellationToken token)
    {
        var isTrait = mark == Mark.Trait;
        var isSection = mark == Mark.Section;
        token.ThrowIfCancellationRequested();
        var type = (INamedTypeSymbol)attributed.TargetSymbol;
        var full = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        var display = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var identifier = attributed.TargetNode is TypeDeclarationSyntax declaration ? declaration.Identifier : default;
        var place = Place.Of(identifier, token);
        var problems = new List<Problem>();
        void Report(DiagnosticDescriptor descriptor, Place at, params string[] arguments) =>
            problems.Add(new Problem(descriptor.Id, new EquatableArray<string>(arguments.ToImmutableArray()), at));

        var attribute = attributed.Attributes[0];
        var key = attribute.ConstructorArguments.FirstOrDefault().Value as string ?? "";
        bool single = false,
            spawns = false,
            lines = false;
        string? keyedBy = null;
        string? scope = null;
        string? sharing = null;
        var readByGame = false;
        var on = new List<INamedTypeSymbol>();
        foreach (var named in attribute.NamedArguments)
        {
            if (named.Key == "Single" && named.Value.Value is bool value)
                single = value;
            else if (named.Key == "Spawns" && named.Value.Value is bool spawning)
                spawns = spawning;
            else if (named.Key == "KeyedBy")
                keyedBy = named.Value.Value as string;
            else if (named.Key == "Lines" && named.Value.Value is bool listed)
                lines = listed;
            else if (named.Key == "Sharing")
                sharing = EnumMember(named.Value);
            else if (named.Key == "ReadByGame" && named.Value.Value is bool read)
                readByGame = read;
            else if (named.Key == "Scope")
                scope = named.Value.Value as string;
            else if (named.Key == "On" && !named.Value.IsNull)
                on.AddRange(named.Value.Values.Select(v => v.Value).OfType<INamedTypeSymbol>());
        }

        var partial = type.DeclaringSyntaxReferences.All(reference =>
            reference.GetSyntax(token) is StructDeclarationSyntax syntax
            && syntax.Modifiers.Any(SyntaxKind.PartialKeyword)
        );
        if (!partial && mark != Mark.Event) // an event's struct is listed, never added to
            Report(Diagnostics.NotPartial, place, display);
        if (
            type.ContainingType != null
            || type.IsGenericType
            || type.IsFileLocal
            || type.DeclaredAccessibility != Accessibility.Public
        )
        {
            Report(Diagnostics.Placement, place, display);
        }

        if (mark != Mark.Block && !KeyPattern.IsMatch(key)) // a block has no key: its field's is its (decision 501)
        {
            Report(Diagnostics.BadKey, place, key);
        }
        else if (
            mark is Mark.Section or Mark.Trait
            && ExpectedName(key, isTrait, single) is var expected
            && type.Name != expected
        )
        {
            Report(Diagnostics.Name, place, display, key, expected);
        }
        if (mark == Mark.Event)
        {
            if (key.StartsWith("enter_", StringComparison.Ordinal) || key.StartsWith("exit_", StringComparison.Ordinal))
            {
                Report(Diagnostics.ZoneEventName, place, display, key);
            }
            if (
                !type.AllInterfaces.Any(i =>
                    i.Name == "IHookEvent" && i.ContainingNamespace?.ToDisplayString() == "Loum.Authoring"
                )
            )
            {
                Report(Diagnostics.NotHookEvent, place, display);
            }
            if (!type.IsUnmanagedType)
                Report(Diagnostics.ManagedEvent, place, display);
        }

        // Decision 129: the handles of a section of entries are a class beside BakedContent.
        if (isSection && !single && key is "baked_content" or "stats")
            Report(Diagnostics.BakedKey, place, display, key, key == "stats" ? "Stats" : "BakedContent");
        if (spawns && single)
            Report(Diagnostics.SingleSpawns, place, display);
        // Decision 208: a scope word names a level of a chain, so a section of entries; Loum's own aren't taken.
        if (scope is not null && (single || !KeyPattern.IsMatch(scope) || scope is "self" or "type" or "camp"))
            Report(Diagnostics.BadScope, place, display, scope);
        // Spawning is the attribute's to say (decision 109): ISpawnData written by hand would let a
        // template be spawned with no Spawns anywhere.
        if (
            isSection
            && !spawns
            && type.AllInterfaces.Any(i =>
                i.Name == "ISpawnData" && i.ContainingNamespace?.ToDisplayString() == "Loum.Authoring"
            )
        )
        {
            Report(Diagnostics.SpawnsByHand, place, display);
        }

        // Loum's own traits written in any block (`modifiers`, decision 318) name no section; a game's do.
        var loums =
            !type.ContainingNamespace.IsGlobalNamespace
            && type.ContainingNamespace.ToDisplayString() == "Loum.Authoring";
        if (isTrait && on.Count == 0 && !loums)
            Report(Diagnostics.NoSections, place, display);
        if (isTrait && (key is "include" or "look" or "while" || key == "modifiers" && !loums))
            Report(Diagnostics.ReservedTrait, place, display, key);
        if (lines && keyedBy is not null)
            Report(Diagnostics.LinesKeyed, place, display);
        foreach (var section in on)
        {
            if (!IsEntrySection(section))
                Report(Diagnostics.NotASection, place, $"{display}'s On", section.Name);
        }

        var hasCheck = false;
        foreach (var method in type.GetMembers("Check").OfType<IMethodSymbol>())
        {
            // A one-block section's check has no id: nothing points at it, and it's written once (#156).
            if (isSection && (single ? IsBlockCheck(method, type) : IsCheck(method, type)))
                hasCheck = true;
            else
                Report(Diagnostics.CheckSignature, Place.Of(method, place, token), display);
        }

        var hasBake = false;
        foreach (var method in type.GetMembers("Bake").OfType<IMethodSymbol>())
        {
            if (isTrait && IsBake(method, type))
                hasBake = true;
            else
                Report(Diagnostics.BakeSignature, Place.Of(method, place, token), display);
        }

        // Decision 326: a line trait's lines reach the sim through trait bits, never a Bake.
        if (lines && hasBake)
            Report(Diagnostics.LineBake, place, display);

        var fields = new List<string>();
        var keys = new Dictionary<string, string>(); // a field's data key → its member, to find two on one key
        // An event's fields are its own, read by its effects' systems, never by the loader.
        foreach (var member in mark == Mark.Event ? [] : type.GetMembers())
        {
            if (member.IsStatic || member.IsImplicitlyDeclared)
                continue;
            var at = Place.Of(member, place, token);
            if (member is IPropertySymbol property && IsAutoProperty(property, token))
            {
                Report(Diagnostics.NotAField, at, display, member.Name);
                continue;
            }
            if (member is not IFieldSymbol field || field.IsConst)
                continue;
            if (field.DeclaredAccessibility != Accessibility.Public || field.IsReadOnly)
            {
                Report(Diagnostics.NotAField, at, display, member.Name);
                continue;
            }
            // A choice is written with its keys, its enum's members (decision 324); any other field with its name.
            var fieldKeys = ChoiceKeys(field.Type) ?? [Snake(field.Name)];
            if (mark == Mark.Effect && fieldKeys.FirstOrDefault(static k => k is "scope" or "chance") is { } every)
            {
                Report(Diagnostics.EffectReserved, at, display, field.Name, every);
                continue;
            }
            var taken = fieldKeys.FirstOrDefault(k =>
                isSection && !single && k is "look" or "look_schema" || keys.ContainsKey(k)
            );
            if (taken is not null)
            {
                Report(
                    Diagnostics.KeyTaken,
                    at,
                    display,
                    field.Name,
                    taken,
                    keys.TryGetValue(taken, out var other) ? $"{other}'s" : "an entry's look"
                );
                continue;
            }
            foreach (var fieldKey in fieldKeys)
                keys.Add(fieldKey, field.Name);
            // Decision 318: a scalar line is the short form of the first field, so that field takes one.
            if (lines && fields.Count == 0 && !ShortForm(field.Type))
                Report(Diagnostics.LineFirstField, at, display, field.Name);
            // An effect reads as a line does (decision 341): a required stat naming nothing leaves it out.
            var asLine = lines || mark == Mark.Effect;
            var traitLike = isTrait || mark is Mark.Effect or Mark.Block; // a block holds no chain nor traits (decision 501)
            var code = FieldCode(
                field,
                full,
                traitLike,
                single,
                asLine,
                mark == Mark.Effect,
                out var problem,
                out var target
            );
            if (code is not null)
                fields.Add(code);
            else if (target is not null)
                Report(problem!, at, $"{display}.{field.Name}", target); // !: set whenever there's no code
            else
                Report(problem!, at, display, field.Name); // !: set whenever there's no code
        }
        // Decision 292: the reader marks a value's written fields in one 64-bit word (SectionShape.MaxFields).
        if (keys.Count > 64)
            Report(Diagnostics.TooManyFields, place, display, keys.Count.ToString(CultureInfo.InvariantCulture));

        return new Declaration(
            full,
            display,
            type.ContainingNamespace.IsGlobalNamespace ? "" : type.ContainingNamespace.ToDisplayString(),
            type.Name,
            mark,
            key,
            single,
            spawns,
            keyedBy,
            lines,
            sharing is null or "NotYet" ? null : sharing,
            scope,
            new EquatableArray<string>([
                .. on.Select(s => s.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)),
            ]),
            new EquatableArray<string>([.. fields]),
            hasCheck,
            hasBake,
            place,
            new EquatableArray<Problem>([.. problems])
        )
        {
            ReadByGame = readByGame,
        };
    }

    // `{ get; set; }`: data the reader would never fill. Roslyn hides the backing field, so it's read
    // from the syntax: accessors with no body.
    private static bool IsAutoProperty(IPropertySymbol property, CancellationToken token) =>
        property.DeclaringSyntaxReferences.Any(reference =>
            reference.GetSyntax(token) is PropertyDeclarationSyntax { AccessorList: { } accessors }
            && accessors.Accessors.All(accessor => accessor.Body is null && accessor.ExpressionBody is null)
        );

    private static bool IsEntrySection(INamedTypeSymbol type) =>
        type.GetAttributes().FirstOrDefault(a => a.AttributeClass?.ToDisplayString() == SectionDataAttribute)
            is { } attribute
        && !attribute.NamedArguments.Any(named => named.Key == "Single" && named.Value.Value is true);

    // static void Check(in T entry, Id<T> self, DataCheck check)
    private static bool IsCheck(IMethodSymbol method, INamedTypeSymbol type) =>
        method.IsStatic
        && method.ReturnsVoid
        && !method.IsGenericMethod
        && method.Parameters.Length == 3
        && method.Parameters[0].RefKind == RefKind.In
        && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type)
        && method.Parameters[1].RefKind == RefKind.None
        && method.Parameters[1].Type is INamedTypeSymbol { Name: "Id" } id
        && id.ContainingNamespace.ToDisplayString() == "Loum.Authoring"
        && SymbolEqualityComparer.Default.Equals(id.TypeArguments[0], type)
        && method.Parameters[2].RefKind == RefKind.None
        && method.Parameters[2].Type.ToDisplayString() == "Loum.Authoring.DataCheck";

    // static void Check(in T block, DataCheck check), a one-block section's
    private static bool IsBlockCheck(IMethodSymbol method, INamedTypeSymbol type) =>
        method.IsStatic
        && method.ReturnsVoid
        && !method.IsGenericMethod
        && method.Parameters.Length == 2
        && method.Parameters[0].RefKind == RefKind.In
        && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type)
        && method.Parameters[1].RefKind == RefKind.None
        && method.Parameters[1].Type.ToDisplayString() == "Loum.Authoring.DataCheck";

    // static void Bake(in T data, TraitBake bake)
    private static bool IsBake(IMethodSymbol method, INamedTypeSymbol type) =>
        method.IsStatic
        && method.ReturnsVoid
        && !method.IsGenericMethod
        && method.Parameters.Length == 2
        && method.Parameters[0].RefKind == RefKind.In
        && SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, type)
        && method.Parameters[1].RefKind == RefKind.None
        && method.Parameters[1].Type.ToDisplayString() == "Loum.Authoring.TraitBake";

    /// <summary>The factory call that builds one field's shape, or null with the rule it breaks.</summary>
    /// <param name="target">For an id pointing outside the sections, the type it names, for the message.</param>
    private static string? FieldCode(
        IFieldSymbol field,
        string owner,
        bool isTrait,
        bool single,
        bool lines,
        bool effect,
        out DiagnosticDescriptor? problem,
        out string? target
    )
    {
        problem = Diagnostics.FieldType;
        target = null;
        var type = field.Type;
        var required = true;
        if (type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            type = nullable.TypeArguments[0];
            required = false;
        }
        else if (type.IsReferenceType && field.NullableAnnotation == NullableAnnotation.Annotated)
        {
            type = type.WithNullableAnnotation(NullableAnnotation.NotAnnotated); // Id<T>?, IdList<T>?, IdMap<…>? and IdQuota<T>? (decision 103)
            required = false;
        }
        var units = field
            .GetAttributes()
            .Where(a =>
                a.AttributeClass?.ContainingNamespace?.ToDisplayString() == "Loum.Authoring"
                && a.AttributeClass.Name
                    is "CountAttribute"
                        or "PercentAttribute"
                        or "DecimalAttribute"
                        or "SpeedAttribute"
                        or "TilesAttribute"
                        or "RateAttribute"
            )
            .ToList();
        if (units.Count > 1)
            return null;
        var unit = units.FirstOrDefault();
        var name = Snake(field.Name);
        var member = field.Name;
        var req = required ? "true" : "false";
        string Set(string valueType) => $"static (ref {owner} d, {valueType} v) => d.{member} = v";
        string Get() => $"static (in {owner} d) => d.{member}"; // read back for the dump and the bake (decisions 114, 119)

        // An effect holds no block of traits: its `Traits` is a field as any, `add: { traits: [riot] }` (decision 249).
        if (
            field.Name == "Is" && !(type is INamedTypeSymbol { Name: "Id" } && !isTrait && !single)
            || !effect
                && field.Name is "Traits" or "Shared"
                && !(IsAuthoring(type, "TraitBlock") && !isTrait && !single)
            || (effect || field.Name is not ("Traits" or "Shared")) && IsAuthoring(type, "TraitBlock")
            || field.Name == "Shared" && !HasTraits(field.ContainingType)
        )
        {
            problem = Diagnostics.ChainOrTraits;
            return null;
        }

        if (type.SpecialType == SpecialType.System_Int64)
        {
            if (unit is null)
            {
                problem = Diagnostics.NoUnit;
                return null;
            }
            var kind = unit.AttributeClass!.Name switch // !: matched by name above
            {
                "CountAttribute" => "Integer",
                "PercentAttribute" => "Percent",
                "DecimalAttribute" => "Decimal",
                "SpeedAttribute" => "TilesPerSecond",
                "TilesAttribute" => "Tiles",
                _ => null,
            };
            if (kind is null)
                return null;
            return $"{Ns}Field.Number<{owner}>(\"{name}\", \"{member}\", {Ns}UnitKind.{kind}, {req}, {Bounds(unit)}, {Set("long")}, {Get()})";
        }
        if (
            type is INamedTypeSymbol { Name: "Rate" } rate
            && rate.ContainingNamespace.ToDisplayString() == "Loum.Values"
        )
        {
            if (unit is null)
            {
                problem = Diagnostics.NoUnit;
                return null;
            }
            if (
                unit.AttributeClass!.Name != "RateAttribute" // !: matched by name above
                || EnumMember(unit.ConstructorArguments.FirstOrDefault()) is not { } kind
            )
            {
                return null;
            }

            return $"{Ns}Field.Rate<{owner}>(\"{name}\", \"{member}\", {Ns}UnitKind.{kind}, {req}, {Bounds(unit)}, {Set("global::Loum.Values.Rate")}, {Get()})";
        }
        // Decision 340: a number, or `{ min, max }` drawn each time, in its unit's terms.
        if (
            type is INamedTypeSymbol { Name: "Amount" } amount
            && amount.ContainingNamespace.ToDisplayString() == "Loum.Values"
        )
        {
            if (unit is null)
            {
                problem = Diagnostics.NoUnit;
                return null;
            }
            if (UnitKindOf(unit) is not { } kind)
                return null;
            return $"{Ns}Field.Amount<{owner}>(\"{name}\", \"{member}\", {Ns}UnitKind.{kind}, {req}, {Bounds(unit)}, {Set("global::Loum.Values.Amount")}, {Get()})";
        }
        // Decisions 437, 444 and 500: a footprint's tile, `[x, y]`, its rows of sub-tiles, its shapes, and a footprint
        // drawn as whole tiles; no unit, their bounds their own.
        if (
            type is INamedTypeSymbol { Name: "TileOffset" or "TileRows" or "Shapes" or "TileGrid" } tiles
            && tiles.ContainingNamespace.ToDisplayString() == "Loum.Values"
        )
        {
            return unit is null
                ? $"{Ns}Field.{tiles.Name}<{owner}>(\"{name}\", \"{member}\", {req}, {Set($"global::Loum.Values.{tiles.Name}")}, {Get()})"
                : null;
        }
        if (type is INamedTypeSymbol { Name: "Id", TypeArguments.Length: 1 } id && IsAuthoring(id, "Id"))
        {
            if (unit is not null)
                return null;
            if (id.TypeArguments[0] is not INamedTypeSymbol section || !IsEntrySection(section))
            {
                problem = Diagnostics.NotASection;
                target = id.TypeArguments[0].Name;
                return null;
            }
            var targetName = section.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var set = $"{Set($"{Ns}Id<{targetName}>")}, {Get()}";
            return member == "Is"
                ? $"{Ns}Field.Is<{owner}, {targetName}>({req}, {set})"
                : $"{Ns}Field.Id<{owner}, {targetName}>(\"{name}\", \"{member}\", {req}, {set})";
        }
        if (type is INamedTypeSymbol { Name: "IdList", TypeArguments.Length: 1 } list && IsAuthoring(list, "IdList"))
        {
            if (unit is not null)
                return null;
            if (list.TypeArguments[0] is not INamedTypeSymbol section || !IsEntrySection(section))
            {
                problem = Diagnostics.NotASection;
                target = list.TypeArguments[0].Name;
                return null;
            }
            var targetName = section.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return $"{Ns}Field.IdList<{owner}, {targetName}>(\"{name}\", \"{member}\", {req}, {Set($"{Ns}IdList<{targetName}>")}, {Get()})";
        }
        if (type is INamedTypeSymbol { Name: "IdMap", TypeArguments.Length: 2 } map && IsAuthoring(map, "IdMap"))
        {
            if (
                map.TypeArguments[1].SpecialType != SpecialType.System_Int64
                || unit is not null && unit.AttributeClass!.Name != "CountAttribute" // !: matched by name above
            )
            {
                return null;
            }

            if (map.TypeArguments[0] is not INamedTypeSymbol section || !IsEntrySection(section))
            {
                problem = Diagnostics.NotASection;
                target = map.TypeArguments[0].Name;
                return null;
            }
            var targetName = section.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return $"{Ns}Field.IdMap<{owner}, {targetName}>(\"{name}\", \"{member}\", {req}, {Bounds(unit)}, {Set($"{Ns}IdMap<{targetName}, long>")}, {Get()})";
        }
        // Decision 502: a count of units per entry of a section, and `any`, its counts' bounds an id map's.
        if (
            type is INamedTypeSymbol { Name: "IdQuota", TypeArguments.Length: 1 } quota
            && IsAuthoring(quota, "IdQuota")
        )
        {
            if (unit is not null && unit.AttributeClass!.Name != "CountAttribute") // !: matched by name above
                return null;
            if (quota.TypeArguments[0] is not INamedTypeSymbol section || !IsEntrySection(section))
            {
                problem = Diagnostics.NotASection;
                target = quota.TypeArguments[0].Name;
                return null;
            }
            var targetName = section.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            return $"{Ns}Field.IdQuota<{owner}, {targetName}>(\"{name}\", \"{member}\", {req}, {Bounds(unit)}, {Set($"{Ns}IdQuota<{targetName}>")}, {Get()})";
        }
        // Decision 501: a block of its own fields, read with its struct's field list.
        if (type is INamedTypeSymbol nested && IsBlock(nested))
        {
            if (unit is not null)
                return null;
            var blockName = nested.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            // Its setter takes a null, which unsets an optional block emptied by unbinding; a required one is never unset.
            var value = required ? "v.GetValueOrDefault()" : "v";
            var set = $"static (ref {owner} d, {blockName}? v) => d.{member} = {value}";
            return $"{Ns}Field.Block<{owner}, {blockName}>(\"{name}\", \"{member}\", {req}, {set}, {Get()})";
        }
        if (IsAuthoring(type, "TraitBlock"))
        {
            var block = field.Name == "Shared" ? "Shared" : "Traits"; // decision 327: a type's own block beside its traits
            return unit is null ? $"{Ns}Field.{block}<{owner}>({req}, {Set($"{Ns}TraitBlock")}, {Get()})" : null;
        }
        if (type.SpecialType == SpecialType.System_String) // a name the designer picks, `moves: walk` (decision 425)
        {
            return unit is null
                ? $"{Ns}Field.Name<{owner}>(\"{name}\", \"{member}\", {req}, {Set("string")}, {Get()})"
                : null;
        }
        if (type.SpecialType == SpecialType.System_Boolean) // `true` or `false`, as `fixed: false` (decision 284)
        {
            return unit is null
                ? $"{Ns}Field.Bool<{owner}>(\"{name}\", \"{member}\", {req}, {Set("bool")}, {Get()})"
                : null;
        }
        // Decision 322: a stat and its part; required in a line (decision 318), which goes whole when
        // its stat names nothing.
        if (IsAuthoring(type, "StatPath"))
        {
            return unit is null
                ? $"{Ns}Field.StatPath<{owner}>(\"{name}\", \"{member}\", {req}, {Set($"{Ns}StatPath")}, {Get()})"
                : null;
        }
        // Decisions 323 and 324: one key among its enum's members, each with its unit.
        if (
            type is INamedTypeSymbol { Name: "Choice", TypeArguments.Length: 2 } choice
            && IsAuthoring(choice, "Choice")
        )
        {
            if (
                unit is not null
                || choice.TypeArguments[1].SpecialType != SpecialType.System_Int64
                || choice.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Enum } kinds
            )
            {
                return null;
            }
            var kindName = kinds.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var choiceKeys = new List<string>();
            foreach (var option in kinds.GetMembers().OfType<IFieldSymbol>().Where(static f => f.HasConstantValue))
            {
                if (UnitOf(option) is not { } optionUnit || UnitKindOf(optionUnit) is not { } optionKind)
                {
                    problem = Diagnostics.ChoiceUnit;
                    target = option.Name;
                    return null;
                }
                choiceKeys.Add(
                    $"new {Ns}ChoiceKey<{kindName}>(\"{Snake(option.Name)}\", {kindName}.{option.Name}, {Ns}UnitKind.{optionKind}, {Bounds(optionUnit)})"
                );
            }
            if (choiceKeys.Count == 0)
            {
                problem = Diagnostics.ChoiceEmpty; // no key to write it with
                target = kinds.Name;
                return null;
            }
            return $"{Ns}Field.Choice<{owner}, {kindName}>(\"{name}\", \"{member}\", {req}, [{string.Join(", ", choiceKeys)}], {Set($"{Ns}Choice<{kindName}, long>")}, {Get()})";
        }
        // Decision 315: one of an enum's members, by its name in snake_case (`by: units`).
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum } values)
        {
            var valueName = values.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            var members = values.GetMembers().OfType<IFieldSymbol>().Where(static f => f.HasConstantValue).ToList();
            if (unit is not null)
                return null;
            if (members.Count == 0)
            {
                problem = Diagnostics.EnumEmpty; // no word to write it with
                target = values.Name;
                return null;
            }
            var pairs = string.Join(", ", members.Select(m => $"(\"{Snake(m.Name)}\", {valueName}.{m.Name})"));
            return $"{Ns}Field.Enum<{owner}, {valueName}>(\"{name}\", \"{member}\", {req}, [{pairs}], {Set(valueName)}, {Get()})";
        }
        // Decisions 276 and 297: a stat by its name, optional (a stat a trait declares is new until
        // the trait comes, and leaves the field unset); required in a line, which goes whole when its
        // stat names nothing (decision 318).
        if (IsAuthoring(type, "Stat"))
        {
            return unit is null && (!required || lines)
                ? $"{Ns}Field.Stat<{owner}>(\"{name}\", \"{member}\", {req}, {Set($"{Ns}Stat")}, {Get()})"
                : null;
        }
        if (IsAuthoring(type, "NameMap"))
        {
            if (unit is null)
            {
                problem = Diagnostics.NoUnit;
                return null;
            }
            var kind = unit.AttributeClass!.Name switch // !: matched by name above
            {
                "CountAttribute" => "Integer",
                "PercentAttribute" => "Percent",
                "DecimalAttribute" => "Decimal",
                _ => null,
            };
            return kind is null
                ? null
                : $"{Ns}Field.NameMap<{owner}>(\"{name}\", \"{member}\", {Ns}UnitKind.{kind}, {req}, {Bounds(unit)}, {Set($"{Ns}NameMap")}, {Get()})";
        }
        return null;
    }

    // A struct marked [BlockData] (decision 501), in this assembly or another.
    private static bool IsBlock(INamedTypeSymbol type) =>
        type.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == BlockDataAttribute);

    private static bool IsAuthoring(ITypeSymbol type, string name) =>
        type.Name == name && type.ContainingNamespace?.ToDisplayString() == "Loum.Authoring";

    // A struct with a field named Traits of type TraitBlock: where a Shared field may be (decision 327).
    private static bool HasTraits(INamedTypeSymbol type) =>
        type.GetMembers("Traits").OfType<IFieldSymbol>().Any(static f => IsAuthoring(Unwrapped(f.Type), "TraitBlock"));

    // A nullable's own type: an optional struct field, `TraitBlock?`, is a Nullable<TraitBlock>.
    private static ITypeSymbol Unwrapped(ITypeSymbol type) =>
        type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable
            ? nullable.TypeArguments[0]
            : type;

    // A choice's keys (decision 324): its enum's members in snake_case, an optional choice's too;
    // null for any other type, and for an enum with no member (refused by FieldCode).
    private static string[]? ChoiceKeys(ITypeSymbol type)
    {
        type = Unwrapped(type);
        if (
            type is not INamedTypeSymbol { Name: "Choice", TypeArguments.Length: 2 } choice
            || !IsAuthoring(choice, "Choice")
            || choice.TypeArguments[0] is not INamedTypeSymbol { TypeKind: TypeKind.Enum } kinds
        )
        {
            return null;
        }
        string[] keys =
        [
            .. kinds
                .GetMembers()
                .OfType<IFieldSymbol>()
                .Where(static f => f.HasConstantValue)
                .Select(f => Snake(f.Name)),
        ];
        return keys.Length == 0 ? null : keys;
    }

    // A field a scalar fills, the short form of a line (decision 318): a number, a yes or no, an id, a stat.
    private static bool ShortForm(ITypeSymbol type)
    {
        type = Unwrapped(type);
        return type.SpecialType is SpecialType.System_Int64 or SpecialType.System_Boolean
            || type is INamedTypeSymbol { Name: "Id", TypeArguments.Length: 1 } && IsAuthoring(type, "Id")
            || IsAuthoring(type, "Stat")
            || IsAuthoring(type, "StatPath");
    }

    // The unit attribute on an enum member, when it has one of a number's.
    private static AttributeData? UnitOf(ISymbol symbol) =>
        symbol
            .GetAttributes()
            .FirstOrDefault(a =>
                a.AttributeClass?.ContainingNamespace?.ToDisplayString() == "Loum.Authoring"
                && a.AttributeClass.Name is "CountAttribute" or "PercentAttribute" or "DecimalAttribute"
            );

    // The UnitKind a number's unit attribute stands for.
    private static string? UnitKindOf(AttributeData unit) =>
        unit.AttributeClass?.Name switch
        {
            "CountAttribute" => "Integer",
            "PercentAttribute" => "Percent",
            "DecimalAttribute" => "Decimal",
            _ => null,
        };

    private static string Bounds(AttributeData? unit)
    {
        string min = "long.MinValue",
            max = "long.MaxValue",
            exclusive = "false";
        foreach (var named in unit?.NamedArguments ?? ImmutableArray<KeyValuePair<string, TypedConstant>>.Empty)
        {
            if (named.Key == "Min" && named.Value.Value is long low)
                min = Long(low);
            else if (named.Key == "Max" && named.Value.Value is long high)
                max = Long(high);
            else if (named.Key == "Exclusive" && named.Value.Value is true)
                exclusive = "true";
        }
        return $"{min}, {max}, {exclusive}";
    }

    private static string Long(long value) =>
        value switch
        {
            long.MinValue => "long.MinValue",
            long.MaxValue => "long.MaxValue",
            _ => value.ToString(CultureInfo.InvariantCulture) + "L",
        };

    // The UnitKind member a constructor argument names: its constant matched against the enum's fields.
    private static string? EnumMember(TypedConstant argument) =>
        argument
            .Type?.GetMembers()
            .OfType<IFieldSymbol>()
            .FirstOrDefault(f => f.HasConstantValue && Equals(f.ConstantValue, argument.Value))
            ?.Name;

    /// <summary><c>units</c> → UnitEntry, <c>map_objects</c> → MapObjectEntry, <c>sim</c> → SimSettings, <c>needs</c> → NeedData.</summary>
    /// <remarks>
    /// One name per key (decision 91). A last word ending in <c>ss</c>, <c>us</c> or <c>is</c>
    /// (<c>status</c>, <c>basis</c>) is already singular and kept: StatusEntry, not StatuEntry.
    /// </remarks>
    internal static string ExpectedName(string key, bool isTrait, bool single)
    {
        var parts = key.Split('_');
        var last = parts[parts.Length - 1];
        if (last.EndsWith("ies", StringComparison.Ordinal) && last.Length > 3)
        {
            last = last.Substring(0, last.Length - 3) + "y";
        }
        else if (
            last.EndsWith("s", StringComparison.Ordinal)
            && last.Length > 1
            && !(
                last.EndsWith("ss", StringComparison.Ordinal)
                || last.EndsWith("us", StringComparison.Ordinal)
                || last.EndsWith("is", StringComparison.Ordinal)
            )
        )
        {
            last = last.Substring(0, last.Length - 1);
        }

        parts[parts.Length - 1] = last;
        var name = string.Concat(parts.Select(part => char.ToUpperInvariant(part[0]) + part.Substring(1)));
        return name
            + (
                isTrait ? "Data"
                : single ? "Settings"
                : "Entry"
            );
    }

    /// <summary><c>TicksPerSecond</c> → <c>ticks_per_second</c>.</summary>
    internal static string Snake(string member)
    {
        var text = new StringBuilder();
        for (var i = 0; i < member.Length; i++)
        {
            var c = member[i];
            if (char.IsUpper(c))
            {
                var afterLower = i > 0 && (char.IsLower(member[i - 1]) || char.IsDigit(member[i - 1]));
                var endsAcronym =
                    i > 0 && char.IsUpper(member[i - 1]) && i + 1 < member.Length && char.IsLower(member[i + 1]);
                if (afterLower || endsAcronym)
                    text.Append('_');
                text.Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }
        return text.ToString();
    }

    private static readonly Dictionary<string, DiagnosticDescriptor> ById = new[]
    {
        Diagnostics.NotPartial,
        Diagnostics.Placement,
        Diagnostics.Name,
        Diagnostics.BadKey,
        Diagnostics.FieldType,
        Diagnostics.NoUnit,
        Diagnostics.NotASection,
        Diagnostics.ChainOrTraits,
        Diagnostics.NoSections,
        Diagnostics.CheckSignature,
        Diagnostics.NotAField,
        Diagnostics.KeyTaken,
        Diagnostics.SingleSpawns,
        Diagnostics.BakeSignature,
        Diagnostics.SpawnsByHand,
        Diagnostics.BakedKey,
        Diagnostics.ReservedTrait,
        Diagnostics.BadScope,
        Diagnostics.TooManyFields,
        Diagnostics.LinesKeyed,
        Diagnostics.LineFirstField,
        Diagnostics.ChoiceUnit,
        Diagnostics.ChoiceEmpty,
        Diagnostics.EnumEmpty,
        Diagnostics.LineBake,
        Diagnostics.EffectReserved,
        Diagnostics.NotHookEvent,
        Diagnostics.ZoneEventName,
        Diagnostics.ManagedEvent,
    }.ToDictionary(descriptor => descriptor.Id);

    // The line a declaration takes in a save's table of keys: a section's key, a keyed trait's, a
    // declared event's word as its hook writes it. A one-block section's key, an unkeyed trait's and
    // a verb are in no name.
    private static string? LineOf(Declaration declaration) =>
        declaration.Kind switch
        {
            Mark.Section when !declaration.Single => declaration.Key,
            Mark.Trait when declaration.KeyedBy is not null => declaration.Key,
            Mark.Event => $"on_{declaration.Key}",
            _ => null,
        };

    private static void Emit(SourceProductionContext output, ImmutableArray<Declaration> found, Target target)
    {
        var written = new List<Declaration>();
        var ordered = found.OrderBy(d => d.FullName, StringComparer.Ordinal).ToList();
        var shared = new HashSet<Declaration>();
        // A key is declared once among sections, and once among traits.
        var sameKeys = ordered
            .Where(d => d.Problems.Items.IsEmpty && d.Kind is not (Mark.Effect or Mark.Block)) // a verb has several forms (decision 341); a block has no key
            .GroupBy(d => (d.Kind, d.Key))
            .Where(g => g.Count() > 1)
            .Select(g => g.ToList());
        // Decision 399: a save's table has one line for a key, so these three kinds share none.
        var sameLines = ordered
            .Where(d => d.Problems.Items.IsEmpty && LineOf(d) is not null)
            .GroupBy(LineOf)
            .Where(g => g.Select(d => d.Kind).Distinct().Count() > 1)
            .Select(g => g.ToList());
        foreach (var both in sameKeys.Concat(sameLines))
        {
            foreach (var declaration in both)
            {
                var other = both.First(d => d != declaration);
                output.ReportDiagnostic(
                    Diagnostic.Create(
                        Diagnostics.SameKey,
                        declaration.Place.ToLocation(),
                        LineOf(declaration) ?? declaration.Key,
                        declaration.FullName.Replace("global::", ""),
                        other.FullName.Replace("global::", "")
                    )
                );
                shared.Add(declaration);
            }
        }
        // Each mark writes its struct's shape under the struct's name: one struct, one shape, as a
        // component has one mark (LOUM1001). An event's only listed.
        var sameStructs = ordered
            .Where(d => d.Problems.Items.IsEmpty && d.Kind != Mark.Event)
            .GroupBy(d => d.FullName)
            .Where(g => g.Count() > 1);
        foreach (var same in sameStructs)
        {
            var marks = same.ToList();
            output.ReportDiagnostic(
                Diagnostic.Create(
                    Diagnostics.TwoMarks,
                    marks[0].Place.ToLocation(),
                    marks[0].FullName.Replace("global::", ""),
                    string.Join(", ", marks.Select(d => $"[{d.Kind}Data]"))
                )
            );
            shared.UnionWith(marks);
        }
        foreach (var declaration in ordered)
        {
            foreach (var problem in declaration.Problems)
            {
                output.ReportDiagnostic(
                    Diagnostic.Create(
                        ById[problem.Id],
                        problem.Place.ToLocation(),
                        problem.Arguments.Items.Cast<object>().ToArray()
                    )
                );
            }

            if (!declaration.Problems.Items.IsEmpty || shared.Contains(declaration))
                continue;
            written.Add(declaration);
            if (declaration.Kind == Mark.Event)
                continue; // listed only
            output.AddSource(
                $"{declaration.FullName.Replace("global::", "")}.LoumData.g.cs",
                SourceText.From(WriteShape(declaration), Encoding.UTF8)
            );
        }
        if (written.Count == 0)
            return;
        var ns = ComponentsGenerator.Namespace(target.AssemblyName);
        output.AddSource(
            "LoumData.g.cs",
            SourceText.From(WriteList(ns, target.IsEngine ? "internal" : "public", written), Encoding.UTF8)
        );
        // The engine's own declarations join every game's at load; it's no game to load with.
        if (!target.IsEngine)
            output.AddSource("LoumGame.g.cs", SourceText.From(WriteGame(ns), Encoding.UTF8));
    }

    private static string WriteShape(Declaration d)
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/>");
        code.AppendLine(
            d.Kind == Mark.Block
                ? $"// Loum.Generators: the field list of the block `{d.Name}` (decision 501)."
                : $"// Loum.Generators: the field list of `{d.Key}` (decision 88)."
        );
        code.AppendLine("#nullable enable");
        code.AppendLine();
        var indent = d.Namespace.Length > 0 ? "    " : "";
        if (d.Namespace.Length > 0)
        {
            code.AppendLine($"namespace {d.Namespace}");
            code.AppendLine("{");
        }
        var kind = d.Kind switch
        {
            Mark.Trait => "Trait",
            Mark.Effect => "Effect",
            Mark.Block => "Block",
            _ => "Section",
        };
        var shape = $"{Ns}{kind}Shape<{d.FullName}>";
        // A block's hidden field is an instance field in a second declaration: C# orders the fields of a partial
        // struct only when it's laid out in sequence (CS0282), which a data struct never needs.
        if (d.Kind == Mark.Block)
        {
            code.AppendLine(
                $"{indent}[global::System.Runtime.InteropServices.StructLayout(global::System.Runtime.InteropServices.LayoutKind.Auto)]"
            );
        }
        code.AppendLine(
            $"{indent}partial struct {d.Name} : {Ns}I{kind}Data<{d.FullName}>{(d.Spawns ? $", {Ns}ISpawnData<{d.FullName}>" : "")}"
        );
        code.AppendLine($"{indent}{{");
        if (d.Kind == Mark.Block)
        {
            WriteBlock(code, d, indent, shape);
            return code.ToString();
        }
        var head = d.Kind switch
        {
            Mark.Trait =>
                $"\"{d.Key}\", {(d.KeyedBy is null ? "null" : SymbolDisplay.FormatLiteral(d.KeyedBy, quote: true))}, [{string.Join(", ", d.On.Select(t => $"typeof({t})"))}]",
            Mark.Effect => $"\"{d.Key}\"",
            _ => $"\"{d.Key}\", {(d.Single ? "true" : "false")}",
        };
        // A one-block section's check has no id (#156): its own parameter.
        var check =
            !d.HasCheck ? ""
            : d.Single ? ", blockCheck: Check"
            : ", check: Check";
        code.AppendLine($"{indent}    private static readonly {shape} __LoumShape = new({head},");
        code.AppendLine($"{indent}    [");
        foreach (var field in d.Fields)
            code.AppendLine($"{indent}        {field},");
        code.AppendLine(
            $"{indent}    ]{check}{(d.HasBake ? ", bake: Bake" : "")}{(d.Lines ? ", lines: true" : "")}{(d.ReadByGame ? ", readByGame: true" : "")}{(d.Sharing is null ? "" : $", sharing: {Ns}Sharing.{d.Sharing}")}{(d.Scope is null ? "" : $", scope: {SymbolDisplay.FormatLiteral(d.Scope, quote: true)}")});"
        );
        code.AppendLine();
        code.AppendLine($"{indent}    static {shape} {Ns}I{kind}Data<{d.FullName}>.Shape => __LoumShape;");
        code.AppendLine($"{indent}}}");
        if (d.Namespace.Length > 0)
            code.AppendLine("}");
        return code.ToString();
    }

    // A block's half (decision 501): the hidden field keeping the fields a value writes, a bit each, and its shape,
    // which reads and sets it through accessors written here, where the field is visible.
    private static void WriteBlock(StringBuilder code, Declaration d, string indent, string shape)
    {
        code.AppendLine($"{indent}    internal ulong {WrittenField};");
        code.AppendLine();
        code.AppendLine($"{indent}    private static readonly {shape} __LoumShape = new(");
        code.AppendLine($"{indent}    [");
        foreach (var field in d.Fields)
            code.AppendLine($"{indent}        {field},");
        code.AppendLine(
            $"{indent}    ], static (in {d.FullName} d) => d.{WrittenField}, static (ref {d.FullName} d, ulong v) => d.{WrittenField} = v);"
        );
        code.AppendLine();
        code.AppendLine($"{indent}    static {shape} {Ns}IBlockData<{d.FullName}>.Shape => __LoumShape;");
        code.AppendLine($"{indent}}}");
        if (d.Namespace.Length > 0)
            code.AppendLine("}");
    }

    private static string WriteGame(string ns)
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/>");
        code.AppendLine(
            "// Loum.Generators: this assembly's data declarations and components, together (decision 111)."
        );
        code.AppendLine("#nullable enable");
        code.AppendLine();
        code.AppendLine($"namespace {ns}");
        code.AppendLine("{");
        code.AppendLine(
            "    /// <summary>This game, for Loum: load its data with it, and the sims made from the data get its components.</summary>"
        );
        code.AppendLine("    public static class LoumGame");
        code.AppendLine("    {");
        code.AppendLine(
            "        /// <summary>This assembly's <c>LoumData.Shapes</c> and <c>LoumComponents.Register</c>.</summary>"
        );
        code.AppendLine(
            $"        public static {Ns}GameDefinition Definition {{ get; }} = new(LoumData.Shapes, LoumComponents.Register, typeof(LoumGame), LoumComponents.Describe) {{ TraitStorages = LoumComponents.TraitStorages }};"
        );
        code.AppendLine("    }");
        code.AppendLine("}");
        return code.ToString();
    }

    private static string WriteList(string ns, string access, List<Declaration> written)
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/>");
        code.AppendLine("// Loum.Generators: this assembly's sections and traits, from their marks (decision 89).");
        code.AppendLine("#nullable enable");
        code.AppendLine();
        code.AppendLine($"namespace {ns}");
        code.AppendLine("{");
        code.AppendLine("    /// <summary>This assembly's data declarations, for loading the data.</summary>");
        code.AppendLine($"    {access} static class LoumData");
        code.AppendLine("    {");
        code.AppendLine(
            "        /// <summary>Every [SectionData], [TraitData], [EffectData] and [HookEvent] of this assembly, in order of full name.</summary>"
        );
        code.AppendLine($"        public static {Ns}DataShapes Shapes {{ get; }} = new(");
        code.AppendLine(
            $"            [{string.Join(", ", written.Where(d => d.Kind == Mark.Section).Select(d => $"{Ns}DataShapes.Section<{d.FullName}>()"))}],"
        );
        var effects = written
            .Where(d => d.Kind == Mark.Effect)
            .Select(d => $"{Ns}DataShapes.Effect<{d.FullName}>()")
            .ToList();
        var events = written
            .Where(d => d.Kind == Mark.Event)
            .Select(d => $"{Ns}DataShapes.Event<{d.FullName}>({SymbolDisplay.FormatLiteral(d.Key, quote: true)})")
            .ToList();
        // Effects and events only when there are some, so a game declaring none reads as before.
        var tail =
            effects.Count + events.Count == 0
                ? ""
                : $",\n            effects: [{string.Join(", ", effects)}],\n            events: [{string.Join(", ", events)}]";
        code.AppendLine(
            $"            [{string.Join(", ", written.Where(d => d.IsTrait).Select(d => $"{Ns}DataShapes.Trait<{d.FullName}>()"))}]{tail});"
        );
        code.AppendLine("    }");
        code.AppendLine("}");
        return code.ToString();
    }
}
