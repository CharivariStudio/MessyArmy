using System.Text;
using System.Text.Json.Nodes;
using Loum.Authoring;

namespace Loum.Tests.Authoring;

/// <summary>The designers' language server (decision 81): its wire, its diagnostics, its completion and hover.</summary>
public sealed class LanguageServerTests : IDisposable
{
    private const string Valid =
        "sim: { ticks_per_second: 20 }\nfamilies:\n  types:\n    brute: { traits: {} }\nfactions:\n  types:\n    orc: { is: brute, traits: {} }\n";

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("loum-lsp-");
    private readonly MemoryStream _output = new();
    private readonly LanguageServer _server;

    public LanguageServerTests()
    {
        File.WriteAllText(Path.Combine(_folder.FullName, "data.yaml"), Valid);
        _server = new LanguageServer(
            _folder.FullName,
            LoumGame.Definition,
            _folder.FullName,
            new LspConnection(Stream.Null, _output)
        );
        _server.Handle(Request(1, "initialize", new JsonObject()));
        Sent(); // the capabilities
    }

    public void Dispose()
    {
        _output.Dispose();
        _folder.Delete(recursive: true);
    }

    private string Uri => new Uri(Path.Combine(_folder.FullName, "data.yaml")).AbsoluteUri;

    private static JsonObject Request(int id, string method, JsonObject parameters) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["id"] = id,
            ["method"] = method,
            ["params"] = parameters,
        };

    private static JsonObject Notification(string method, JsonObject parameters) =>
        new()
        {
            ["jsonrpc"] = "2.0",
            ["method"] = method,
            ["params"] = parameters,
        };

    // Every message the server wrote since the last call, read back through the same framing.
    private List<JsonObject> Sent()
    {
        _output.Position = 0;
        var reader = new LspConnection(new MemoryStream(_output.ToArray()), Stream.Null);
        var messages = new List<JsonObject>();
        while (reader.Read() is { } message)
            messages.Add(message);
        _output.SetLength(0);
        return messages;
    }

    private void Open(string text, string? uri = null) =>
        _server.Handle(
            Notification(
                "textDocument/didOpen",
                new JsonObject
                {
                    ["textDocument"] = new JsonObject
                    {
                        ["uri"] = uri ?? Uri,
                        ["languageId"] = "yaml",
                        ["version"] = 1,
                        ["text"] = text,
                    },
                }
            )
        );

    private void Change(string text) =>
        _server.Handle(
            Notification(
                "textDocument/didChange",
                new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = Uri, ["version"] = 2 },
                    ["contentChanges"] = new JsonArray(new JsonObject { ["text"] = text }),
                }
            )
        );

    // The diagnostics published for data.yaml by loading now.
    private JsonArray Published()
    {
        _server.Publish();
        var message = Assert.Single(Sent(), m => (string?)m["method"] == "textDocument/publishDiagnostics");
        Assert.Equal(Uri, (string?)message["params"]!["uri"]);
        return message["params"]!["diagnostics"]!.AsArray();
    }

    // The labels completion offers at the `|` of `text`, which is opened without it.
    private List<string> Complete(string text)
    {
        var lines = text.Split('\n');
        var line = Array.FindIndex(lines, l => l.Contains('|', StringComparison.Ordinal));
        var character = lines[line].IndexOf('|', StringComparison.Ordinal);
        Open(text.Replace("|", "", StringComparison.Ordinal));
        _server.Handle(Request(7, "textDocument/completion", Position(line, character)));
        var reply = Assert.Single(Sent());
        return
        [
            .. reply["result"]!["items"]!.AsArray().AsValueEnumerable().Select(static item => (string)item!["label"]!),
        ];
    }

    private JsonObject Position(int line, int character) =>
        new()
        {
            ["textDocument"] = new JsonObject { ["uri"] = Uri },
            ["position"] = new JsonObject { ["line"] = line, ["character"] = character },
        };

    [Fact]
    public void A_frame_carries_its_length_in_bytes_and_reads_back_whole()
    {
        var stream = new MemoryStream();
        var connection = new LspConnection(Stream.Null, stream);

        connection.Write(new JsonObject { ["message"] = "déjà → vu" });
        var first = stream.ToArray();
        connection.Write(new JsonObject { ["n"] = 2 });

        var header = Encoding.ASCII.GetString(first).Split("\r\n\r\n")[0];
        var body = first.Length - header.Length - 4;
        Assert.Equal($"Content-Length: {body.ToString(System.Globalization.CultureInfo.InvariantCulture)}", header);
        var reader = new LspConnection(new MemoryStream(stream.ToArray()), Stream.Null);
        Assert.Equal("déjà → vu", (string?)reader.Read()!["message"]);
        Assert.Equal(2, (int?)reader.Read()!["n"]);
        Assert.Null(reader.Read());
    }

    [Fact]
    public void A_frame_reads_with_other_headers_in_any_case()
    {
        var bytes = Encoding.UTF8.GetBytes(
            "content-length: 8\r\nContent-Type: application/vscode-jsonrpc; charset=utf-8\r\n\r\n{\"a\":1}\n"
        );

        var message = new LspConnection(new MemoryStream(bytes), Stream.Null).Read();

        Assert.Equal(1, (int?)message!["a"]);
    }

    [Fact]
    public void A_frame_without_its_length_is_refused()
    {
        var bytes = Encoding.ASCII.GetBytes("Content-Type: x\r\n\r\n{}");

        Assert.Throws<InvalidDataException>(() => new LspConnection(new MemoryStream(bytes), Stream.Null).Read());
    }

    [Fact]
    public void Initialize_announces_full_sync_completion_and_hover()
    {
        var server = new LanguageServer(
            _folder.FullName,
            LoumGame.Definition,
            "",
            new LspConnection(Stream.Null, _output)
        );

        server.Handle(Request(1, "initialize", new JsonObject()));

        var capabilities = Assert.Single(Sent())["result"]!["capabilities"]!;
        Assert.Equal(1, (int?)capabilities["textDocumentSync"]!["change"]);
        Assert.NotNull(capabilities["completionProvider"]);
        Assert.True((bool?)capabilities["hoverProvider"]);
    }

    [Fact]
    public void A_stale_server_says_so_at_the_top_of_each_file()
    {
        // Decision 233: a published server built from other sources than the repository's.
        var server = new LanguageServer(
            _folder.FullName,
            LoumGame.Definition,
            _folder.FullName,
            new LspConnection(Stream.Null, _output),
            stale: true
        );
        server.Handle(Request(1, "initialize", new JsonObject()));
        Sent();

        server.Publish();

        var message = Assert.Single(Sent(), m => (string?)m["method"] == "textDocument/publishDiagnostics");
        var diagnostic = Assert.Single(message["params"]!["diagnostics"]!.AsArray());
        Assert.Equal(2, (int?)diagnostic!["severity"]);
        Assert.Equal(0, (int?)diagnostic["range"]!["start"]!["line"]);
        Assert.StartsWith(
            "This language server is from an older build",
            (string?)diagnostic["message"],
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void An_error_is_published_red_at_its_range_in_lsp_positions_with_checks_message()
    {
        Open(Valid.Replace("is: brute", "is: brut", StringComparison.Ordinal));

        var diagnostic = Assert.Single(Published());

        // `check` says data.yaml:7:16: LSP counts lines and columns from 0, the end exclusive.
        Assert.Equal(1, (int?)diagnostic!["severity"]);
        Assert.Equal("`brut` isn't in `families`: did you mean `brute`?", (string?)diagnostic["message"]);
        var range = diagnostic["range"]!;
        Assert.Equal(6, (int?)range["start"]!["line"]);
        Assert.Equal(15, (int?)range["start"]!["character"]);
        Assert.Equal(6, (int?)range["end"]!["line"]);
        Assert.Equal(19, (int?)range["end"]!["character"]);
    }

    [Fact]
    public void A_stat_with_zones_in_a_zones_own_block_is_published_at_its_range_not_as_the_loader_failing()
    {
        Open(
            Valid
                + "\ntraits:\n  types:\n    calm: { stats: { value: { start: 0, zones: { a: { from: 0, stats: { value: { start: 0, zones: { b: 0 } } } } } } } }\n"
        );

        var published = Published();
        var messages = published.AsValueEnumerable().Select(static d => (string?)d!["message"]).ToArray(); // !: each is a diagnostic

        Assert.Contains(
            "`a.value`'s zone `b` has no trait: a zone is written with its trait (decision 180).",
            messages
        );
        var zone = published[
            Array.IndexOf(
                messages,
                "`a.value`'s zone `b` has no trait: a zone is written with its trait (decision 180)."
            )
        ];
        Assert.Equal(Valid.Split('\n').Length + 2, (int?)zone!["range"]!["start"]!["line"]); // !: a diagnostic has its range
    }

    [Fact]
    public void What_has_no_code_yet_is_published_as_information_with_its_subject()
    {
        Open(Valid.Replace("brute: { traits: {} }", "brute: { traits: { fly: {} } }", StringComparison.Ordinal));

        var diagnostic = Assert.Single(Published());

        Assert.Equal(3, (int?)diagnostic!["severity"]); // decision 81's blue
        Assert.Equal("`fly` isn't implemented yet", (string?)diagnostic["message"]);
        Assert.Equal("fly", (string?)diagnostic["code"]);
        Assert.Equal(3, (int?)diagnostic["range"]!["start"]!["line"]);
        Assert.Equal(23, (int?)diagnostic["range"]!["start"]!["character"]);
    }

    [Fact]
    public void A_warning_is_published_yellow()
    {
        var warning = new Diagnostic(Severity.Warning, "careful", new SourceRange("data.yaml", 2, 3, 2, 8));

        var item = LanguageServer.ToLsp(warning);

        Assert.Equal(2, (int?)item["severity"]);
        Assert.Equal(1, (int?)item["range"]!["start"]!["line"]);
        Assert.Equal(2, (int?)item["range"]!["start"]!["character"]);
        Assert.Equal(7, (int?)item["range"]!["end"]!["character"]);
    }

    [Fact]
    public void An_open_buffer_is_loaded_in_place_of_its_file()
    {
        Open(Valid);
        Assert.Empty(Published()); // an open file always gets its list
        Change(Valid.Replace("is: brute", "is: brut", StringComparison.Ordinal));

        Assert.Single(Published());
        Assert.DoesNotContain(
            "brut,",
            File.ReadAllText(Path.Combine(_folder.FullName, "data.yaml")),
            StringComparison.Ordinal
        );
    }

    [Fact]
    public void A_file_whose_diagnostics_are_fixed_gets_an_empty_list()
    {
        Open(Valid.Replace("is: brute", "is: brut", StringComparison.Ordinal));
        Assert.Single(Published());

        Change(Valid);

        Assert.Empty(Published());
    }

    [Fact]
    public void A_closed_buffer_gives_its_file_back()
    {
        Open(Valid.Replace("is: brute", "is: brut", StringComparison.Ordinal));
        Assert.Single(Published());

        _server.Handle(
            Notification(
                "textDocument/didClose",
                new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Uri } }
            )
        );

        Assert.True(_server.Dirty);
        Assert.Empty(Published()); // the file on disk is valid
    }

    [Fact]
    public void A_file_opened_under_another_spelling_of_its_uri_keeps_its_diagnostics()
    {
        var broken = Valid.Replace("is: brute", "is: brut", StringComparison.Ordinal);
        File.WriteAllText(Path.Combine(_folder.FullName, "data.yaml"), broken);
        Assert.Single(Published()); // closed: under the uri the server spells

        // The same file as an editor may spell it: VS Code writes Windows' `C:` as `c%3A`.
        Open(broken, Uri.Replace("data.yaml", "dat%61.yaml", StringComparison.Ordinal));
        _server.Publish();

        // An editor shows a file's last list, under either spelling: it's the error, not an empty one.
        var last = Sent().AsValueEnumerable().Last(m => (string?)m["method"] == "textDocument/publishDiagnostics");
        Assert.Single(last["params"]!["diagnostics"]!.AsArray());
    }

    [Fact]
    public void Sections_are_completed_at_the_root()
    {
        var labels = Complete("sim: { ticks_per_second: 20 }\nun|\n");

        Assert.Contains("units", labels);
        Assert.Contains("factions", labels);
        Assert.Contains("traits", labels); // Loum's own
    }

    [Fact]
    public void An_entrys_fields_are_completed()
    {
        var labels = Complete("units:\n  types:\n    grunt:\n      r|\n");

        Assert.Equal(["look", "is", "traits", "shared", "rival", "cost"], labels);
    }

    [Fact]
    public void Only_the_traits_declared_on_the_section_are_completed_under_traits()
    {
        var onUnits = Complete("units:\n  types:\n    grunt:\n      traits:\n        |\n");
        var onFactions = Complete("factions:\n  types:\n    orc:\n      traits: { m| }\n");

        Assert.Contains("needs", onUnits);
        Assert.Contains("mobile", onUnits);
        Assert.Contains("include", onUnits);
        Assert.Contains("moods", onFactions);
        Assert.DoesNotContain("needs", onFactions); // decision 95: needs is on units only
        Assert.DoesNotContain("mobile", onFactions);
    }

    [Fact]
    public void A_traits_fields_and_a_rates_keys_are_completed()
    {
        Assert.Equal(
            ["start", "decay"],
            Complete("units:\n  types:\n    grunt:\n      traits:\n        needs:\n          hunger: { | }\n")
        );
        Assert.Equal(
            ["amount", "every"],
            Complete(
                "units:\n  types:\n    grunt:\n      traits:\n        needs:\n          hunger: { decay: { a| } }\n"
            )
        );
    }

    [Fact]
    public void A_blocks_fields_are_completed_at_any_depth()
    {
        const string Works = "units:\n  types:\n    grunt:\n      traits:\n        works:\n";

        Assert.Equal(["pace", "needs"], Complete(Works + "          |\n"));
        Assert.Equal(["points", "crew", "goods", "watched", "tier"], Complete(Works + "          needs: { | }\n")); // decision 501
        Assert.Equal(["level", "bonus"], Complete(Works + "          needs: { tier: { | } }\n"));
        Assert.Contains("grunt", Complete(Works + "          needs: { crew: { | } }\n")); // an id map inside a block
    }

    [Fact]
    public void A_quota_offers_its_sections_ids_and_any()
    {
        const string Sites =
            "families:\n  types:\n    brute: {}\n    mage: {}\nunits:\n  types:\n    grunt:\n      traits:\n        sites:\n";

        Assert.Equal(["brute", "mage", "any"], Complete(Sites + "          crew: { | }\n")); // decision 502
        Assert.Equal(["brute", "mage", "any"], Complete(Sites + "          start: { families: { | } }\n")); // in a block
    }

    [Fact]
    public void A_quotas_value_alone_is_offered_no_id()
    {
        // `crew: mage` isn't a quota: its value alone is a number, `{ any: n }` (decision 502).
        Assert.Empty(
            Complete(
                "families:\n  types:\n    mage: {}\nunits:\n  types:\n    grunt:\n      traits:\n        sites:\n          crew: |\n"
            )
        );
    }

    [Theory]
    [InlineData(
        5,
        11,
        "ids in `families`, each with a count of units, and `any`, units of any of them on top; a number alone is `any`'s, at least 1"
    )]
    [InlineData(
        5,
        29,
        "**any**: units of any entry of `families`, on top of the named ones' counts (decision 502), at least 1"
    )]
    [InlineData(6, 32, "**any**: units of any entry of `families`")]
    public void Hover_shows_a_quotas_kind_and_its_any(int line, int character, string expected)
    {
        Open(
            "units:\n  types:\n    grunt:\n      traits:\n        sites:\n          crew: { brute: 2, any: 3 }\n          start: { families: { any: 1 } }\n"
        );

        _server.Handle(Request(4, "textDocument/hover", Position(line, character)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"]; // !: a hover's reply holds its contents
        Assert.Contains(expected, contents, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(5, 11, "a block: `needs: { points: ..., crew: ..., goods: ..., watched: ..., tier: ... }`")]
    [InlineData(6, 21, "a whole number, at least 1")]
    public void Hover_shows_a_blocks_kind_and_a_field_inside_it(int line, int character, string expected)
    {
        Open(
            "units:\n  types:\n    grunt:\n      traits:\n        works:\n          needs:\n            tier: { level: 1 }\n"
        );

        _server.Handle(Request(4, "textDocument/hover", Position(line, character)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"];
        Assert.Contains(expected, contents, StringComparison.Ordinal);
    }

    [Fact]
    public void A_keyed_traits_keys_come_from_the_data()
    {
        var labels = Complete(
            "units:\n  types:\n    a:\n      traits:\n        needs: { hunger: { start: 1 }, sleep: { start: 1 } }\n    b:\n      traits:\n        needs:\n          |\n"
        );

        Assert.Equal(["hunger", "sleep"], labels);
    }

    [Fact]
    public void An_is_offers_the_ids_of_its_section()
    {
        var labels = Complete(Valid + "units:\n  types:\n    grunt:\n      is: o|\n");

        Assert.Equal(["orc"], labels);
    }

    [Fact]
    public void A_condition_offers_traits_zones_and_qualified_ids()
    {
        const string Data = """
            traits:
              types:
                calm: {}
                joy:
                  stats:
                    value:
                      start: 0
                      zones: { sad: { from: 0 }, glad: { from: 50 } }
            families:
              types:
                brute:
                  traits:
                    while:
                      - when: { has: | }
            """;

        Assert.Equal(["calm", "joy", "glad", "sad"], Complete(Data.Replace("\r\n", "\n", StringComparison.Ordinal))); // named traits, then zones
        Assert.Contains(
            "families.brute",
            Complete(
                Data.Replace("{ has: | }", "{ is: f| }", StringComparison.Ordinal)
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
            )
        );
        Assert.Equal(
            ["glad", "sad"],
            Complete(
                Data.Replace("{ has: | }", "{ min: | }", StringComparison.Ordinal)
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
            )
        );
        Assert.Equal(
            ["joy.value"],
            Complete(
                Data.Replace("{ has: | }", "{ stat: | }", StringComparison.Ordinal)
                    .Replace("\r\n", "\n", StringComparison.Ordinal)
            )
        );
    }

    [Fact]
    public void A_trait_is_offered_no_tune_of_itself_nor_a_zone_any_tune()
    {
        // Decision 304: a trait writes its own stats under `stats:`; a zone holds no stat.
        var own = Complete(
            "traits:\n  types:\n    calm: { stats: { value: { start: 0 } } }\n    joy:\n      stats: { value: { start: 0 } }\n      |\n"
        );
        var zone = Complete(
            "traits:\n  types:\n    calm: { stats: { value: { start: 0 } } }\n    joy:\n      stats:\n        value:\n          start: 0\n          zones:\n            sad:\n              |\n"
        );

        Assert.Contains("calm", own);
        Assert.DoesNotContain("joy", own);
        Assert.DoesNotContain("calm", zone);
        Assert.DoesNotContain("joy", zone);
    }

    [Fact]
    public void Include_offers_the_named_traits_in_a_list()
    {
        var labels = Complete(
            "traits:\n  types:\n    calm: {}\n    brave: {}\nunits:\n  types:\n    grunt:\n      traits: { include: [calm, b|] }\n"
        );

        Assert.Equal(["brave", "calm"], labels);
    }

    [Fact]
    public void A_completion_replaces_what_was_typed_dots_included()
    {
        Open(
            "families:\n  types:\n    brute: {}\nfactions:\n  types:\n    orc:\n      traits:\n        while: [ { when: { is: families.br } } ]\n"
        );

        _server.Handle(Request(3, "textDocument/completion", Position(7, 42)));

        var item = Assert.Single(
            Assert.Single(Sent())["result"]!["items"]!.AsArray(),
            item => (string?)item!["label"] == "families.brute"
        )!;
        Assert.Equal("families.brute", (string?)item["textEdit"]!["newText"]);
        Assert.Equal(31, (int?)item["textEdit"]!["range"]!["start"]!["character"]);
        Assert.Equal(42, (int?)item["textEdit"]!["range"]!["end"]!["character"]);
    }

    [Theory]
    // A one-block section's fields.
    [InlineData("sim:\n  t|\n", "ticks_per_second")]
    // A named trait: written flat, any trait, its look, its stats (decision 304); a stat's fields,
    // its margin and zones among them (decision 286); a zone's bound, look and traits; a trait's
    // stats tuned by its name (decision 283).
    [InlineData("traits:\n  types:\n    calm:\n      |\n", "look,include,needs,moods,stats")]
    [InlineData(
        "traits:\n  types:\n    calm:\n      stats: { value: { | } }\n",
        "start,min,max,decay,fixed,margin,zones"
    )]
    [InlineData(
        "traits:\n  types:\n    calm:\n      stats:\n        value:\n          |\n",
        "start,decay,margin,zones"
    )]
    [InlineData(
        "traits:\n  types:\n    joy:\n      stats:\n        value:\n          zones:\n            sad:\n              |\n",
        "from,look,include,mobile"
    )]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nunits:\n  types:\n    a:\n      traits:\n        |\n",
        "joy,needs,include"
    )]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nunits:\n  types:\n    a:\n      traits:\n        joy: { | }\n",
        "stats"
    )]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 }, mood: { start: 0 } } }\nunits:\n  types:\n    a:\n      traits:\n        joy: { stats: { | } }\n",
        "mood,value"
    )]
    // Neither a trait's own name, which writes its stats, nor in a zone, which holds none (decision 304).
    [InlineData("traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\n    calm:\n      |\n", "joy")]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nunits:\n  types:\n    a:\n      traits:\n        joy: { stats: { value: { d| } } }\n",
        "decay"
    )]
    // A section's look_schema: its fields' types; an entry's look: the schema's fields.
    [InlineData("units:\n  look_schema:\n    name: t|\n", "text,color,texture")]
    [InlineData("units:\n  look_schema: { name: text }\n  types:\n    grunt:\n      look:\n        |\n", "name")]
    // Inside a block (decision 518): its fields' types; an entry's block, its fields, a block's in it too.
    [InlineData("units:\n  look_schema:\n    badge:\n      icon: t|\n", "text,texture")]
    [InlineData(
        "units:\n  look_schema: { name: text, badge: { icon: texture, frame: { edge: texture } } }\n  types:\n    grunt:\n      look:\n        badge:\n          |\n",
        "icon,frame"
    )]
    [InlineData(
        "units:\n  look_schema: { badge: { frame: { edge: texture } } }\n  types:\n    grunt:\n      look: { badge: { frame: { | } } }\n",
        "edge"
    )]
    // A section's keys (decisions 285 and 327): its entries, its look schema, its own block of
    // traits, the block its types share.
    [InlineData("units:\n  |\n", "types,look_schema,traits,shared")]
    // A shared block's traits, those read there (decision 327), their fields and an enum's values.
    [InlineData("factions:\n  shared:\n    average: [ { | } ]\n", "stat,by")]
    [InlineData("factions:\n  types:\n    orc:\n      shared: { average: [ { by: | } ] }\n", "templates,units")]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nfactions:\n  shared:\n    average: [ { stat: | } ]\n",
        "joy.value"
    )]
    [InlineData("units:\n  traits:\n    |\n", "needs,include,modifiers,while")]
    [InlineData("traits:\n  |\n", "types,look_schema")]
    // A while's keys, a grant's keys and receivers, a modifier's keys and stats.
    [InlineData("units:\n  types:\n    a:\n      traits:\n        while:\n          - |\n", "when,grants")]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        while:\n          - grants: { | }\n",
        "scope,include,modifiers,stacks"
    )]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        while:\n          - grants: { scope: | }\n",
        "self,type,faction,family"
    )]
    [InlineData(
        "traits:\n  types:\n    calm: {}\nunits:\n  types:\n    a:\n      traits:\n        while:\n          - grants: { include: | }\n",
        "calm"
    )]
    [InlineData(
        "traits:\n  types:\n    calm: {}\nunits:\n  types:\n    a:\n      traits:\n        while:\n          - grants:\n              include: [|]\n",
        "calm"
    )]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nunits:\n  types:\n    b:\n      traits:\n        while:\n          - grants:\n              modifiers: [ { stat: | } ]\n",
        "joy.value,joy.value.decay,joy.value.min,joy.value.max"
    )]
    [InlineData("units:\n  types:\n    a:\n      traits:\n        modifiers: [ { | } ]\n", "stat,flat,percent")]
    // A choice's keys (decision 324); a game's line trait, its stat with its parts (decisions 318 and 322).
    [InlineData("units:\n  types:\n    a:\n      traits:\n        doses: { | }\n", "flat,percent")]
    [InlineData(
        "traits:\n  types:\n    joy: { stats: { value: { start: 0 } } }\nunits:\n  types:\n    b:\n      traits:\n        marks: [ { stat: | } ]\n",
        "joy.value,joy.value.decay"
    )]
    [InlineData("units:\n  types:\n    a:\n      traits:\n        while:\n          - grants: { | }\n", "marks")]
    [InlineData("units:\n  types:\n    a:\n      traits:\n        include: |\n", "")]
    [InlineData(
        "traits:\n  types:\n    calm: {}\nunits:\n  types:\n    a:\n      traits:\n        include:\n          - |\n",
        "calm"
    )]
    // Conditions nested in `not` and `any`, and a block list of ids.
    [InlineData(
        "traits:\n  types:\n    calm: {}\nunits:\n  types:\n    a:\n      traits:\n        while:\n          - when: { not: { has: | } }\n",
        "calm"
    )]
    [InlineData(
        "traits:\n  types:\n    calm: {}\nunits:\n  types:\n    a:\n      traits:\n        while:\n          - when:\n              has:\n                - |\n",
        "calm"
    )]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        while:\n          - when: { scope: | }\n",
        "self,faction"
    )]
    // A field naming an id; a one-block section's ids.
    [InlineData("factions:\n  types:\n    orc: {}\nunits:\n  types:\n    a:\n      rival: |\n", "orc")]
    [InlineData("units:\n  types:\n    grunt: {}\nrules:\n  leader: |\n", "grunt")]
    [InlineData("units:\n  types:\n    grunt: {}\nrules:\n  garrison: { | }\n", "grunt")]
    // Nothing known: a section nobody declares, a trait that isn't there.
    [InlineData("buildings:\n  a:\n    |\n", "")]
    [InlineData("units:\n  types:\n    a:\n      traits:\n        flying:\n          |\n", "")]
    public void Completion_follows_the_declarations_and_the_data(string text, string expected)
    {
        var labels = Complete(text);

        if (expected.Length == 0)
            Assert.Empty(labels.AsValueEnumerable().Where(static l => l != "include").ToArray());
        foreach (var label in expected.Split(',', StringSplitOptions.RemoveEmptyEntries))
            Assert.Contains(label, labels);
    }

    [Theory]
    [InlineData("traits:\n  |\n")] // named traits (decision 291)
    [InlineData("probes:\n  |\n")] // entries holding no traits
    public void A_section_whose_entries_cant_hold_a_block_isnt_offered_one(string text)
    {
        var labels = Complete(text);

        Assert.Contains("types", labels);
        Assert.DoesNotContain("traits", labels);
    }

    [Fact]
    public void A_block_where_none_can_be_offers_no_traits()
    {
        Assert.Empty(
            Complete("traits:\n  traits:\n    |\n").AsValueEnumerable().Where(static l => l != "include").ToArray()
        );
    }

    [Theory]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        needs: {}\n",
        4,
        9,
        "**needs**: a trait, one entry per need"
    )]
    [InlineData("units:\n  types:\n    a:\n      traits:\n        drafts: {}\n", 4, 9, "No `Bake` yet")]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        needs: { hunger: { decay: {} } }\n",
        4,
        29,
        "**decay**: a rate"
    )]
    [InlineData("units:\n  traits:\n    needs: {}\n", 2, 5, "**needs**: a trait, one entry per need")]
    [InlineData("units:\n  types: {}\n", 1, 3, "**types**: the section's entries")]
    [InlineData(
        "traits:\n  types:\n    joy:\n      stats:\n        value:\n          zones: {}\n",
        5,
        11,
        "**zones**: names, each with a number with at most two decimals"
    )]
    [InlineData(
        "traits:\n  types:\n    joy:\n      stats: { value: { fixed: true } }\n",
        3,
        26,
        "**fixed**: `true` or `false`"
    )]
    [InlineData("templates:\n  types:\n    a:\n      tiers: {}\n", 3, 7, "(optional)")]
    [InlineData(
        "units:\n  types:\n    a:\n      traits:\n        doses: { flat: 1 }\n",
        4,
        19,
        "**flat**: one of: `flat`, a number with at most two decimals, between -100 and 100; `percent`"
    )]
    [InlineData(
        "units:\n  traits:\n    marks: []\n",
        2,
        5,
        "**marks**: a trait, a list of marks that add up (decision 318)"
    )]
    [InlineData(
        "plots:\n  types:\n    a:\n      rows: []\n",
        3,
        7,
        "**rows**: rows of sub-tiles, each `x` blocked or `.` free"
    )]
    [InlineData(
        "plots:\n  types:\n    a:\n      grid: []\n",
        3,
        7,
        "**grid**: rows of tiles, each `#` covered or `.` free (optional)"
    )]
    [InlineData("factions:\n  shared:\n    average: []\n", 1, 3, "**shared**: the traits the section's types share")]
    [InlineData("factions:\n  shared:\n    average: []\n", 2, 5, "Only in a type's `shared` block (decision 328).")]
    [InlineData(
        "factions:\n  shared:\n    average: [ { by: units } ]\n",
        2,
        17,
        "**by**: one of `templates` or `units` (optional)"
    )]
    // A look's block and a field in it (decision 518).
    [InlineData(
        "units:\n  look_schema: { badge: { icon: texture } }\n  types:\n    a:\n      look:\n        badge:\n          icon: x\n",
        5,
        9,
        "**badge**: a block of the section's `look_schema`, a map of its fields"
    )]
    [InlineData(
        "units:\n  look_schema: { badge: { icon: texture } }\n  types:\n    a:\n      look:\n        badge:\n          icon: x\n",
        6,
        11,
        "**icon**: a field of the section's `look_schema`"
    )]
    public void Hover_shows_a_traits_or_a_fields_kind(string text, int line, int character, string expected)
    {
        Open(text);

        _server.Handle(Request(4, "textDocument/hover", Position(line, character)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"];
        Assert.Contains(expected, contents, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("units:\n  types:\n    a:\n      is: orc\n", 3, 11)] // a value, not a key
    [InlineData("units:\n  types:\n    a:\n      flying: 1\n", 3, 8)] // a key nobody declares
    [InlineData("units:\n  types:\n    a:\n\n", 3, 0)] // nothing under the cursor
    [InlineData("traits:\n  traits: {}\n", 1, 3)] // named traits have no section block (decision 291)
    public void Hover_on_anything_else_shows_nothing(string text, int line, int character)
    {
        Open(text);

        _server.Handle(Request(4, "textDocument/hover", Position(line, character)));

        Assert.Null(Assert.Single(Sent())["result"]);
    }

    [Fact]
    public void A_document_outside_the_folder_gets_nothing()
    {
        var outside = new Uri(Path.Combine(Path.GetTempPath(), "elsewhere.yaml")).AbsoluteUri;
        _server.Handle(
            Notification(
                "textDocument/didOpen",
                new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = outside, ["text"] = "units: {" },
                }
            )
        );
        _server.Handle(
            Request(
                5,
                "textDocument/completion",
                new JsonObject
                {
                    ["textDocument"] = new JsonObject { ["uri"] = outside },
                    ["position"] = new JsonObject { ["line"] = 0, ["character"] = 0 },
                }
            )
        );

        Assert.False(_server.Dirty);
        Assert.Null(Assert.Single(Sent())["result"]);
    }

    [Fact]
    public void A_request_before_initialize_is_refused()
    {
        var server = new LanguageServer(
            _folder.FullName,
            LoumGame.Definition,
            "",
            new LspConnection(Stream.Null, _output)
        );

        server.Handle(Request(1, "textDocument/hover", new JsonObject()));

        Assert.Equal(-32002, (int?)Assert.Single(Sent())["error"]!["code"]);
    }

    [Fact]
    public void A_request_missing_its_fields_gets_an_error_and_the_server_goes_on()
    {
        _server.Handle(Request(6, "textDocument/completion", new JsonObject()));
        _server.Handle(Request(7, "shutdown", new JsonObject()));

        var replies = Sent();
        Assert.Equal(-32602, (int?)replies[0]["error"]!["code"]);
        Assert.Equal(7, (int?)replies[1]["id"]);
        Assert.False(_server.Handle(Notification("exit", new JsonObject())));
        Assert.Equal(0, _server.ExitCode);
    }

    [Fact]
    public void A_shared_block_completes_only_the_traits_read_there()
    {
        // Decisions 287, 289, 327, 332 and 342: averages, modifiers, includes, `while`s, the traits a
        // type holds as one (the test game's moods) and hooks (its declared `poke`) are read there;
        // any other trait is new there or never shared.
        string[] read = ["average", "modifiers", "moods", "include", "while", "on_poke"];
        Assert.Equal(read, Complete("factions:\n  shared:\n    |\n"));
        Assert.Equal(read, Complete("factions:\n  types:\n    orc:\n      shared:\n        |\n"));
        Assert.Contains("when", Complete("factions:\n  shared:\n    while:\n      - |\n"));
        Assert.Contains(
            "calm",
            Complete("traits:\n  types:\n    calm: {}\nfactions:\n  shared:\n    include: [ | ]\n")
        );
        Assert.Empty(Complete("factions:\n  shared:\n    needs: { | }\n"));
        Assert.DoesNotContain("average", Complete("factions:\n  types:\n    orc:\n      traits:\n        |\n")); // decision 328
        Assert.DoesNotContain("average", Complete("units:\n  traits:\n    |\n"));
        Assert.DoesNotContain(
            "average",
            Complete("units:\n  types:\n    a:\n      traits:\n        while:\n          - grants: { | }\n")
        );
        Assert.DoesNotContain("shared", Complete("templates:\n  |\n")); // its struct declares no Shared
        Assert.Empty(Complete("templates:\n  shared:\n    |\n"));
    }

    [Fact]
    public void A_block_completes_its_hooks_their_verbs_and_each_verbs_fields()
    {
        // Decisions 339, 341 and 342: a hook for each zone's entering and leaving and each declared
        // event, in a block and in `shared`; a hook's verbs; a verb's fields with `scope` and `chance`.
        const string Data = """
            traits:
              types:
                joy:
                  stats:
                    value:
                      start: 0
                      zones: { sad: { from: 0 }, glad: { from: 50 } }
            families:
              types:
                brute:
                  POINT
            """;
        string[] Labels(string point) => [.. Complete(Data.Replace("POINT", point, StringComparison.Ordinal))];

        var keys = Labels("traits:\n        |");
        Assert.Contains("on_enter_sad", keys);
        Assert.Contains("on_exit_glad", keys);
        Assert.Contains("on_poke", keys); // the test game's declared event
        Assert.Contains("on_enter_glad", Labels("shared:\n        |"));
        Assert.Contains("add", Labels("traits:\n        on_enter_sad:\n          - |"));
        var fields = Labels("traits:\n        on_enter_sad:\n          - add: { | }");
        Assert.Contains("stat", fields);
        Assert.Contains("amount", fields);
        Assert.Contains("flat", fields); // e1-2's form, read now
        Assert.Contains("scope", fields);
        Assert.Contains("chance", fields);
        Assert.Contains("faction", Labels("traits:\n        on_enter_sad:\n          - add: { scope: | }"));
        // Decision 249: the named traits' `add` and `remove`, their list of traits.
        Assert.Contains("remove", Labels("traits:\n        on_enter_sad:\n          - |"));
        Assert.Contains("traits", fields);
        Assert.Contains("joy", Labels("traits:\n        on_enter_sad:\n          - remove: { traits: [ | ] }"));
    }

    [Fact]
    public void A_named_trait_completes_its_cap_on_stacks()
    {
        // Decision 264: `stacks` beside its `look`.
        Assert.Contains("stacks", Complete("traits:\n  types:\n    scar:\n      |\n"));
    }

    [Fact]
    public void Nothing_is_completed_in_a_comment()
    {
        Assert.Empty(Complete("units:\n  types:\n    grunt: # a |\n"));
    }

    [Fact]
    public void Hover_on_a_field_shows_its_kind()
    {
        Open("units:\n  types:\n    grunt:\n      is: orc\n");

        _server.Handle(Request(4, "textDocument/hover", Position(3, 7)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"];
        Assert.StartsWith("**is**: the entry it is, in `factions`", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void Hover_on_a_zones_own_hook_says_whom_it_fires_on()
    {
        // Decision 343: units only, a type reacting through its `shared` block.
        Open(
            "traits:\n  types:\n    joy:\n      stats:\n        value:\n          zones:\n            sad:\n              from: 0\n              on_enter_sad: []\n"
        );

        _server.Handle(Request(4, "textDocument/hover", Position(8, 16)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"];
        Assert.Equal(
            "**on_enter_sad**: effects run on entering `sad`, on each unit holding it, never on a type whose average or own stat enters it: a type's are written in its `shared` block (decision 343)",
            contents
        );
    }

    [Fact]
    public void Hover_on_a_section_shows_its_doc_comment()
    {
        Open("traits: {}\n");

        _server.Handle(Request(4, "textDocument/hover", Position(0, 2)));

        var contents = (string?)Assert.Single(Sent())["result"]!["contents"]!["value"];
        Assert.Contains("A named trait (decisions 154, 165 and 167)", contents, StringComparison.Ordinal);
    }

    [Fact]
    public void A_request_it_doesnt_serve_gets_an_error_and_a_notification_nothing()
    {
        _server.Handle(Notification("$/cancelRequest", new JsonObject()));
        _server.Handle(Request(9, "textDocument/definition", new JsonObject()));

        var reply = Assert.Single(Sent());
        Assert.Equal(9, (int?)reply["id"]);
        Assert.Equal(-32601, (int?)reply["error"]!["code"]);
    }

    [Fact]
    public void Serve_answers_until_exit_and_exits_0_after_shutdown()
    {
        var input = new MemoryStream();
        var client = new LspConnection(Stream.Null, input);
        client.Write(Request(1, "initialize", new JsonObject()));
        client.Write(Request(2, "shutdown", new JsonObject()));
        client.Write(Notification("exit", new JsonObject()));
        input.Position = 0;
        var output = new MemoryStream();

        var code = LanguageServer.Serve(
            _folder.FullName,
            LoumGame.Definition,
            "",
            input,
            output,
            TextWriter.Null,
            TimeSpan.Zero
        );

        Assert.Equal(0, code);
        var reader = new LspConnection(new MemoryStream(output.ToArray()), Stream.Null);
        Assert.Equal(1, (int?)reader.Read()!["id"]);
        Assert.Equal(2, (int?)reader.Read()!["id"]);
    }

    [Fact]
    public void A_list_left_open_while_typing_is_an_error_not_a_crash()
    {
        Open(Valid + "units:\n  types:\n    grunt: { is: [orc,\n    goblin: {}\n");

        var error = Assert.Single(Published()); // no "no file writes" beside it: the file can't be read

        Assert.Contains("can't be read past here", (string?)error!["message"]);
    }

    [Fact]
    public void A_loader_that_throws_is_said_at_the_top_of_each_open_file_until_a_load_succeeds()
    {
        Open(Valid);
        Sent();
        // Serve calls Failed when Publish throws; no loader throws on purpose, so the call is made here.

        _server.Failed(new InvalidOperationException("Broken."));
        var failed = Assert.Single(Sent());
        var error = Assert.Single(failed["params"]!["diagnostics"]!.AsArray())!;

        Assert.Equal(Uri, (string?)failed["params"]!["uri"]);
        Assert.Equal(1, (int?)error["severity"]);
        Assert.Contains("InvalidOperationException: Broken.", (string?)error["message"]);
        Assert.Empty(Published()); // the next load clears it
    }

    [Fact]
    public void A_file_closed_after_the_loader_threw_has_its_error_cleared()
    {
        Open(Valid);
        Sent();
        _server.Failed(new InvalidOperationException("Broken."));
        Sent();

        _server.Handle(
            Notification(
                "textDocument/didClose",
                new JsonObject { ["textDocument"] = new JsonObject { ["uri"] = Uri } }
            )
        );

        Assert.Empty(Published()); // no longer open, but it had the error: its empty list is sent
    }

    [Fact]
    public void Serve_exits_1_when_the_input_ends_without_shutdown()
    {
        var code = LanguageServer.Serve(
            _folder.FullName,
            LoumGame.Definition,
            "",
            new MemoryStream(),
            new MemoryStream(),
            TextWriter.Null,
            TimeSpan.Zero
        );

        Assert.Equal(1, code);
    }
}
