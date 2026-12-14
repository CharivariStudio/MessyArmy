using System;
using System.Linq;
using Microsoft.CodeAnalysis.CSharp;

namespace Loum.Generators;

/// <summary>
/// The namespace an assembly's generated classes are written in, its name as one: <c>Messy.Game</c> gives
/// <c>Messy.Game.LoumComponents</c>. Shared with Loum.Presentation.Generators, which links this file and writes a
/// referenced assembly's queries' methods in that assembly's namespace (decision 517).
/// </summary>
internal static class AssemblyNamespace
{
    /// <summary>
    /// <paramref name="assemblyName"/> as a namespace: each part made an identifier, <c>Loum.Generated</c> for a name
    /// with none.
    /// </summary>
    public static string Of(string assemblyName)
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
