using System.Text.RegularExpressions;
using System.Xml.Linq;
using Messy.Tests.Data;

namespace Messy.Tests.Presenter;

/// <summary>
/// The Godot that setup installs (#426) is the one the game is built for: <c>Godot.props</c>' version is
/// <c>MessyArmy/MessyArmy.csproj</c>'s <c>Godot.NET.Sdk</c> version and <c>MessyArmy/project.godot</c>'s feature, so
/// bumping Godot means changing all three together, and each archive and executable it pins is of that version.
/// </summary>
public sealed partial class GodotPinTests
{
    private static readonly XDocument Pin = XDocument.Load(Path.Combine(GameDataFileTests.Root, "Godot.props"));

    private static string Version => Pinned("GodotVersion");

    /// <summary>
    /// Godot names a release with no patch number by its first two (4.8, its archives <c>Godot_v4.8-stable_...</c>),
    /// NuGet its SDK by three (4.8.0): the SDK's version is the pinned one, a missing patch being 0.
    /// </summary>
    [Fact]
    public void The_pinned_godot_is_the_version_of_the_godot_sdk()
    {
        var project = XDocument.Load(Path.Combine(GameDataFileTests.Root, "MessyArmy", "MessyArmy.csproj"));
        var sdkVersion = Version.Split('.').Length == 2 ? $"{Version}.0" : Version;

        Assert.Equal($"Godot.NET.Sdk/{sdkVersion}", project.Root?.Attribute("Sdk")?.Value);
    }

    [Fact]
    public void The_pinned_godot_is_the_version_of_the_project_s_feature()
    {
        var settings = File.ReadAllText(Path.Combine(GameDataFileTests.Root, "MessyArmy", "project.godot"));
        var feature = Feature().Match(settings);

        Assert.True(feature.Success, "project.godot has no config/features with a version.");
        Assert.Equal(string.Join('.', Version.Split('.')[..2]), feature.Groups["version"].Value);
    }

    [Fact]
    public void The_release_is_the_pinned_version_s()
    {
        Assert.EndsWith($"/{Version}-stable", Pinned("GodotRelease"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Linux")]
    [InlineData("Windows")]
    public void Each_platform_s_archive_and_executables_are_of_the_pinned_version(string platform)
    {
        var release = $"Godot_v{Version}-stable_mono_";

        Assert.StartsWith(release, Pinned($"Godot{platform}Archive"), StringComparison.Ordinal);
        Assert.EndsWith(".zip", Pinned($"Godot{platform}Archive"), StringComparison.Ordinal);
        Assert.StartsWith(release, Pinned($"Godot{platform}Editor"), StringComparison.Ordinal);
        Assert.StartsWith(release, Pinned($"Godot{platform}Console"), StringComparison.Ordinal);
    }

    /// <summary>Lowercase, as the stamp writes it: the launchers compare the two texts, case and all.</summary>
    [Theory]
    [InlineData("Linux")]
    [InlineData("Windows")]
    public void Each_platform_s_hash_is_a_lowercase_sha512(string platform)
    {
        Assert.Matches(Sha512(), Pinned($"Godot{platform}Sha512"));
    }

    private static string Pinned(string name) =>
        Pin.Descendants(name)
            .AsValueEnumerable()
            .Select(static element => element.Value.Trim())
            .Where(static value => value.Length > 0)
            .FirstOrDefault()
        ?? throw new InvalidOperationException($"Godot.props has no {name}.");

    [GeneratedRegex(@"^config/features=PackedStringArray\(""(?<version>\d+\.\d+)""", RegexOptions.Multiline)]
    private static partial Regex Feature();

    [GeneratedRegex("^[0-9a-f]{128}$")]
    private static partial Regex Sha512();
}
