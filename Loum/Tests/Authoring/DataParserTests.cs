using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>One data file into Loum's nodes (decisions 85 and 87).</summary>
public class DataParserTests
{
    private static (DataMap? Root, Diagnostics Diagnostics) Parse(string text)
    {
        var diagnostics = new Diagnostics();
        return (DataParser.Parse("units.yaml", text, diagnostics), diagnostics);
    }

    private static DataMap Root(string text)
    {
        var (root, diagnostics) = Parse(text);
        Assert.Empty(diagnostics.Items);
        Assert.NotNull(root);
        return root;
    }

    private static SourceRange At(int line, int column, int endLine, int endColumn) =>
        new("units.yaml", line, column, endLine, endColumn);

    [Fact]
    public void A_value_keeps_its_file_and_range()
    {
        var goblin = Assert.IsType<DataMap>(
            Assert.IsType<DataMap>(Root("units:\n  goblin: { name: Goblin }\n").Get("units")).Get("goblin")
        );

        Assert.Equal(At(2, 19, 2, 25), Assert.IsType<DataValue>(goblin.Get("name")).Range);
    }

    [Fact]
    public void A_flow_map_ends_after_its_closing_brace()
    {
        var root = Root("units:\n  orc: {}\n  goblin: { name: Goblin }\n");
        var units = Assert.IsType<DataMap>(root.Get("units"));

        Assert.Equal(At(2, 8, 2, 10), units.Get("orc")!.Range); // !: the line above has it
        Assert.Equal(At(3, 11, 3, 27), units.Get("goblin")!.Range);
    }

    [Fact]
    public void A_flow_list_ends_after_its_closing_bracket()
    {
        Assert.Equal(At(1, 4, 1, 15), Root("a: [1, {b: 2}]\n").Get("a")!.Range); // !: the root has `a`
    }

    [Fact]
    public void A_block_map_ends_where_its_last_value_ends_not_at_the_next_section()
    {
        var root = Root("sim:\n  ticks_per_second: 20\n\n# comment\n\nunits:\n  - goblin\n  - orc\n\n# end\n");

        Assert.Equal(At(2, 3, 2, 23), root.Get("sim")!.Range); // !: the root has both
        Assert.Equal(At(7, 3, 8, 8), root.Get("units")!.Range);
    }

    [Fact]
    public void Lists_keep_their_order()
    {
        var tags = Assert.IsType<DataList>(Root("tags: [b, a, c]\n").Get("tags"));

        Assert.Equal(
            ["b", "a", "c"],
            tags.Items.AsValueEnumerable().Select(item => Assert.IsType<DataValue>(item).Text).ToArray()
        );
    }

    [Fact]
    public void A_quoted_value_is_always_text()
    {
        var root = Root("a: \"100\"\nb: ''\n");

        Assert.True(Assert.IsType<DataValue>(root.Get("a")).Quoted);
        Assert.False(Assert.IsType<DataValue>(root.Get("b")).IsNull);
    }

    [Theory]
    [InlineData("a:\n")]
    [InlineData("a: ~\n")]
    [InlineData("a: null\n")]
    [InlineData("a: Null\n")]
    [InlineData("a: NULL\n")]
    public void Nothing_is_written_as_YAML_writes_it(string text)
    {
        Assert.True(Assert.IsType<DataValue>(Root(text).Get("a")).IsNull);
    }

    [Fact]
    public void A_missing_key_is_null()
    {
        Assert.Null(Root("a: 1\n").Get("b"));
    }

    [Fact]
    public void A_repeated_key_is_reported_at_both_places()
    {
        var (_, diagnostics) = Parse("units:\n  goblin: {}\n  orc: {}\n  goblin: {}\n");

        var error = Assert.Single(diagnostics.Errors);
        Assert.Equal(4, error.Range.Line);
        Assert.Contains("already in this map at units.yaml:2", error.Message);
    }

    [Fact]
    public void A_syntax_error_is_reported_with_its_place()
    {
        var (root, diagnostics) = Parse("sim:\n  ticks_per_second: [20\n");

        Assert.Null(root);
        var error = Assert.Single(diagnostics.Errors);
        Assert.Equal(("units.yaml", 3, 1), (error.Range.File, error.Range.Line, error.Range.Column));
    }

    [Theory]
    [InlineData("a: [x,\nb: 1\n", 1, 6)] // a list left open while typing the next key
    [InlineData("... }\n", 1, 1)] // a document's end marker, then text
    public void A_YamlDotNet_crash_without_a_place_is_reported_where_the_reading_stopped(
        string text,
        int line,
        int column
    )
    {
        // YamlDotNet throws InvalidOperationException, not YamlException, on these: a crash of
        // `check` and of the language server until they were caught.
        var (root, diagnostics) = Parse(text);

        Assert.Null(root);
        var error = Assert.Single(diagnostics.Errors);
        Assert.Equal(("units.yaml", line, column), (error.Range.File, error.Range.Line, error.Range.Column));
        Assert.Contains("can't be read past here", error.Message);
    }

    [Theory]
    [InlineData("base: &b { a: 1 }\nother: *b\n")]
    [InlineData("base: &b { a: 1 }\nother: { <<: *b }\n")]
    [InlineData("other: { <<: { a: 1 } }\n")]
    [InlineData("a: !!str 5\n")]
    [InlineData("&root ~\n")]
    public void Anchors_aliases_merge_keys_and_tags_are_refused(string text)
    {
        var (root, diagnostics) = Parse(text);

        Assert.Null(root);
        Assert.Contains("share data with `is:`", diagnostics.Errors[0].Message);
    }

    [Fact]
    public void A_quoted_double_angle_key_is_a_plain_key()
    {
        Assert.NotNull(Root("\"<<\": 1\n").Get("<<"));
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_is_an_error_not_a_crash()
    {
        var (root, diagnostics) = Parse("a: " + new string('[', 20_000));

        Assert.Null(root);
        Assert.Contains($"deeper than {DataParser.MaxDepth} levels", Assert.Single(diagnostics.Errors).Message);
    }

    [Fact]
    public void Nesting_up_to_the_limit_is_read()
    {
        var depth = DataParser.MaxDepth - 1; // the root map is the first level
        Root("a: " + new string('[', depth) + new string(']', depth) + "\n");
    }

    [Fact]
    public void A_file_holds_one_document()
    {
        var (root, diagnostics) = Parse("a: 1\n---\nb: 2\n");

        Assert.Null(root);
        Assert.Contains("one document", Assert.Single(diagnostics.Errors).Message);
    }

    [Fact]
    public void An_explicit_document_end_is_fine()
    {
        Assert.NotNull(Root("---\na: 1\n...\n").Get("a"));
    }

    [Fact]
    public void The_root_is_a_map_of_sections()
    {
        var (root, diagnostics) = Parse("- units\n");

        Assert.Null(root);
        Assert.Contains("map of sections", Assert.Single(diagnostics.Errors).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("# only a comment\n")]
    [InlineData("---\n")]
    public void A_file_with_no_content_is_an_empty_map(string text)
    {
        Assert.Empty(Root(text).Pairs);
    }

    [Fact]
    public void A_key_is_a_single_value()
    {
        var (_, diagnostics) = Parse("? [a, b]\n: 1\n");

        Assert.Contains("single word or number", Assert.Single(diagnostics.Errors).Message);
    }
}
