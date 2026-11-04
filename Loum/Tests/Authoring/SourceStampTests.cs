using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>
/// The stamp of the sources a published language server was built from (decision 233): the same
/// sources hash the same, any change to one shows (an edit, a new file, one deleted or renamed),
/// what isn't a source doesn't, a folder left out stays out but for one named inside it, and a
/// server outside the repository it was built in can't tell, so doesn't say it's stale.
/// </summary>
public sealed class SourceStampTests : IDisposable
{
    private static readonly string[] Entries = ["Engine", "!Engine/Tests", "Engine/Tests/Kept", "build.props"];

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("loum-stamp-");

    public SourceStampTests()
    {
        Write("Engine/A.cs", "class A;");
        Write("Engine/Core/B.cs", "class B;");
        Write("Engine/Engine.csproj", "<Project />");
        Write("Engine/obj/C.cs", "class C;");
        Write("Engine/Tests/T.cs", "class T;");
        Write("Engine/Tests/Kept/K.cs", "class K;");
        Write("build.props", "<Project />");
    }

    public void Dispose() => _root.Delete(recursive: true);

    private string Stamp => Path.Combine(_root.FullName, SourceStamp.FileName);

    private void Write(string file, string text)
    {
        var path = Path.Combine(_root.FullName, file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); // !: a file in the root's tree
        File.WriteAllText(path, text);
    }

    private bool Current() => SourceStamp.IsCurrent(Stamp, _root.FullName);

    [Fact]
    public void The_same_sources_are_current()
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);

        Assert.True(Current());
    }

    [Theory]
    [InlineData("Engine/Core/B.cs", "class B { }")] // an edit
    [InlineData("Engine/Core/D.cs", "class D;")] // a new file
    [InlineData("Engine/Engine.csproj", "<Project Sdk=\"x\" />")] // what builds it
    [InlineData("Engine/Tests/Kept/K.cs", "class K { }")] // named inside a folder left out
    [InlineData("build.props", "<Project></Project>")] // a file named itself
    public void A_changed_source_makes_it_stale(string file, string text)
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);

        Write(file, text);

        Assert.False(Current());
    }

    [Fact]
    public void A_deleted_or_renamed_source_makes_it_stale()
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);

        File.Move(Path.Combine(_root.FullName, "Engine/A.cs"), Path.Combine(_root.FullName, "Engine/Z.cs"));
        Assert.False(Current());
        File.Delete(Path.Combine(_root.FullName, "Engine/Z.cs"));
        Assert.False(Current());
    }

    [Theory]
    [InlineData("Engine/obj/C.cs", "class C { }")] // a build's output
    [InlineData("Engine/notes.md", "anything")] // not a source
    [InlineData("Engine/Tests/T.cs", "class T { }")] // in a folder left out
    public void What_isnt_a_source_doesnt_count(string file, string text)
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);

        Write(file, text);

        Assert.True(Current());
    }

    [Fact]
    public void Writing_the_same_stamp_leaves_its_file_untouched()
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);
        var written = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Stamp, written);

        SourceStamp.Write(Stamp, _root.FullName, Entries);

        Assert.Equal(written, File.GetLastWriteTimeUtc(Stamp)); // the build publishes only when it changed
    }

    [Fact]
    public void No_stamp_is_current()
    {
        // A program run from its build, not published.
        Assert.True(Current());
    }

    [Fact]
    public void Outside_the_repository_it_was_built_in_it_cant_tell()
    {
        SourceStamp.Write(Stamp, _root.FullName, Entries);
        var elsewhere = Directory.CreateTempSubdirectory("loum-stamp-elsewhere-");
        try
        {
            Assert.True(SourceStamp.IsCurrent(Stamp, elsewhere.FullName));
        }
        finally
        {
            elsewhere.Delete();
        }
    }

    [Fact]
    public void A_published_server_finds_its_repository_three_folders_up()
    {
        // artifacts/server/<platform>/ holds the server and its stamp, whatever folder it's started from.
        var directory = Path.Combine(_root.FullName, "artifacts", "server", "linux-x64");
        Directory.CreateDirectory(directory);
        SourceStamp.Write(Path.Combine(directory, SourceStamp.FileName), _root.FullName, Entries);
        Assert.True(SourceStamp.ServerIsCurrent(directory));

        Write("Engine/A.cs", "class A { }");

        Assert.False(SourceStamp.ServerIsCurrent(directory));
    }
}
