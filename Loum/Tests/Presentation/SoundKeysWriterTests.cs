using Loum.Presentation.Audio;

namespace Loum.Tests.Presentation;

/// <summary>
/// The sound keys Write sounds generates: a class a folder, a key a sound with its channel and path, names C# takes,
/// every collision settled and said, and the same text whatever the paths' order.
/// </summary>
public sealed class SoundKeysWriterTests
{
    private static readonly SoundKeysWriter.Target Target = new(
        "Game.Audio",
        "global::Game.Channel",
        folder => folder == "music" ? "Music" : "Sfx",
        "a test"
    );

    [Fact]
    public void Each_sound_is_a_key_in_its_folders_class_with_its_channel_and_path()
    {
        var (text, notes) = SoundKeysWriter.Write(["music/MX-main-menu", "sfx/Factions/Orcs/SFX-grab-orc"], Target);

        Assert.Empty(notes);
        Assert.Contains("namespace Game.Audio;", text);
        Assert.Contains("internal static partial class Sounds", text);
        Assert.Contains("internal static class Music", text);
        Assert.Contains("internal static class Orcs", text);
        Assert.Contains("MXMainMenu = new(global::Game.Channel.Music, \"music/MX-main-menu\");", text);
        Assert.Contains("SFXGrabOrc = new(global::Game.Channel.Sfx, \"sfx/Factions/Orcs/SFX-grab-orc\");", text);
        Assert.Contains("Music.MXMainMenu,", text);
        Assert.Contains("Sfx.Factions.Orcs.SFXGrabOrc,", text);
    }

    [Fact]
    public void The_text_is_the_same_whatever_the_paths_order()
    {
        string[] paths = ["sfx/b", "music/a", "sfx/a", "ui/x/y"];

        var (forward, _) = SoundKeysWriter.Write(paths, Target);
        var (backward, _) = SoundKeysWriter.Write(paths.AsValueEnumerable().Reverse().ToArray(), Target);

        Assert.Equal(forward, backward);
    }

    [Theory]
    [InlineData("MX-main-menu", "MXMainMenu")]
    [InlineData("character-1", "Character1")]
    [InlineData("grab orc", "GrabOrc")]
    [InlineData("1st-step", "_1stStep")]
    [InlineData("---", "_")]
    public void A_name_becomes_a_pascal_case_identifier(string name, string identifier) =>
        Assert.Equal(identifier, SoundKeysWriter.Identifier(name));

    [Fact]
    public void Names_that_meet_are_numbered_and_said()
    {
        // a-b and a_b give the same identifier; a folder named after its class, and a sound named All, too.
        var (text, notes) = SoundKeysWriter.Write(["sfx/a-b", "sfx/a_b", "sounds/x", "All"], Target);

        Assert.Contains(" AB = new(", text);
        Assert.Contains(" AB2 = new(", text);
        Assert.Contains("internal static class Sounds2", text);
        Assert.Contains(" All2 = new(", text);
        Assert.Equal(3, notes.Count);
        Assert.Contains(notes, note => note.Contains("sfx/a_b", StringComparison.Ordinal));
    }

    [Fact]
    public void A_name_with_markup_or_quotes_is_escaped_in_the_comment_and_the_literal()
    {
        var (text, _) = SoundKeysWriter.Write(["sfx/Rock & Roll \"x\"\\y"], Target);

        Assert.Contains("<c>sfx/Rock &amp; Roll &quot;x&quot;\\y</c>", text);
        Assert.Contains("\"sfx/Rock & Roll \\\"x\\\"\\\\y\");", text);
    }

    [Fact]
    public void Its_lines_end_with_a_line_feed_alone()
    {
        var (text, _) = SoundKeysWriter.Write(["music/a"], Target);

        Assert.DoesNotContain("\r", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Empty_paths_are_left_out()
    {
        var (text, _) = SoundKeysWriter.Write(["", "/", "music/a"], Target);

        Assert.Contains("Music.A,", text);
        Assert.DoesNotContain(" _ = new(", text);
    }
}
