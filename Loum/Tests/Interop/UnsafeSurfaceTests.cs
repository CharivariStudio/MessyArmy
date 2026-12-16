using System.Text.RegularExpressions;
using Loum.Tests.Support;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Loum.Tests.Interop;

/// <summary>
/// Decision 56: Loum's C# reads native memory by address in one file only, ChunkMemory.cs. Every
/// other C# source of the repository that ships (engine, game, presenter, any folder added later)
/// is checked here for anything that can read or write memory unchecked: <c>unsafe</c>, pointer
/// types, <c>fixed</c>, <c>&amp;x</c>, the APIs that reinterpret or leave memory uninitialised,
/// and aliases or static imports of them. Two harmless calls are allowed: Unsafe.SizeOf (a size)
/// and MemoryMarshal.AsBytes (a value's own bytes, sized by its type).
/// </summary>
public class UnsafeSurfaceTests
{
    private static readonly string Allowed = Path.Combine("Loum", "Interop", "ChunkMemory.cs");

    // Whole folders that don't ship or aren't held to the rule: build outputs, Claude's worktrees
    // (other checkouts of this same repo), Loum's own tools, tests and native sources (their raw
    // mirror of the ABI included), SoftwareBrewer (Loum/extern, decision 518: the team's library,
    // a submodule compiled outside our rules), and vendored third-party code (the FmodGodot addon,
    // decision 479: FMOD's own C# wrapper, kept as its authors wrote it).
    private static readonly string[] Skipped =
    [
        "artifacts",
        ".dotnet",
        ".git",
        ".claude",
        Path.Combine("Loum", "Tools"),
        Path.Combine("Loum", "Tests"),
        Path.Combine("Loum", "Native"),
        Path.Combine("Loum", "extern"),
        Path.Combine("Messy", "Tests"),
        Path.Combine("MessyArmy", "addons", "FmodGodot"),
    ];

    private static readonly string[] AllowedCalls = ["Unsafe.SizeOf", "MemoryMarshal.AsBytes"];
    private static readonly string[] ReinterpretingTypes =
    [
        "Unsafe",
        "MemoryMarshal",
        "Marshal",
        "NativeMemory",
        "CollectionsMarshal",
        "GCHandle",
        "RowWalk", // decision 510: ChunkMemory's row steps, generated code's alone (obj/, unscanned)
    ];
    private static readonly string[] UncheckedMembers = ["LoadUnsafe", "StoreUnsafe", "AllocateUninitializedArray"];

    [Fact]
    public void Only_ChunkMemory_reads_memory_by_address()
    {
        var sources = Sources().AsValueEnumerable().ToList();
        var findings = sources.AsValueEnumerable().SelectMany(Findings).Distinct().ToList();

        Assert.Contains(sources, source => source.Path.StartsWith("Loum", StringComparison.Ordinal)); // the scan saw the engine
        Assert.True(
            findings.Count == 0,
            "Unchecked memory access outside ChunkMemory.cs (decision 56):\n" + string.Join("\n", findings)
        );
    }

    [Fact]
    public void The_scan_sees_what_it_looks_for()
    {
        var findings = Findings(
                (
                    "Probe.cs",
                    """
                    using U = System.Runtime.CompilerServices.Unsafe;
                    using static System.Runtime.InteropServices.MemoryMarshal;
                    using System.Runtime.CompilerServices;

                    [SkipLocalsInit]
                    unsafe class C
                    {
                        int* _p;
                        void M(int x)
                        {
                            fixed (int* q = new int[1]) { }
                            var a = &x;
                            System.Runtime.CompilerServices.Unsafe.As<int, long>(ref x);
                            _ = System.Runtime.CompilerServices.Unsafe.SizeOf<int>();
                            _ = Loum.Ecs.RowWalk.Next(ref x);
                            _ = System.Runtime.Intrinsics.Vector128.LoadUnsafe(ref x);
                    #if DEBUG
                    #elif !TRACE
                            _ = GC.AllocateUninitializedArray<int>(4);
                    #endif
                        }
                    }
                    """
                )
            )
            .AsValueEnumerable()
            .Distinct()
            .ToList();

        string[] expected =
        [
            ": using U = System.Runtime.CompilerServices.Unsafe",
            ": using static System.Runtime.InteropServices.MemoryMarshal",
            ": [SkipLocalsInit]",
            ": unsafe",
            ": pointer type int*",
            ": fixed",
            ": &x",
            ": Unsafe.As",
            ": RowWalk.Next",
            ": LoadUnsafe",
            ": AllocateUninitializedArray",
        ];
        foreach (var finding in expected)
            Assert.Contains(findings, found => found.EndsWith(finding, StringComparison.Ordinal));
        Assert.DoesNotContain(findings, found => found.Contains("SizeOf", StringComparison.Ordinal));
    }

    private static IEnumerable<(string Path, string Text)> Sources()
    {
        foreach (var file in Directory.EnumerateFiles(Repository.Root, "*.cs", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(Repository.Root, file);
            var parts = relative.Split(Path.DirectorySeparatorChar);
            if (parts.Contains("bin") || parts.Contains("obj"))
                continue; // build outputs in any project
            if (
                Skipped
                    .AsValueEnumerable()
                    .Any(skipped =>
                        relative.StartsWith(skipped + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    )
            )
            {
                continue;
            }

            if (relative == Allowed)
                continue;
            yield return (relative, File.ReadAllText(file));
        }
    }

    // The findings of one file, parsed once per combination of the symbols its #if and #elif
    // directives name, so every branch of conditional code is scanned (#elif, !A, A && !B too).
    private static IEnumerable<string> Findings((string Path, string Text) source)
    {
        const int MostSymbols = 6; // 64 parses; more would say the file's conditions need simplifying
        var symbols = Regex
            .Matches(source.Text, @"^\s*#\s*(?:el)?if\b(.*)$", RegexOptions.Multiline)
            .AsValueEnumerable()
            .SelectMany(match =>
                Regex.Matches(match.Groups[1].Value, @"[A-Za-z_]\w*").AsValueEnumerable().Select(name => name.Value)
            )
            .Where(name => name is not ("true" or "false"))
            .Distinct()
            .ToArray();
        Assert.True(
            symbols.Length <= MostSymbols,
            $"{source.Path}: its #if directives name {symbols.Length} symbols; the scan covers {MostSymbols}."
        );
        return ValueEnumerable
            .Range(0, 1 << symbols.Length)
            .Select(mask => symbols.AsValueEnumerable().Where((_, bit) => (mask & (1 << bit)) != 0).ToArray())
            .SelectMany(defined =>
                Scan(
                    source.Path,
                    CSharpSyntaxTree
                        .ParseText(
                            source.Text,
                            new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: defined)
                        )
                        .GetRoot()
                )
            )
            .ToArray();
    }

    private static IEnumerable<string> Scan(string path, SyntaxNode root)
    {
        string At(SyntaxNodeOrToken node) => $"{path}:{node.GetLocation()!.GetLineSpan().StartLinePosition.Line + 1}"; // !: parsed nodes have one

        // A plain loop: an iterator can't hold ZLinq's enumerator, a ref struct, across a yield.
        foreach (var token in root.DescendantTokens())
        {
            if (token.IsKind(SyntaxKind.UnsafeKeyword))
                yield return $"{At(token)}: unsafe";
        }
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case UsingDirectiveSyntax @using
                    when (@using.Alias is not null || !@using.StaticKeyword.IsKind(SyntaxKind.None))
                        && ReinterpretingTypes.Contains(@using.NamespaceOrType.ToString().Split('.')[^1]):
                    yield return $"{At(node)}: {@using.ToString().TrimEnd(';')}";
                    break;
                case AttributeSyntax attribute
                    when attribute.Name.ToString().Split('.')[^1] is "SkipLocalsInit" or "SkipLocalsInitAttribute":
                    yield return $"{At(node)}: [SkipLocalsInit]";
                    break;
                case PointerTypeSyntax or FunctionPointerTypeSyntax:
                    yield return $"{At(node)}: pointer type {node}";
                    break;
                case FixedStatementSyntax:
                    yield return $"{At(node)}: fixed";
                    break;
                case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.AddressOfExpression):
                    yield return $"{At(node)}: {node}";
                    break;
                case MemberAccessExpressionSyntax access when UncheckedMembers.Contains(access.Name.Identifier.Text):
                    yield return $"{At(node)}: {access.Name.Identifier.Text}";
                    break;
                case MemberAccessExpressionSyntax access
                    when access.Expression.ToString().Split('.')[^1] is var type
                        && ReinterpretingTypes.Contains(type)
                        && !AllowedCalls.Contains($"{type}.{access.Name.Identifier.Text}"):
                    yield return $"{At(node)}: {type}.{access.Name.Identifier.Text}";
                    break;
            }
        }
    }
}
