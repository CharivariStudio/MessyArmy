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
/// out, shown without its values.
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
    ];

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
        EquatableArray<Field>? Fields
    );

    // One field for reflection: its name, its kind (Loum.Ecs.FieldKind's), and for a struct its type's
    // "::" path and fields.
    private sealed record Field(string Name, string Kind, string? TypeName, EquatableArray<Field> Fields);

    private sealed record Problem(string Id, string Argument);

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

        if (IsGeneric(type))
            problems.Add(new Problem(Diagnostics.Generic.Id, display));
        if (!IsReachable(type))
            problems.Add(new Problem(Diagnostics.NotAccessible.Id, display));
        // A ref struct counts as unmanaged, but can't be a type argument, so it can't be stored.
        if (!type.IsUnmanagedType || type.IsRefLikeType)
            problems.Add(new Problem(Diagnostics.NotUnmanaged.Id, display));
        if (kind == "Tag" && type.GetMembers().OfType<IFieldSymbol>().Any(field => !field.IsStatic && !field.IsConst))
            problems.Add(new Problem(Diagnostics.TagWithFields.Id, display));

        var syntax = attributed.TargetNode is TypeDeclarationSyntax declaration ? declaration.Identifier : default;
        var tree = attributed.TargetNode.SyntaxTree;
        var place = new Place(tree.FilePath, syntax.Span, tree.GetLineSpan(syntax.Span, token).Span);
        return new Component(
            type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            display,
            kind,
            place,
            new EquatableArray<Problem>(problems.ToImmutable()),
            kind == "Tag" ? null : FieldsOf(type, 0)
        );
    }

    // A struct's instance fields in declaration order, as C lays them out; null when one can't be
    // described: one reflection can't lay out, or name (a word of the game's language). A property's
    // backing field goes by the property's name.
    private static EquatableArray<Field>? FieldsOf(INamedTypeSymbol type, int depth)
    {
        const int deepest = 8;
        if (depth > deepest || !IsSequential(type))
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
    }.ToDictionary(descriptor => descriptor.Id);

    private static void Emit(SourceProductionContext output, ImmutableArray<Component> found, Target target)
    {
        var registered = new List<Component>();
        // Ordinal order of the full name: stable whatever the files' order, so ids are too.
        var byName = found.GroupBy(component => component.FullName).OrderBy(group => group.Key, StringComparer.Ordinal);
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
                output.ReportDiagnostic(Diagnostic.Create(ById[problem.Id], only.Place.ToLocation(), problem.Argument));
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
                Write(Namespace(target.AssemblyName), target.IsEngine ? "internal" : "public", registered),
                Encoding.UTF8
            )
        );
    }

    private static string Write(string ns, string access, List<Component> components)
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
            code.AppendLine(
                $"            global::Loum.Ecs.ComponentRegistration.Register<{component.FullName}>(world, global::Loum.Ecs.ComponentKind.{component.Kind});"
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
