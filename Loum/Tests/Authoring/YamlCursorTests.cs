using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>A cursor's place in a data file as the language server reads it, broken text included.</summary>
public sealed class YamlCursorTests
{
    // The place at the `|` of `text`, which is taken out.
    private static CursorPlace? At(string text)
    {
        var lines = text.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains('|', StringComparison.Ordinal));
        var character = lines[line].IndexOf('|', StringComparison.Ordinal);
        return YamlCursor.At(text.Replace("|", "", StringComparison.Ordinal), line, character);
    }

    [Fact]
    public void Block_maps_above_make_the_path()
    {
        var place = At("units:\n  grunt:\n    traits:\n      ne|\n");

        Assert.Equal(["units", "grunt", "traits"], place!.Path);
        Assert.Null(place.ValueOf);
        Assert.Equal("ne", place.Typed);
        Assert.Equal(6, place.TypedStart);
    }

    [Fact]
    public void A_list_item_and_its_siblings_are_in_the_path()
    {
        var place = At(
            "families:\n  brute:\n    traits:\n      while:\n        - when: { has: furious }\n          grants: { include: [b|] }\n"
        );

        Assert.Equal(["families", "brute", "traits", "while", "-", "grants"], place!.Path);
        Assert.Equal("include", place.ValueOf);
        Assert.Equal(["families", "brute", "traits", "while", "grants"], place.Keys);
    }

    [Fact]
    public void A_flow_map_closed_before_the_cursor_leaves_the_path()
    {
        var place = At("units:\n  grunt: { is: orc, traits: { needs: {} }, c| }\n");

        Assert.Equal(["units", "grunt"], place!.Path);
        Assert.Null(place.ValueOf);
    }

    [Fact]
    public void A_keys_value_is_named_by_its_key()
    {
        var place = At("units:\n  grunt:\n    is: or|\n");

        Assert.Equal(["units", "grunt"], place!.Path);
        Assert.Equal("is", place.ValueOf);
        Assert.Equal("or", place.Typed);
    }

    [Fact]
    public void A_block_list_item_of_its_own_line_is_its_lists_value()
    {
        var place = At("units:\n  grunt:\n    traits:\n      include:\n        - ca|\n");

        Assert.True(place!.InItem);
        Assert.Equal(["units", "grunt", "traits", "include"], place.Keys);
    }

    [Theory]
    [InlineData("units:\n  grunt: # is: |\n")]
    [InlineData("units:\n  grunt: { name: \"a |\n")]
    public void Nothing_is_offered_in_a_comment_or_an_open_string(string text)
    {
        Assert.Null(At(text));
    }
}
