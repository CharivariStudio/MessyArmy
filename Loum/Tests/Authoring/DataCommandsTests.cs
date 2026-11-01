using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>Loum's data commands, as a game's one-line program runs them (decision 93).</summary>
public sealed class DataCommandsTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("loum-check-");

    public void Dispose() => _folder.Delete(recursive: true);

    private (int Code, string Output) Run(params string[] args)
    {
        var output = new StringWriter();
        var code = DataCommands.Run(args, LoumGame.Definition, _folder.FullName, output);
        return (code, output.ToString().Replace("\r\n", "\n"));
    }

    private void Write(string text) => File.WriteAllText(Path.Combine(_folder.FullName, "data.yaml"), text);

    [Fact]
    public void Check_prints_errors_with_their_place_then_the_to_dos_by_subject_then_the_counts()
    {
        Write("sim: { ticks_per_second: 20 }\nfamilies:\n  brute: { traits: { fly: {} } }\nfactions:\n  orc: { is: brut, traits: { fly: {} } }\n");

        var (code, output) = Run("check", _folder.FullName);

        Assert.Equal(1, code);
        var place = Path.Combine(_folder.FullName, "data.yaml").Replace('\\', '/');
        Assert.Equal($"""
            {place}:5:14: error: `brut` isn't in `families`: did you mean `brute`?

            Not implemented yet (1), the developer's to-do:
              fly: data.yaml:3, data.yaml:5

            1 error(s), 0 warning(s), 1 not implemented yet

            """.Replace("\r\n", "\n"), output);
    }

    [Fact]
    public void Check_succeeds_on_data_without_errors()
    {
        Write("sim: { ticks_per_second: 20 }\n");

        Assert.Equal(0, Run("check", _folder.FullName).Code);
    }

    [Theory]
    [InlineData]
    [InlineData("check")]
    [InlineData("lint", "x")]
    public void A_command_it_doesnt_know_prints_the_usage(params string[] args)
    {
        var (code, output) = Run(args);

        Assert.Equal(1, code);
        Assert.StartsWith("usage:", output);
    }

    [Fact]
    public void Check_of_a_missing_folder_is_refused()
    {
        var (code, output) = Run("check", Path.Combine(_folder.FullName, "none"));

        Assert.Equal(1, code);
        Assert.Contains("isn't a folder", output);
    }
}
