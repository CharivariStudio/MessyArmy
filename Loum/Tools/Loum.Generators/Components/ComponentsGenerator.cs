using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Loum.Generators.Components;

/// <summary>
/// Writes each assembly's <c>LoumComponents.Register(World)</c> from the structs marked [Fixed],
/// [State], [Derived], [SharedFixed], [SharedState], [Tag] or [Sparse] (decisions 42, 259 and 382), through the door generated code
/// uses, <c>Loum.Ecs.ComponentRegistration</c> (decision 43). Components are registered in order of
/// their full name, so every world gets the same ids whatever the order of the files. A mark that
/// breaks a rule is an error on the struct, and the struct isn't registered. Each component's fields
/// are written too, for the Flecs Explorer's reflection (decision 360): <c>LoumComponents.Describe(World)</c>;
/// one it can't describe (a generic or pointer field, a fixed buffer, an explicit layout) is left
/// out, shown without its values. And for a save (decision 387): each component a save holds,
/// [State], [SharedState] or [Sparse], and each event kind, [HookEvent] or [SavedEvent] (decision
/// 392), registers with its own field list, independent of reflection's; what that list can't
/// describe is an error on the struct.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class ComponentsGenerator : IIncrementalGenerator
{
    private static readonly (string Attribute, string Kind)[] Marks =
    [
        ("Loum.Ecs.FixedAttribute", "Fixed"),
        ("Loum.Ecs.StateAttribute", "State"),
        ("Loum.Ecs.DerivedAttribute", "Derived"),
        ("Loum.Ecs.SharedFixedAttribute", "SharedFixed"),
        ("Loum.Ecs.SharedStateAttribute", "SharedState"),
        ("Loum.Ecs.TagAttribute", "Tag"),
        ("Loum.Ecs.SparseAttribute", "Sparse"),
        ("Loum.Ecs.SavedEventAttribute", OwnEvent),
        ("Loum.Authoring.HookEventAttribute", GameEvent),
        ("Loum.Ecs.SavedTableAttribute", TableRow),
    ];

    // Not a component's kinds: what lists an event kind's fields (decision 392). A game's shape is the
    // data generator's to refuse, Loum's own here.
    private const string OwnEvent = "SavedEvent";
    private const string GameEvent = "HookEvent";

    // Not a component's kind either: a row of a table a game's system saves (decision 449).
    private const string TableRow = "SavedTable";

    /// <summary>Sets up the pipeline: the marked structs, then the assembly's registration.</summary>
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        // One pipeline per mark: Roslyn finds attributed declarations by name without binding the
        // rest of the code, then the marks are put together.
        var found = Marks
            .Select(mark =>
                context
                    .SyntaxProvider.ForAttributeWithMetadataName(
                        mark.Attribute,
                        // A struct or a record struct: the attributes only allow structs.
                        static (node, _) => node is StructDeclarationSyntax or RecordDeclarationSyntax,
                        (attributed, token) => Describe(attributed, mark.Kind, token)
                    )
                    .Collect()
            )
            .Aggregate((all, next) => all.Combine(next).Select(static (pair, _) => pair.Left.AddRange(pair.Right)));

        // The engine's own registration is internal: only Loum.Core calls it (decision 43).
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

    // What the output needs to know about one marked struct: plain values only, so the pipeline's
    // cache compares them (a symbol or a Location would hold the whole compilation).
    private sealed record Component(
        string FullName,
        string Display,
        string Kind,
        Place Place,
        EquatableArray<Problem> Problems,
        EquatableArray<Field>? Fields,
        SavedShape? Saved,
        int Version
    );

    // A save's list (decision 387): its fields flat, by offset, and its bytes a row; null for a
    // component a save doesn't hold, or a struct whose other problems say why.
    private sealed record SavedShape(EquatableArray<SavedField> Fields, int Size);

    // One field of a save's list: its kind is Loum.Ecs.SavedKind's, its target a Ref's data struct.
    private sealed record SavedField(string Name, string Kind, int Offset, int Width, string? Target);

    // One field for reflection: its name, its kind (Loum.Ecs.FieldKind's), and for a struct its type's
    // "::" path and fields.
    private sealed record Field(string Name, string Kind, string? TypeName, EquatableArray<Field> Fields);

    private sealed record Problem(string Id, string Argument, string Detail = "");

    private sealed record Target(string AssemblyName, bool IsEngine);

    private sealed record Place(string Path, TextSpan Span, LinePositionSpan Lines)
    {
        public Location ToLocation() => Location.Create(Path, Span, Lines);
    }

    private static Component Describe(GeneratorAttributeSyntaxContext attributed, string kind, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var type = (INamedTypeSymbol)attributed.TargetSymbol;
        var display = type.ToDisplayString(SymbolDisplayFormat.MinimallyQualifiedFormat);
        var problems = ImmutableArray.CreateBuilder<Problem>();
        var isEvent = IsEvent(kind);
        var isTable = kind == TableRow;
        var generic = IsGeneric(type);
        var reachable = IsReachable(type);
        // A ref struct counts as unmanaged, but can't be a type argument, so it can't be stored.
        var plain = type.IsUnmanagedType && !type.IsRefLikeType;

        // A [HookEvent]'s shape is the data generator's to refuse (LOUM12xx): it's only left out here.
        if (kind != GameEvent)
        {
            if (generic)
                problems.Add(new Problem(Diagnostics.Generic.Id, display));
            if (!reachable)
                problems.Add(new Problem(Diagnostics.NotAccessible.Id, display));
            if (!plain)
                problems.Add(new Problem(Diagnostics.NotUnmanaged.Id, display));
        }
        if (kind == "Tag" && type.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && !field.IsConst))
            problems.Add(new Problem(Diagnostics.TagWithFields.Id, display));

        // Decision 387: what a save holds, a list of its own or a compile error.
        SavedShape? saved = null;
        var version = 1;
        if ((kind is "State" or "SharedState" or "Sparse" || isEvent || isTable) && plain && !generic && reachable)
        {
            version = VersionOf(attributed);
            if (version < 1)
                problems.Add(new Problem(Diagnostics.BadVersion.Id, display, Text(version)));
            var fields = ImmutableArray.CreateBuilder<SavedField>();
            var (size, _, refusal) = Lay(type, "", fields, 0, type.ContainingAssembly);
            refusal ??= isTable ? null : ZoneWithoutGauge(fields, isEvent);
            var gap = refusal is null && isTable ? TableRefusal(fields, size) : null;
            if (refusal is not null)
                problems.Add(new Problem(Diagnostics.Undescribable.Id, display, refusal));
            else if (gap is not null)
                problems.Add(new Problem(Diagnostics.TableRow.Id, display, gap));
            else
                saved = new SavedShape(new EquatableArray<SavedField>(fields.ToImmutable()), size);
        }

        var syntax = attributed.TargetNode is TypeDeclarationSyntax declaration ? declaration.Identifier : default;
        var tree = attributed.TargetNode.SyntaxTree;
        var place = new Place(tree.FilePath, syntax.Span, tree.GetLineSpan(syntax.Span, token).Span);
        return new Component(
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            display,
            kind,
            place,
            new EquatableArray<Problem>(problems.ToImmutable()),
            kind == "Tag" || isEvent || isTable ? null : FieldsOf(type, 0),
            saved,
            version
        );
    }

    private static bool IsEvent(string kind) => kind is OwnEvent or GameEvent;

    // Decision 449: a table's row holds numbers and Refs, one after another, so the same rows write the same bytes.
    private static string? TableRefusal(ImmutableArray<SavedField>.Builder fields, int size)
    {
        var covered = 0;
        foreach (var field in fields)
        {
            if (field.Kind is "Entity" or "Gauge" or "Zone" or "Effect")
                return $"`{field.Name}`, a{(field.Kind == "Entity" ? "n" : "")} {field.Kind}";
            if (field.Offset != covered)
                return $"padding before `{field.Name}`";
            covered += field.Width;
        }
        return covered == size ? null : "padding at its end";
    }

    private static string Text(int number) => number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    // Decision 398: a zone is a place in a gauge, its struct's own or else its pair's target. An event
    // has no pair, so it needs exactly one; a component may lean on its target, but two can't be told apart.
    private static string? ZoneWithoutGauge(ImmutableArray<SavedField>.Builder fields, bool isEvent)
    {
        var zone = fields.FirstOrDefault(field => field.Kind == "Zone");
        if (zone is null)
            return null;
        var gauges = fields.Count(field => field.Kind == "Gauge");
        return (isEvent ? gauges != 1 : gauges > 1)
            ? $"`{zone.Name}`, a ZoneRef whose gauge it can't tell: beside {Text(gauges)} GaugeRef fields"
            : null;
    }

    // The mark's Version, 1 when it says none.
    private static int VersionOf(GeneratorAttributeSyntaxContext attributed)
    {
        foreach (var attribute in attributed.Attributes)
        {
            foreach (var argument in attribute.NamedArguments)
            {
                if (argument.Key == "Version" && argument.Value.Value is int version)
                    return version;
            }
        }
        return 1;
    }

    // A struct's fields into a save's list, flat, offsets from the struct's start, as the runtime lays
    // out a plain sequential struct; Loum.Ecs.SavedLayout checks the size against it. Its size and
    // alignment, or what can't be described.
    private static (int Size, int Alignment, string? Refusal) Lay(
        INamedTypeSymbol type,
        string prefix,
        ImmutableArray<SavedField>.Builder into,
        int depth,
        IAssemblySymbol assembly
    )
    {
        const int Deepest = 8;
        if (depth > Deepest)
            return (0, 1, $"`{prefix.TrimEnd('.')}`, structs nested past {Text(Deepest)} levels");
        var whose = prefix.Length == 0 ? "its" : $"`{prefix.TrimEnd('.')}`, by its";
        if (!IsSequential(type))
            return (0, 1, $"{whose} [StructLayout]");
        if (IsInlineArray(type))
            return (0, 1, $"{whose} [InlineArray]");
        int end = 0,
            alignment = 1;
        foreach (var member in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (member.IsStatic || member.IsConst)
                continue;
            var own = member.AssociatedSymbol?.Name ?? BackingName(member.Name);
            if (own is null)
                return (0, 1, $"`{prefix}{member.Name}`, a primary constructor's parameter the compiler keeps");
            var name = prefix + own;
            if (member.IsFixedSizeBuffer)
                return (0, 1, $"`{name}`, a fixed buffer");
            var held = member.Type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying }
                ? underlying
                : member.Type;
            if (Scalar(held) is { } scalar)
            {
                if (scalar.Refusal is not null)
                    return (0, 1, $"`{name}`, {scalar.Refusal}");
                var at = Up(end, scalar.Width);
                into.Add(new SavedField(name, scalar.Kind, at, scalar.Width, scalar.Target));
                end = at + scalar.Width;
                alignment = Math.Max(alignment, scalar.Width);
                continue;
            }
            if (held is IPointerTypeSymbol or IFunctionPointerTypeSymbol)
                return (0, 1, $"`{name}`, a pointer");
            // A struct of another assembly: the compiler doesn't show its [StructLayout], Loum's being plain.
            if (
                held is not INamedTypeSymbol { TypeKind: TypeKind.Struct } nested
                || (
                    !SymbolEqualityComparer.Default.Equals(nested.ContainingAssembly, assembly)
                    && nested.ContainingAssembly.Name != "Loum"
                )
            )
            {
                return (0, 1, $"`{name}`, a type whose layout only the runtime knows");
            }
            var inner = ImmutableArray.CreateBuilder<SavedField>();
            var (size, align, refusal) = Lay(nested, $"{name}.", inner, depth + 1, assembly);
            if (refusal is not null)
                return (0, 1, refusal);
            var start = Up(end, align);
            foreach (var field in inner)
                into.Add(field with { Offset = field.Offset + start });
            end = start + size;
            alignment = Math.Max(alignment, align);
        }
        return (end == 0 ? 1 : Up(end, alignment), alignment, null); // a struct of no field still takes a byte
    }

    private static int Up(int offset, int alignment) => (offset + alignment - 1) / alignment * alignment;

    // A field's own name, a property's in another assembly by its backing field's; null for a field the
    // compiler made for anything else, a primary constructor's parameter: it isn't in source's list.
    private static string? BackingName(string field)
    {
        const string Backing = ">k__BackingField";
        if (!field.StartsWith("<", StringComparison.Ordinal))
            return field;
        return field.EndsWith(Backing, StringComparison.Ordinal)
            ? field.Substring(1, field.Length - Backing.Length - 1)
            : null;
    }

    // A field's kind in a save, null for what isn't a scalar; a Ref to what isn't data is refused.
    private static (string Kind, int Width, string? Target, string? Refusal)? Scalar(ITypeSymbol type)
    {
        (string, int, string?, string?)? primitive = type.SpecialType switch
        {
            SpecialType.System_Boolean => ("Bool", 1, null, null),
            SpecialType.System_SByte => ("I8", 1, null, null),
            SpecialType.System_Byte => ("U8", 1, null, null),
            SpecialType.System_Int16 => ("I16", 2, null, null),
            SpecialType.System_UInt16 or SpecialType.System_Char => ("U16", 2, null, null),
            SpecialType.System_Int32 => ("I32", 4, null, null),
            SpecialType.System_UInt32 => ("U32", 4, null, null),
            SpecialType.System_Int64 => ("I64", 8, null, null),
            SpecialType.System_UInt64 => ("U64", 8, null, null),
            SpecialType.System_Single => ("F32", 4, null, null),
            SpecialType.System_Double => ("F64", 8, null, null),
            SpecialType.System_IntPtr or SpecialType.System_UIntPtr => ("", 0, null, "a pointer-sized integer"),
            _ => null,
        };
        if (primitive is not null)
            return primitive;
        if (type.ToDisplayString() == "Loum.Ecs.Entity")
            return ("Entity", 8, null, null);
        if (PositionKind(type) is { } position)
            return (position, 4, null, null);
        if (type is not INamedTypeSymbol { IsGenericType: true } generic || !IsRef(generic))
            return null;
        var target = generic.TypeArguments[0];
        return target.GetAttributes().Any(IsPointedAt)
            ? ("Ref", 4, target.ToDisplayString(), null)
            : ("", 0, null, $"a Ref to {target.ToDisplayString()}, which is no section of entries or keyed trait");
    }

    // Its mark says what it is: no generator sees another's output, so the data generator's interface
    // isn't on a struct of this assembly yet. A section's entries or a keyed trait's keys have places.
    private static bool IsPointedAt(AttributeData mark) =>
        mark.AttributeClass?.ToDisplayString() switch
        {
            "Loum.Authoring.SectionDataAttribute" => !mark.NamedArguments.Any(a =>
                a.Key == "Single" && a.Value.Value is true
            ),
            "Loum.Authoring.TraitDataAttribute" => mark.NamedArguments.Any(a =>
                a.Key == "KeyedBy" && a.Value.Value is string
            ),
            _ => false,
        };

    private static bool IsRef(INamedTypeSymbol type) =>
        type.ConstructedFrom.ToDisplayString() == "Loum.Authoring.Ref<T>";

    // A position in the data (decision 398), typed so a save knows it's no number.
    private static string? PositionKind(ITypeSymbol type) =>
        type.ToDisplayString() switch
        {
            "Loum.Authoring.GaugeRef" => "Gauge",
            "Loum.Authoring.ZoneRef" => "Zone",
            "Loum.Authoring.EffectRef" => "Effect",
            _ => null,
        };

    // A struct's instance fields in declaration order, as C lays them out; null when one can't be
    // described: one reflection can't lay out, or name (a word of the game's language). A property's
    // backing field goes by the property's name.
    private static EquatableArray<Field>? FieldsOf(INamedTypeSymbol type, int depth)
    {
        const int Deepest = 8;
        if (depth > Deepest || !IsSequential(type) || IsInlineArray(type))
            return null;
        var fields = ImmutableArray.CreateBuilder<Field>();
        foreach (var member in type.GetMembers().OfType<IFieldSymbol>())
        {
            if (member.IsStatic || member.IsConst)
                continue;
            if (
                member.IsFixedSizeBuffer
                || FieldOf(member.AssociatedSymbol?.Name ?? member.Name, member.Type, depth) is not { } field
            )
            {
                return null;
            }
            fields.Add(field);
        }
        return fields.Count == 0 ? null : new EquatableArray<Field>(fields.ToImmutable());
    }

    // A name reflection takes, the native side's rule for one segment (is_plain_segment in loum_ecs.cpp).
    private static bool IsPlainSegment(string segment) =>
        segment.Length > 0
        && segment is not ("_" or "this")
        && segment.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_' or '-');

    private static Field? FieldOf(string name, ITypeSymbol type, int depth)
    {
        if (!IsPlainSegment(name))
            return null;
        if (type is INamedTypeSymbol { TypeKind: TypeKind.Enum, EnumUnderlyingType: { } underlying })
            return FieldOf(name, underlying, depth);
        // Decisions 394 and 398: one int, which is how the Explorer shows it.
        if (
            PositionKind(type) is not null
            || type is INamedTypeSymbol { IsGenericType: true } generic && IsRef(generic)
        )
        {
            return new Field(name, "I32", null, new EquatableArray<Field>(ImmutableArray<Field>.Empty));
        }
        var kind = type.SpecialType switch
        {
            SpecialType.System_Boolean => "Bool",
            SpecialType.System_SByte => "I8",
            SpecialType.System_Byte => "U8",
            SpecialType.System_Int16 => "I16",
            SpecialType.System_UInt16 or SpecialType.System_Char => "U16",
            SpecialType.System_Int32 => "I32",
            SpecialType.System_UInt32 => "U32",
            SpecialType.System_Int64 => "I64",
            SpecialType.System_UInt64 => "U64",
            SpecialType.System_Single => "F32",
            SpecialType.System_Double => "F64",
            _ => null,
        };
        if (kind != null)
            return new Field(name, kind, null, new EquatableArray<Field>(ImmutableArray<Field>.Empty));
        if (type.ToDisplayString() == "Loum.Ecs.Entity")
            return new Field(name, "Entity", null, new EquatableArray<Field>(ImmutableArray<Field>.Empty));
        if (
            type is INamedTypeSymbol { TypeKind: TypeKind.Struct, IsGenericType: false } nested
            && nested.ToDisplayString().Split('.').All(IsPlainSegment)
            && FieldsOf(nested, depth + 1) is { } inner
        )
        {
            return new Field(name, "Struct", nested.ToDisplayString().Replace(".", "::"), inner);
        }
        return null;
    }

    // C's layout, the one Flecs computes: no [StructLayout] but a plain sequential one.
    private static bool IsSequential(INamedTypeSymbol type) =>
        type.GetAttributes()
            .Where(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.Runtime.InteropServices.StructLayoutAttribute"
            )
            .All(attribute =>
                attribute.ConstructorArguments.Length == 1
                && attribute.ConstructorArguments[0].Value is int layout
                && layout == (int)System.Runtime.InteropServices.LayoutKind.Sequential
                && attribute.NamedArguments.Length == 0
            );

    // A fixed buffer by another name: one field, the runtime repeating it.
    private static bool IsInlineArray(INamedTypeSymbol type) =>
        type.GetAttributes()
            .Any(attribute =>
                attribute.AttributeClass?.ToDisplayString() == "System.Runtime.CompilerServices.InlineArrayAttribute"
            );

    private static bool IsGeneric(INamedTypeSymbol type)
    {
        for (var scope = type; scope != null; scope = scope.ContainingType)
        {
            if (scope.IsGenericType)
                return true;
        }

        return false;
    }

    // The generated class lives in the same assembly: it can name a type that's internal or public,
    // as are all the types it's nested in.
    private static bool IsReachable(INamedTypeSymbol type)
    {
        for (var scope = type; scope != null; scope = scope.ContainingType)
        {
            if (scope.IsFileLocal)
                return false;
            if (
                scope.DeclaredAccessibility
                is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal)
            )
            {
                return false;
            }
        }
        return true;
    }

    private static readonly Dictionary<string, DiagnosticDescriptor> ById = new[]
    {
        Diagnostics.NotUnmanaged,
        Diagnostics.TagWithFields,
        Diagnostics.Generic,
        Diagnostics.NotAccessible,
        Diagnostics.Undescribable,
        Diagnostics.BadVersion,
        Diagnostics.TableRow,
    }.ToDictionary(descriptor => descriptor.Id);

    private static void Emit(SourceProductionContext output, ImmutableArray<Component> found, Target target)
    {
        var registered = new List<Component>();
        var events = new List<Component>();
        var tables = new List<Component>();
        // Ordinal order of the full name: stable whatever the files' order, so ids are too.
        var byName = found
            .Where(component => !IsEvent(component.Kind) && component.Kind != TableRow)
            .GroupBy(component => component.FullName)
            .OrderBy(group => group.Key, StringComparer.Ordinal);
        foreach (
            var same in found
                .Where(component => IsEvent(component.Kind))
                .GroupBy(component => component.FullName)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
        )
        {
            var marks = same.ToList();
            if (marks.Count > 1)
            {
                output.ReportDiagnostic(
                    Diagnostic.Create(
                        Diagnostics.TwoMarks,
                        marks[0].Place.ToLocation(),
                        marks[0].Display,
                        "[SavedEvent], [HookEvent]"
                    )
                );
                continue;
            }
            var only = marks[0];
            foreach (var problem in only.Problems)
                output.ReportDiagnostic(Report(problem, only));
            if (only.Saved is not null && only.Problems.Items.IsEmpty)
                events.Add(only);
        }
        foreach (
            var same in found
                .Where(component => component.Kind == TableRow)
                .GroupBy(component => component.FullName)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
        )
        {
            var only = same.First(); // the same mark twice is the compiler's own error, CS0579
            foreach (var problem in only.Problems)
                output.ReportDiagnostic(Report(problem, only));
            if (only.Saved is not null && only.Problems.Items.IsEmpty)
                tables.Add(only);
        }
        foreach (var same in byName)
        {
            var marks = same.ToList();
            var kinds = marks.Select(component => component.Kind).Distinct().ToList();
            if (kinds.Count > 1)
            {
                // Once per struct, though each of its marks found it. The same mark twice (on two
                // parts of a partial struct) is the compiler's own error, CS0579.
                var names = string.Join(", ", kinds.Select(kind => $"[{kind}]"));
                output.ReportDiagnostic(
                    Diagnostic.Create(Diagnostics.TwoMarks, marks[0].Place.ToLocation(), marks[0].Display, names)
                );
                continue;
            }

            var only = marks[0];
            foreach (var problem in only.Problems)
                output.ReportDiagnostic(Report(problem, only));
            // Decision 382: only the engine's passes rebuild one, so nothing would after a game's load.
            var foreignDerived = only.Kind == "Derived" && !target.IsEngine;
            if (foreignDerived)
            {
                output.ReportDiagnostic(
                    Diagnostic.Create(Diagnostics.DerivedOutsideEngine, only.Place.ToLocation(), only.Display)
                );
            }
            if (only.Problems.Items.IsEmpty && !foreignDerived)
                registered.Add(only);
        }

        output.AddSource(
            "LoumComponents.g.cs",
            SourceText.From(
                Write(
                    Namespace(target.AssemblyName),
                    target.IsEngine ? "internal" : "public",
                    registered,
                    events,
                    tables
                ),
                Encoding.UTF8
            )
        );
    }

    private static Diagnostic Report(Problem problem, Component component) =>
        Diagnostic.Create(ById[problem.Id], component.Place.ToLocation(), problem.Argument, problem.Detail);

    private static string Write(
        string ns,
        string access,
        List<Component> components,
        List<Component> events,
        List<Component> tables
    )
    {
        var code = new StringBuilder();
        code.AppendLine("// <auto-generated/>");
        code.AppendLine("// Loum.Generators: this assembly's components, from their marks (decision 42).");
        code.AppendLine("#nullable enable");
        code.AppendLine();
        code.AppendLine($"namespace {ns}");
        code.AppendLine("{");
        code.AppendLine(
            "    /// <summary>Registers this assembly's components in a world, once per world, at startup.</summary>"
        );
        code.AppendLine($"    {access} static class LoumComponents");
        code.AppendLine("    {");
        code.AppendLine(
            "        /// <summary>Registers each marked struct of this assembly with its kind, in order of full name.</summary>"
        );
        code.AppendLine("        public static void Register(global::Loum.Ecs.World world)");
        code.AppendLine("        {");
        foreach (var component in components)
        {
            var saved = component.Saved is { } shape
                ? $", \"{SavedName(component)}\", {Text(component.Version)}, {Text(shape.Size)}, {SavedFields(shape)}"
                : "";
            code.AppendLine(
                $"            global::Loum.Ecs.ComponentRegistration.Register<{component.FullName}>(world, global::Loum.Ecs.ComponentKind.{component.Kind}{saved});"
            );
        }
        foreach (var kind in events)
        {
            var shape = kind.Saved!; // !: only those with a list are kept
            code.AppendLine(
                $"            global::Loum.Ecs.ComponentRegistration.RegisterEvent<{kind.FullName}>(world, \"{SavedName(kind)}\", {Text(kind.Version)}, {Text(shape.Size)}, {SavedFields(shape)});"
            );
        }
        foreach (var table in tables)
        {
            var shape = table.Saved!; // !: only those with a list are kept
            code.AppendLine(
                $"            global::Loum.Ecs.ComponentRegistration.RegisterTable<{table.FullName}>(world, \"{SavedName(table)}\", {Text(table.Version)}, {Text(shape.Size)}, {SavedFields(shape)});"
            );
        }

        code.AppendLine("        }");
        code.AppendLine();
        code.AppendLine(
            "        /// <summary>Describes each component's fields to a world's reflection, for the Flecs Explorer (decision 360).</summary>"
        );
        code.AppendLine("        public static void Describe(global::Loum.Ecs.World world)");
        code.AppendLine("        {");
        foreach (var component in components)
        {
            if (component.Fields is not { } fields)
                continue;
            code.AppendLine(
                $"            global::Loum.Ecs.ComponentRegistration.Describe<{component.FullName}>(world, {Fields(fields)});"
            );
        }
        code.AppendLine("        }");
        code.AppendLine("    }");
        code.AppendLine("}");
        return code.ToString();
    }

    // Its name in a save, the type's with `::`, in any letters (decision 387): no Flecs' rule here.
    private static string SavedName(Component component) =>
        component.FullName.Replace("global::", "").Replace("@", "").Replace(".", "::");

    private static string SavedFields(SavedShape shape) =>
        "[" + string.Join(", ", shape.Fields.Items.Select(SavedFieldCode)) + "]";

    private static string SavedFieldCode(SavedField field)
    {
        var target = field.Target is null ? "" : $", \"{field.Target}\"";
        return $"new(\"{field.Name}\", global::Loum.Ecs.SavedKind.{field.Kind}, {Text(field.Offset)}, {Text(field.Width)}{target})";
    }

    private static string Fields(EquatableArray<Field> fields) =>
        "[" + string.Join(", ", fields.Items.Select(FieldCode)) + "]";

    private static string FieldCode(Field field) =>
        field.Kind == "Struct"
            ? $"new(\"{field.Name}\", global::Loum.Ecs.FieldKind.Struct, 1, \"{field.TypeName}\", {Fields(field.Fields)})"
            : $"new(\"{field.Name}\", global::Loum.Ecs.FieldKind.{field.Kind})";

    // The assembly's name as a namespace: Messy.Game gives Messy.Game.LoumComponents.
    internal static string Namespace(string assemblyName)
    {
        var parts = assemblyName
            .Split(['.'], StringSplitOptions.RemoveEmptyEntries)
            .Select(part =>
            {
                var name = new string(part.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
                if (char.IsDigit(name[0]))
                    return "_" + name;
                return SyntaxFacts.IsReservedKeyword(SyntaxFacts.GetKeywordKind(name)) ? "@" + name : name; // my.class
            })
            .ToArray();
        return parts.Length == 0 ? "Loum.Generated" : string.Join(".", parts);
    }
}
