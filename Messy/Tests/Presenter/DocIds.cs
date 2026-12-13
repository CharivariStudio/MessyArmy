using System.Globalization;
using Mono.Cecil;

namespace Messy.Tests.Presenter;

/// <summary>
/// Cecil's types and members as DocFX's uids, which are C#'s documentation ids without their prefix
/// (<c>Messy.Game.MoveUnit</c>, <c>Loum.Values.TileMasks.Item(System.Int32,System.Int32)</c>): nested types joined
/// by a dot, a generic type's arity after a backtick, a method's parameters in brackets.
/// </summary>
internal static class DocIds
{
    /// <summary>A type definition's uid.</summary>
    public static string OfType(TypeReference type) => Name(type).Replace('/', '.');

    /// <summary>A member's uid: a field's, a property's, an event's or a method's (with parameters).</summary>
    public static string OfMember(IMemberDefinition member) =>
        member switch
        {
            MethodDefinition method => Method(method),
            PropertyDefinition { HasParameters: true } indexer => OfType(indexer.DeclaringType)
                + "."
                + MemberName(indexer.Name)
                + Parameters(indexer.Parameters),
            _ => OfType(member.DeclaringType) + "." + MemberName(member.Name),
        };

    private static string Method(MethodDefinition method)
    {
        var name = method.Name switch
        {
            ".ctor" => "#ctor",
            ".cctor" => "#cctor",
            var other => MemberName(other),
        };
        var arity = method.HasGenericParameters
            ? "``" + method.GenericParameters.Count.ToString(CultureInfo.InvariantCulture)
            : "";
        var conversion = method.Name is "op_Implicit" or "op_Explicit" ? "~" + Parameter(method.ReturnType) : "";
        return OfType(method.DeclaringType) + "." + name + arity + Parameters(method.Parameters) + conversion;
    }

    private static string MemberName(string name) => name.Replace('.', '#');

    private static string Parameters(Mono.Collections.Generic.Collection<ParameterDefinition> parameters) =>
        parameters.Count == 0
            ? ""
            : "(" + parameters.AsValueEnumerable().Select(p => Parameter(p.ParameterType)).JoinToString(",") + ")";

    private static string Parameter(TypeReference type) =>
        type switch
        {
            GenericParameter { Type: GenericParameterType.Method } parameter => "``"
                + parameter.Position.ToString(CultureInfo.InvariantCulture),
            GenericParameter parameter => "`" + parameter.Position.ToString(CultureInfo.InvariantCulture),
            ByReferenceType reference => Parameter(reference.ElementType) + "@",
            PointerType pointer => Parameter(pointer.ElementType) + "*",
            ArrayType { IsVector: true } array => Parameter(array.ElementType) + "[]",
            ArrayType array => Parameter(array.ElementType)
                + "["
                + ValueEnumerable.Repeat("0:", array.Rank).JoinToString(",")
                + "]",
            RequiredModifierType modified => Parameter(modified.ElementType),
            OptionalModifierType modified => Parameter(modified.ElementType),
            GenericInstanceType generic => Instance(generic.ElementType, generic.GenericArguments),
            FunctionPointerType => throw new NotSupportedException(
                "A function pointer's documentation id: teach DocIds to write it."
            ),
            _ => OfType(type),
        };

    /// <summary><c>Outer{A}.Inner{B}</c>: each level takes as many arguments as its name's arity says.</summary>
    private static string Instance(TypeReference type, IList<TypeReference> arguments)
    {
        var levels = new List<TypeReference>();
        for (var level = type; level is not null; level = level.DeclaringType)
        {
            levels.Insert(0, level);
        }
        var text = levels[0].Namespace.Length == 0 ? "" : levels[0].Namespace + ".";
        var used = 0;
        for (var i = 0; i < levels.Count; i++)
        {
            var name = levels[i].Name;
            var tick = name.IndexOf('`', StringComparison.Ordinal);
            var arity = tick < 0 ? 0 : int.Parse(name[(tick + 1)..], CultureInfo.InvariantCulture);
            text += (i == 0 ? "" : ".") + (tick < 0 ? name : name[..tick]);
            if (arity > 0)
            {
                text +=
                    "{"
                    + arguments.AsValueEnumerable().Skip(used).Take(arity).Select(Parameter).JoinToString(",")
                    + "}";
                used += arity;
            }
        }
        return text;
    }

    private static string Name(TypeReference type) =>
        type.DeclaringType is { } outer ? Name(outer) + "/" + type.Name
        : type.Namespace.Length == 0 ? type.Name
        : type.Namespace + "." + type.Name;
}
