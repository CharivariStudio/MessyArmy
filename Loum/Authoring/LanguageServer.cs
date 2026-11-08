using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace Loum.Authoring;

/// <summary>
/// The designers' language server (decision 81), run by <c>serve &lt;data folder&gt;</c> over
/// stdin and stdout: the real loader runs on the whole folder as the designer types, the open
/// buffers in place of their files, and every diagnostic is published with its exact range: errors
/// red, warnings yellow, what has no code yet blue (information), the same messages as
/// <c>check</c>. Completion and hover come from the declarations and the data.
/// </summary>
internal sealed class LanguageServer
{
    // LSP's numbers (the specification's enums): diagnostic severities, completion item kinds,
    // the full text sync, and JSON-RPC's errors.
    private const int SeverityError = 1,
        SeverityWarning = 2,
        SeverityInformation = 3;
    private const int SyncFull = 1;
    private const int MethodNotFound = -32601,
        InternalError = -32603,
        ServerNotInitialized = -32002,
        InvalidParams = -32602;

    private readonly string _folder; // absolute
    private readonly GameDefinition _game;
    private readonly string _assets;
    private readonly LspConnection _connection;
    private readonly DataShapes _shapes;
    private readonly DocComments _docs = new();
    private readonly SortedDictionary<string, (string Uri, string Text)> _open = new(StringComparer.Ordinal); // by file under the folder
    private readonly SortedDictionary<string, (string Text, DataMap Root)> _parsed = new(StringComparer.Ordinal); // each file's last good parse
    private readonly SortedSet<string> _published = new(StringComparer.Ordinal); // the uris given diagnostics last time
    private bool _initialized;
    private bool _shutdown;
    private readonly bool _stale; // a published server built from older sources (decision 233)

    /// <param name="folder">The data folder: its <c>*.yaml</c> are loaded together, as <c>check</c> loads them.</param>
    /// <param name="stale">True for a published server built from other sources than the repository's: each file says so.</param>
    public LanguageServer(
        string folder,
        GameDefinition game,
        string assets,
        LspConnection connection,
        bool stale = false
    )
    {
        _stale = stale;
        _folder = Path.GetFullPath(folder);
        _game = game;
        _assets = assets;
        _connection = connection;
        _shapes = GameData.Combined(game);
    }

    /// <summary>True when the buffers changed since diagnostics were last published.</summary>
    public bool Dirty { get; private set; }

    /// <summary>The exit code once <c>exit</c> came: 0 after a <c>shutdown</c>, 1 without one (as LSP says).</summary>
    public int ExitCode => _shutdown ? 0 : 1;

    /// <summary>
    /// Serves until the client sends <c>exit</c> or closes the input. Messages are read on their
    /// own thread, so the loader runs only once the designer pauses for <paramref name="debounce"/>:
    /// keystrokes arriving together load once.
    /// </summary>
    /// <returns>The exit code: 0 after a <c>shutdown</c> then <c>exit</c>.</returns>
    public static int Serve(
        string folder,
        GameDefinition game,
        string assets,
        Stream input,
        Stream output,
        TextWriter log,
        TimeSpan debounce,
        bool stale = false
    )
    {
        ArgumentNullException.ThrowIfNull(log);
        if (!Directory.Exists(folder))
        {
            log.WriteLine($"`{folder}` isn't a folder.");
            return 1;
        }
        var connection = new LspConnection(input, output);
        var server = new LanguageServer(folder, game, assets, connection, stale);
        using var queue = new BlockingCollection<JsonObject?>();
        // D4's exception (decision 234): the server is a tool beside the sim, and its reader thread only waits on the input,
        // so the loop below can tell a pause from a burst of keystrokes.
        var reader = new Thread(() =>
        {
            try
            {
                while (connection.Read() is { } message)
                    queue.Add(message);
                End(queue);
            }
            catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                log.WriteLine($"The client's input broke: {e.Message}");
                End(queue);
            }
            catch (ObjectDisposedException)
            {
                // The loop returned on `exit` and let the queue go: nothing reads what follows.
            }
        })
        {
            IsBackground = true,
            Name = "loum-lsp-reader",
        };
        reader.Start();
        while (true)
        {
            JsonObject? message;
            if (server.Dirty)
            {
                if (!queue.TryTake(out message, debounce))
                {
                    try
                    {
                        server.Publish();
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        // The folder moved or can't be read: said, and the server waits for the next change.
                        log.WriteLine($"Couldn't load the data folder: {e.Message}");
                    }
                    catch (Exception e) when (e is not OutOfMemoryException)
                    {
                        // A bug in the loader, not in the data: said in each open file and logged
                        // whole, and the server goes on, so the next edit loads again. No loader
                        // throws on purpose, so the tests call Failed itself.
                        log.WriteLine($"The loader failed: {e}");
                        server.Failed(e);
                    }
                    continue;
                }
            }
            else
            {
                message = queue.Take();
            }
            if (message is null || !server.Handle(message))
                return server.ExitCode;
        }
    }

    // The end of the input; after `exit` the loop has let the queue go, and nothing reads it.
    private static void End(BlockingCollection<JsonObject?> queue)
    {
        try
        {
            queue.Add(null);
        }
        catch (ObjectDisposedException)
        {
            // nothing left to tell
        }
    }

    /// <summary>Handles one message; false once it was <c>exit</c>.</summary>
    public bool Handle(JsonObject message)
    {
        ArgumentNullException.ThrowIfNull(message);
        var method = message["method"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;
        var id = message["id"]?.DeepClone();
        if (method == "exit")
            return false;
        try
        {
            if (!_initialized && method != "initialize" && id is not null)
            {
                Error(id, ServerNotInitialized, "The server isn't initialized yet.");
                return true;
            }
            var parameters = message["params"] as JsonObject;
            switch (method)
            {
                case "initialize":
                    _initialized = true;
                    Reply(id, Capabilities());
                    break;
                case "shutdown":
                    _shutdown = true;
                    Reply(id, null);
                    break;
                case "textDocument/didOpen":
                    Opened(parameters);
                    break;
                case "textDocument/didChange":
                    Changed(parameters);
                    break;
                case "textDocument/didClose":
                    Closed(parameters);
                    break;
                case "textDocument/completion":
                    Reply(id, Completion(parameters));
                    break;
                case "textDocument/hover":
                    Reply(id, Hover(parameters));
                    break;
                default:
                    // A notification it doesn't know (`initialized`, `$/cancelRequest`...) needs nothing.
                    if (id is not null)
                        Error(id, MethodNotFound, $"`{method}` isn't served.");
                    break;
            }
        }
        catch (Exception e)
            when (e is InvalidOperationException or FormatException or ArgumentException or KeyNotFoundException)
        {
            // A message that isn't what LSP says (a missing field, a wrong type): refused, the server goes on.
            if (id is not null)
                Error(id, e is ArgumentException or FormatException ? InvalidParams : InternalError, e.Message);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (id is not null)
                Error(id, InternalError, $"Couldn't read the data folder: {e.Message}");
        }
        return true;
    }

    /// <summary>
    /// Loads the folder with the open buffers in place of their files and publishes every file's
    /// diagnostics, an empty list for a file that had some and has none now.
    /// </summary>
    public void Publish()
    {
        Dirty = false;
        var files = Files();
        var load = GameData.Load([.. files.AsValueEnumerable().Select(static f => (f.Key, f.Value))], _game, _assets);
        var byFile = new SortedDictionary<string, JsonArray>(StringComparer.Ordinal);
        foreach (var file in files.Keys)
        {
            byFile[file] = [];
            if (_stale)
                byFile[file].Add(Stale());
        }
        foreach (var diagnostic in load.Diagnostics)
        {
            var file = diagnostic.Range.File;
            if (string.IsNullOrEmpty(file))
                continue; // no file at all: nothing to show it in
            if (!byFile.TryGetValue(file, out var list))
                byFile[file] = list = [];
            list.Add(ToLsp(diagnostic));
        }
        // A uri no file has now: a file gone from the folder since, or one opened or closed since,
        // whose uri changed spelling (an open file keeps the editor's, `file:///c%3A/...` for .NET's
        // `file:///C:/...`). Cleared first: an editor reads both spellings as the same file, and a
        // clear sent after its new list would wipe that list.
        var uris = byFile.Keys.AsValueEnumerable().Select(UriOf).ToArray();
        foreach (var uri in _published)
        {
            if (!uris.AsValueEnumerable().Contains(uri))
                Notify("textDocument/publishDiagnostics", Diagnostics(uri, []));
        }
        var published = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var (file, diagnostics) in byFile)
        {
            var uri = UriOf(file);
            // An open file always gets its list, so the editor shows the load ran; another one only
            // when it has diagnostics or had some.
            if (diagnostics.Count == 0 && !_published.Contains(uri) && !_open.ContainsKey(file))
                continue;
            Notify("textDocument/publishDiagnostics", Diagnostics(uri, diagnostics));
            if (diagnostics.Count > 0)
                published.Add(uri);
        }
        _published.Clear();
        _published.UnionWith(published);
    }

    /// <summary>
    /// Shows a loader that threw, at the top of each open file, so the designer knows the
    /// diagnostics stopped and why; the next successful load replaces it.
    /// </summary>
    internal void Failed(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        Dirty = false;
        foreach (var (uri, _) in _open.Values)
        {
            JsonArray diagnostics =
            [
                new JsonObject
                {
                    ["range"] = Range(0, 0, 0, 0),
                    ["severity"] = SeverityError,
                    ["source"] = "loum",
                    ["message"] =
                        $"The loader failed on this data, a bug in Loum rather than in the data: {exception.GetType().Name}: {exception.Message.TrimEnd('.')}. The server's log has the details; tell the programmers.",
                },
            ];
            Notify("textDocument/publishDiagnostics", Diagnostics(uri, diagnostics));
            _published.Add(uri);
        }
    }

    // Decision 233: at the top of each file, the server's code isn't the repository's.
    private static JsonObject Stale() =>
        new()
        {
            ["range"] = Range(0, 0, 0, 0),
            ["severity"] = SeverityWarning,
            ["source"] = "loum",
            ["message"] =
                "This language server is from an older build of the code: run `dotnet build`, then restart it (decision 233).",
        };

    private static JsonObject Diagnostics(string uri, JsonArray diagnostics) =>
        new() { ["uri"] = uri, ["diagnostics"] = diagnostics };

    /// <summary>One diagnostic as LSP has it: 0-based lines and columns, the end exclusive, as <see cref="SourceRange"/>'s.</summary>
    internal static JsonObject ToLsp(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        var at = diagnostic.Range;
        var item = new JsonObject
        {
            ["range"] = Range(at.Line - 1, at.Column - 1, at.EndLine - 1, at.EndColumn - 1),
            ["severity"] = diagnostic.Severity switch
            {
                Severity.Error => SeverityError,
                Severity.Warning => SeverityWarning,
                _ => SeverityInformation, // decision 81's blue: what has no code yet
            },
            ["source"] = "loum",
            ["message"] = diagnostic.Message,
        };
        if (diagnostic.Subject.Length > 0)
            item["code"] = diagnostic.Subject;
        return item;
    }

    private static JsonObject Range(int line, int column, int endLine, int endColumn) =>
        new()
        {
            ["start"] = Position(line, column),
            ["end"] = Position(
                Math.Max(endLine, line),
                endLine > line ? Math.Max(endColumn, 0) : Math.Max(endColumn, column)
            ),
        };

    private static JsonObject Position(int line, int character) =>
        new() { ["line"] = Math.Max(line, 0), ["character"] = Math.Max(character, 0) };

    private static JsonObject Capabilities() =>
        new()
        {
            ["capabilities"] = new JsonObject
            {
                ["textDocumentSync"] = new JsonObject { ["openClose"] = true, ["change"] = SyncFull },
                ["completionProvider"] = new JsonObject
                {
                    // `.` for `factions.`, a space after `is:` or a `{`, `[` and `,` in flow maps and lists.
                    ["triggerCharacters"] = new JsonArray(".", " ", "{", "[", ","),
                },
                ["hoverProvider"] = true,
            },
            ["serverInfo"] = new JsonObject { ["name"] = "loum" },
        };

    private void Opened(JsonObject? parameters)
    {
        var document = Required(parameters, "textDocument");
        var uri = Required<string>(document, "uri");
        if (FileOf(uri) is { } file)
        {
            _open[file] = (uri, Required<string>(document, "text"));
            Dirty = true;
        }
    }

    private void Changed(JsonObject? parameters)
    {
        var uri = Required<string>(Required(parameters, "textDocument"), "uri");
        if (FileOf(uri) is not { } file)
            return;
        // Full sync (the capability above): each change holds the whole text; the last one wins.
        if (parameters?["contentChanges"] is not JsonArray { Count: > 0 } changes)
            return;
        var last = changes[^1] as JsonObject ?? throw new ArgumentException("A change is an object: `{ text }`.");
        _open[file] = (uri, Required<string>(last, "text"));
        Dirty = true;
    }

    private void Closed(JsonObject? parameters)
    {
        var uri = Required<string>(Required(parameters, "textDocument"), "uri");
        if (FileOf(uri) is { } file && _open.Remove(file))
            Dirty = true; // the file on disk is what's loaded now
    }

    private JsonObject? Completion(JsonObject? parameters)
    {
        if (Cursor(parameters) is not var (text, line, character))
            return null;
        if (YamlCursor.At(text, line, character) is not { } place)
            return new JsonObject { ["isIncomplete"] = false, ["items"] = new JsonArray() };
        var items = new JsonArray();
        foreach (var item in Completer().Complete(place))
        {
            var insert = item.Kind is CompletionKind.Name || place.ValueOf is not null ? item.Label : item.Label + ": ";
            var entry = new JsonObject
            {
                ["label"] = item.Label,
                ["kind"] = Kind(item.Kind),
                ["detail"] = item.Detail,
                ["filterText"] = item.Label,
                ["textEdit"] = new JsonObject
                {
                    ["range"] = Range(line, place.TypedStart, line, character),
                    ["newText"] = insert,
                },
            };
            if (item.Documentation.Length > 0)
                entry["documentation"] = new JsonObject { ["kind"] = "markdown", ["value"] = item.Documentation };
            items.Add(entry);
        }
        return new JsonObject { ["isIncomplete"] = false, ["items"] = items };
    }

    private JsonObject? Hover(JsonObject? parameters)
    {
        if (Cursor(parameters) is not var (text, line, character))
            return null;
        if (YamlCursor.NameAt(text, line, character) is not var (start, end) || !YamlCursor.IsKey(text, line, end))
            return null;
        if (YamlCursor.At(text, line, start) is not { } place)
            return null;
        var key = text.Split('\n')[line][start..end];
        if (Completer().Hover(place, key) is not { } markdown)
            return null;
        return new JsonObject
        {
            ["contents"] = new JsonObject { ["kind"] = "markdown", ["value"] = markdown },
            ["range"] = Range(line, start, line, end),
        };
    }

    // The text and 0-based position of a request on a document; null for a document outside the folder.
    private (string Text, int Line, int Character)? Cursor(JsonObject? parameters)
    {
        var uri = Required<string>(Required(parameters, "textDocument"), "uri");
        var position = Required(parameters, "position");
        if (FileOf(uri) is not { } file)
            return null;
        var text = _open.TryGetValue(file, out var open) ? open.Text : ReadDisk(file);
        return text is null ? null : (text, Required<int>(position, "line"), Required<int>(position, "character"));
    }

    // The names in the data now: each file's last parse that worked, so a file broken while it's
    // typed still offers what it held before.
    private DataCompletion Completer()
    {
        var files = Files();
        foreach (var (file, text) in files)
        {
            if (_parsed.TryGetValue(file, out var last) && last.Text == text)
                continue;
            if (DataParser.Parse(file, text, new Diagnostics()) is { } root)
                _parsed[file] = (text, root);
        }
        // A file deleted, or a buffer never saved and closed, offers nothing any more.
        foreach (var gone in _parsed.Keys.AsValueEnumerable().Where(f => !files.ContainsKey(f)).ToArray())
            _parsed.Remove(gone);
        return new DataCompletion(
            _shapes,
            DataIndex.Of(_parsed.Values.AsValueEnumerable().Select(static p => p.Root).ToArray(), _shapes),
            _docs
        );
    }

    // Every `*.yaml` under the folder as `check` reads it, an open buffer in place of its file, and
    // open buffers not saved yet too; by path under the folder.
    private SortedDictionary<string, string> Files()
    {
        var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in Directory.EnumerateFiles(_folder, "*.yaml", SearchOption.AllDirectories))
        {
            if (!path.EndsWith(".yaml", StringComparison.Ordinal))
                continue; // Windows' pattern also matches `.yamlx`
            var file = Path.GetRelativePath(_folder, path).Replace('\\', '/');
            if (ReadDisk(file) is { } text)
                files[file] = text;
        }
        foreach (var (file, open) in _open)
            files[file] = open.Text;
        return files;
    }

    private string? ReadDisk(string file)
    {
        try
        {
            return File.ReadAllText(Path.Combine(_folder, file));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // gone or unreadable: the loader says so when it reads the folder
        }
    }

    // The file a document is, relative to the folder with `/`; null when it isn't a `*.yaml` under it.
    private string? FileOf(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile)
            return null;
        var file = Path.GetRelativePath(_folder, parsed.LocalPath).Replace('\\', '/');
        return
            file.StartsWith("../", StringComparison.Ordinal)
            || file == ".."
            || Path.IsPathRooted(file)
            || !file.EndsWith(".yaml", StringComparison.Ordinal)
            ? null
            : file;
    }

    // An open document keeps the client's own uri (its encoding); a file on disk gets the usual one.
    private string UriOf(string file) =>
        _open.TryGetValue(file, out var open) ? open.Uri : new Uri(Path.Combine(_folder, file)).AbsoluteUri;

    private static int Kind(CompletionKind kind) =>
        kind switch
        {
            CompletionKind.Section => 22, // Struct
            CompletionKind.Trait => 7, // Class
            CompletionKind.Field => 5, // Field
            CompletionKind.Keyword => 14, // Keyword
            _ => 12, // Value
        };

    private static JsonObject Required(JsonObject? parent, string name) =>
        parent?[name] as JsonObject ?? throw new ArgumentException($"`{name}` is missing from the message.");

    private static T Required<T>(JsonObject parent, string name) =>
        parent[name] is { } node
            ? node.GetValue<T>()
            : throw new ArgumentException($"`{name}` is missing from the message.");

    private void Reply(JsonNode? id, JsonNode? result) =>
        _connection.Write(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["result"] = result,
            }
        );

    private void Error(JsonNode id, int code, string message) =>
        _connection.Write(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["id"] = id,
                ["error"] = new JsonObject { ["code"] = code, ["message"] = message },
            }
        );

    private void Notify(string method, JsonObject parameters) =>
        _connection.Write(
            new JsonObject
            {
                ["jsonrpc"] = "2.0",
                ["method"] = method,
                ["params"] = parameters,
            }
        );
}
