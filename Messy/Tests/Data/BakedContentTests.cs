using System.Reflection;
using Loum.Authoring;
using Messy.Game;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Messy.Tests.Data;

/// <summary>
/// Our content, baked (decisions 82, 114 and 119): `bake` on the real data writes C# that builds
/// the same data the YAML loads, line for line of the canonical dump.
/// </summary>
public sealed class BakedContentTests : IDisposable
{
    private readonly DirectoryInfo _out = Directory.CreateTempSubdirectory("messy-bake-");

    public void Dispose() => _out.Delete(recursive: true);

    // The baked code compiles against Loum, Messy.Game and the runtime: named, not whatever is loaded.
    private static readonly MetadataReference[] References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)   // !: set by every .NET host
            .Select(static path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(GameData).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(LoumGame).Assembly.Location),
    ];

    [Fact]
    public void The_baked_content_is_the_YAML_content()
    {
        var file = Path.Combine(_out.FullName, "Content.g.cs");
        var root = GameDataFileTests.Root;

        var code = DataCommands.Run(["bake", Path.Combine(root, "Messy", "Data"), file, "Messy.Baked"], LoumGame.Definition,
            Path.Combine(root, "Messy", "Art"));

        Assert.Equal(0, code);
        Assert.Equal(GameDataFileTests.Data.Dump(), Compile(File.ReadAllText(file)).Dump());
    }

    // What a release builds: the baked class compiled, its Data built.
    private static GameData Compile(string code)
    {
        var compilation = CSharpCompilation.Create("Messy.Baked", [CSharpSyntaxTree.ParseText(code)], References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var image = new MemoryStream();
        var emitted = compilation.Emit(image);
        Assert.True(emitted.Success, string.Join("\n", emitted.Diagnostics.Where(static d => d.Severity == DiagnosticSeverity.Error)));
        var type = Assembly.Load(image.ToArray()).GetType("Messy.Baked.BakedContent", throwOnError: true)!;   // !: throwOnError
        return (GameData)type.GetProperty("Data")!.GetValue(null)!;   // !: the generated class has it, and it's built
    }
}
