using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Messy.Game;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// What a presenter has, tracked (decision 514): the presenter's public API as a snapshot, its types and members those
/// DocFX's filter (<c>Docs/Presenter/filterConfig.yml</c>) gives the API reference, so a change to the surface shows
/// as a <c>.received</c> diff in its PR, approved as the generators' snapshots are (read it, then rename it to
/// <c>.verified</c>); and the filter checked against the godot profile's ban, <c>BannedSymbols.Godot.txt</c>.
/// </summary>
/// <remarks>
/// <para>
/// The assemblies are the Debug build's, as the reference's (decision 514's amendment): Loum's and Messy.Game's this
/// project references, and the Godot project's own, <c>MessyArmy.dll</c> (the kit, <c>Loum.GodotKit</c>, and Messy's
/// looks), read from <c>MessyArmy/.godot/mono/temp/bin/Debug/</c>, where <c>dotnet build MessyArmy/MessyArmy.csproj</c>
/// (or the solution's) writes it: this project doesn't reference the Godot project, which Cecil reads without loading Godot. In another
/// configuration the snapshot test is skipped, its surface not being the reference's (no <c>LOUM_NAMES</c> members,
/// no editor tools).
/// </para>
/// <para>
/// <c>Messy.Content</c> is in the filter and in the ban's check but not in the snapshot: its types are the bake's
/// handles, written from the data, so a designer's edit of the data (a building, a stat) would change the snapshot and
/// ask an approval that isn't about the API. Their shape is the bake generator's, tested where it's written.
/// </para>
/// </remarks>
public sealed class PresenterApiTests
{
#if DEBUG
    private const string? DebugOnly = null;
#else
    private const string DebugOnly = "The presenter's surface is the Debug build's (decision 514): run in Debug.";
#endif

    private static readonly string Filter = Path.Combine(
        GameDataFileTests.Root,
        "Docs",
        "Presenter",
        "filterConfig.yml"
    );

    private static readonly string Godot = Path.Combine(
        GameDataFileTests.Root,
        "MessyArmy",
        ".godot",
        "mono",
        "temp",
        "bin",
        "Debug"
    );

    /// <summary>The assemblies whose surface is the snapshot, in its order.</summary>
    private static string[] Snapshotted =>
        [typeof(Loum.Presentation.SimSession).Assembly.Location, typeof(MoveUnit).Assembly.Location, GameAssembly()];

    [Fact(Skip = DebugOnly)]
    public Task The_presenter_s_public_API_is_a_snapshot()
    {
        var filter = ApiFilter.Load(Filter);
        var text = new StringBuilder();
        foreach (var path in Snapshotted)
        {
            using var surface = PresenterSurface.Read(filter, path);
            text.Append("// ").AppendLine(surface.Name).AppendLine(surface.PublicApi());
        }
        return Verify(text.ToString());
    }

    [Fact(Skip = DebugOnly)]
    public void Every_rule_naming_a_type_or_a_member_finds_it()
    {
        var filter = ApiFilter.Load(Filter);
        string[] paths = [.. Snapshotted, typeof(Messy.Content.BakedContent).Assembly.Location];
        var seen = new List<ApiSymbol>();
        foreach (var path in paths)
        {
            using var surface = PresenterSurface.Read(filter, path);
            seen.AddRange(surface.Seen);
        }

        var unfound = filter
            .NamingRules.AsValueEnumerable()
            .Where(rule => !seen.AsValueEnumerable().Any(rule.Matches))
            .Select(static rule => $"line {rule.Line} ({rule.Text})")
            .ToArray();

        Assert.True(
            unfound.Length == 0,
            "filterConfig.yml names what no assembly has (renamed or moved?), which DocFX would drop without a word:\n"
                + string.Join('\n', unfound)
        );
    }

    [Fact(Skip = DebugOnly)]
    public void Nothing_the_filter_lets_through_is_banned()
    {
        var filter = ApiFilter.Load(Filter);
        string[] paths = [.. Snapshotted, typeof(Messy.Content.BakedContent).Assembly.Location];

        var banned = paths.AsValueEnumerable().SelectMany(path => BannedIn(filter, path)).ToArray();

        Assert.True(
            banned.Length == 0,
            "filterConfig.yml lets through what BannedSymbols.Godot.txt bans:\n" + string.Join('\n', banned)
        );
    }

    [Fact]
    public void A_filter_entry_the_ban_refuses_is_named()
    {
        var filter = ApiFilter.Parse(
            """
            apiRules:
              - include: { uidRegex: ^Messy$, type: Namespace }
              - include: { uidRegex: ^Messy\.Game$, type: Namespace }
              - exclude: { uidRegex: .*, type: Namespace }
              - include: { uidRegex: ^Messy\.Game\.MessyMap$, type: Type }
              - include: { uidRegex: ^Messy\.Game\.MessyGame$, type: Type }
              - exclude: { uidRegex: .*, type: Type }
            """
        );

        var banned = BannedIn(filter, typeof(MoveUnit).Assembly.Location);

        Assert.Contains(
            "T:Messy.Game.MessyMap, let through by line 5 (include ^Messy\\.Game\\.MessyMap$ Type)",
            banned
        );
        Assert.Contains(
            "P:Messy.Game.MessyGame.Map, let through by line 6 (include ^Messy\\.Game\\.MessyGame$ Type)",
            banned
        );
    }

    [Fact]
    public void A_rule_the_reader_does_not_know_is_refused()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            ApiFilter.Parse(
                """
                apiRules:
                  - include: { uidRegex: ^Messy$, type: Assembly }
                """
            )
        );

        Assert.Contains("line 2", error.Message, StringComparison.Ordinal);
        Assert.Contains("'Assembly'", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_rule_key_the_reader_does_not_know_is_refused()
    {
        var error = Assert.Throws<InvalidDataException>(() =>
            ApiFilter.Parse(
                """
                apiRules:
                  - exclude:
                      hasAttribute: { uid: System.ObsoleteAttribute, ctorNamedArguments: { DiagnosticId: X } }
                """
            )
        );

        Assert.Contains("'ctorNamedArguments'", error.Message, StringComparison.Ordinal);
    }

    /// <summary>Each symbol the filter lets through that the ban names, or a container of, with its rule.</summary>
    private static string[] BannedIn(ApiFilter filter, string path)
    {
        var bans = Bans();
        using var surface = PresenterSurface.Read(filter, path);
        return
        [
            .. surface
                .Symbols.AsValueEnumerable()
                .Where(symbol => IsBanned(symbol, bans))
                .Select(symbol =>
                    filter.Decider(symbol) is { } rule
                        ? $"{symbol.DocId}, let through by line {rule.Line} ({rule.Text})"
                        : $"{symbol.DocId}, let through by no rule"
                ),
        ];
    }

    private static bool IsBanned(ApiSymbol symbol, HashSet<string> bans)
    {
        for (var current = symbol; current is not null; current = current.Container)
        {
            if (bans.Contains(current.DocId))
            {
                return true;
            }
        }
        return false;
    }

    private static HashSet<string> Bans() =>
        [
            .. File.ReadAllLines(
                    Path.Combine(
                        GameDataFileTests.Root,
                        "Loum",
                        "Tools",
                        "Loum.Analyzers",
                        "BannedSymbols.Godot.txt"
                    )
                )
                .AsValueEnumerable()
                .Where(static line => line.Length > 0 && !line.StartsWith("//", StringComparison.Ordinal))
                .Select(static line => line.Split(';')[0].Trim()),
        ];

    /// <summary>
    /// The Godot project's assembly, refused when it's missing or older than what this project built: nothing builds
    /// it before these tests but a build of the solution, so a run of this project alone could read a stale one. Its
    /// folder's copies of Loum and Messy.Game are the build it was made with, so they must be the ones read here: the
    /// same build, by module version id, which coverlet keeps when it rewrites the tests' copies to count what runs
    /// (#368), where their bytes differ.
    /// </summary>
    private static string GameAssembly()
    {
        var path = Path.Combine(Godot, "MessyArmy.dll");
        const string Build = "build the Godot project in Debug first (dotnet build MessyArmy/MessyArmy.csproj)";
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"{path} isn't there: {Build}.");
        }
        foreach (var assembly in new[] { typeof(Loum.Presentation.SimSession).Assembly, typeof(MoveUnit).Assembly })
        {
            var copy = Path.Combine(Godot, Path.GetFileName(assembly.Location));
            if (!File.Exists(copy) || Mvid(copy) != assembly.ManifestModule.ModuleVersionId)
            {
                throw new InvalidOperationException($"{path} was built with another {copy}: {Build}.");
            }
        }
        return path;
    }

    /// <summary>An assembly file's module version id, read from its metadata without loading it.</summary>
    private static Guid Mvid(string path)
    {
        using var file = File.OpenRead(path);
        using var pe = new PEReader(file);
        var metadata = pe.GetMetadataReader();
        return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    }
}
