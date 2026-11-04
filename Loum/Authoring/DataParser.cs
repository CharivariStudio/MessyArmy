using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace Loum.Authoring;

/// <summary>
/// Turns one data file into <see cref="DataNode"/>s, from YamlDotNet's event stream rather than
/// its object model: a key repeated in a map is then reported at both places (the object model
/// throws with no position). Anchors, aliases, merge keys and explicit tags are refused: data is
/// shared with <c>is:</c>, one way only (decision 87).
/// </summary>
internal static class DataParser
{
    /// <summary>
    /// How deep maps and lists may nest. The reader recurses, so without a limit a malformed or
    /// hostile file (a mod) would overflow the stack, which kills the process; real data nests a
    /// handful of levels.
    /// </summary>
    internal const int MaxDepth = 64;

    /// <summary>
    /// The file's root map, or null when the file can't be used (reported). A file with no
    /// document, comments only, is an empty map.
    /// </summary>
    /// <param name="file">The path relative to the data folder, with <c>/</c>, as messages show it.</param>
    public static DataMap? Parse(string file, string text, Diagnostics diagnostics)
    {
        var reader = new Reader(file, new Parser(new StringReader(text)), diagnostics);
        try
        {
            return reader.File();
        }
        catch (YamlException e)
        {
            diagnostics.Error(reader.RangeOf(e.Start, e.End), e.InnerException?.Message ?? e.Message);
            return null;
        }
        catch (InvalidOperationException e) when (e.TargetSite?.DeclaringType?.Assembly == typeof(Parser).Assembly)
        {
            // YamlDotNet's scanner throws this, with no place, on some broken text a designer types
            // on the way (`a: [x,` then a key on the next line): said where the reading stopped.
            diagnostics.Error(
                reader.LastRead(),
                "This YAML can't be read past here: check the brackets, quotes and indentation that follow."
            );
            return null;
        }
    }

    private sealed class Reader(string file, IParser parser, Diagnostics diagnostics)
    {
        private bool _refused; // an anchor, alias, merge key or tag was reported: the file isn't used
        private int _depth;

        public DataMap? File()
        {
            Expect<StreamStart>();
            if (parser.TryConsume<StreamEnd>(out var empty))
                return new DataMap(RangeOf(empty.Start, empty.Start), []);

            ParsingEvent first = parser.Current!; // !: the stream had more than its end, so an event is current
            Expect<DocumentStart>();
            var root = Node();
            Expect<DocumentEnd>();
            if (parser.TryConsume<DocumentStart>(out var second))
            {
                diagnostics.Error(
                    RangeOf(second.Start, second.End),
                    "A data file holds one document: remove this `---` and what follows, or move it to another file."
                );
                return null;
            }
            Expect<StreamEnd>();

            if (_refused)
                return null;
            if (root is DataMap map)
                return map;
            if (root is DataValue { IsNull: true })
                return new DataMap(RangeOf(first.Start, first.Start), []);
            diagnostics.Error(root.Range, "A data file is a map of sections (`units:`, `buildings:`...).");
            return null;
        }

        public SourceRange RangeOf(Mark start, Mark end) =>
            new(file, (int)start.Line, (int)start.Column, (int)end.Line, (int)end.Column);

        /// <summary>The end of the last event read, where the reading stopped; the file's start before any.</summary>
        public SourceRange LastRead()
        {
            var end = parser.Current?.End ?? Mark.Empty;
            return RangeOf(end, end);
        }

        private DataNode Node()
        {
            ParsingEvent current = parser.Current!; // !: YamlDotNet throws on a truncated stream before this
            if (current is AnchorAlias alias)
            {
                parser.MoveNext();
                Refuse(RangeOf(alias.Start, alias.End));
                return new DataValue(RangeOf(alias.Start, alias.End), "", quoted: false);
            }
            if (current is NodeEvent node && (!node.Anchor.IsEmpty || !node.Tag.IsEmpty))
                Refuse(RangeOf(node.Start, node.End));

            switch (current)
            {
                case Scalar scalar:
                    parser.MoveNext();
                    return new DataValue(
                        RangeOf(scalar.Start, scalar.End),
                        scalar.Value,
                        scalar.Style != ScalarStyle.Plain
                    );
                case SequenceStart sequence:
                    Enter(sequence);
                    var items = new List<DataNode>();
                    while (parser.Current is not SequenceEnd)
                        items.Add(Node());
                    var closeList = parser.Current;
                    parser.MoveNext();
                    _depth--;
                    return new DataList(
                        Span(
                            sequence.Start,
                            sequence.Style == SequenceStyle.Flow,
                            closeList,
                            items.AsValueEnumerable().LastOrDefault()
                        ),
                        items
                    );
                case MappingStart mapping:
                    Enter(mapping);
                    var map = Map(mapping);
                    _depth--;
                    return map;
                default:
                    throw new YamlException(
                        current.Start,
                        current.End,
                        $"Unexpected {current.GetType().Name} in a data file."
                    );
            }
        }

        private void Enter(ParsingEvent collection)
        {
            if (++_depth > MaxDepth)
            {
                throw new YamlException(
                    collection.Start,
                    collection.End,
                    $"Data nests deeper than {MaxDepth} levels: flatten it, or share it with `is:`."
                );
            }

            parser.MoveNext();
        }

        private DataMap Map(MappingStart mapping)
        {
            var pairs = new List<DataPair>();
            var seen = new Dictionary<string, DataValue>(StringComparer.Ordinal);
            DataNode? lastChild = null;
            while (parser.Current is not MappingEnd)
            {
                var keyNode = Node();
                var value = Node();
                lastChild = value;
                if (keyNode is not DataValue key || key.IsNull)
                {
                    diagnostics.Error(keyNode.Range, "A key is a single word or number, not a list, a map or nothing.");
                    continue;
                }
                if (key is { Quoted: false, Text: "<<" })
                {
                    Refuse(key.Range);
                    continue;
                }
                if (seen.TryGetValue(key.Text, out var first))
                {
                    diagnostics.Error(
                        key.Range,
                        $"`{key.Text}` is already in this map at {first.Range.Place}: a key appears once."
                    );
                    continue;
                }
                seen.Add(key.Text, key);
                pairs.Add(new DataPair(key, value));
            }
            var close = parser.Current;
            parser.MoveNext();
            return new DataMap(Span(mapping.Start, mapping.Style == MappingStyle.Flow, close, lastChild), pairs);
        }

        // From a collection's first character to just after its last (DataNode.Range). YamlDotNet
        // ends a flow collection's end event before its bracket, and a block collection's at the
        // next token, past blank lines and comments: so a flow one ends one column after its
        // closing bracket's start, a block one where its last child ends.
        private SourceRange Span(Mark start, bool flow, ParsingEvent close, DataNode? lastChild)
        {
            if (flow)
            {
                return new SourceRange(
                    file,
                    (int)start.Line,
                    (int)start.Column,
                    (int)close.Start.Line,
                    (int)close.Start.Column + 1
                );
            }

            if (lastChild is null)
                return RangeOf(start, start);
            return new SourceRange(
                file,
                (int)start.Line,
                (int)start.Column,
                lastChild.Range.EndLine,
                lastChild.Range.EndColumn
            );
        }

        private void Refuse(SourceRange at)
        {
            diagnostics.Error(
                at,
                "Anchors (`&`), aliases (`*`), merge keys (`<<:`) and tags (`!`) aren't supported: share data with `is:`."
            );
            _refused = true;
        }

        private void Expect<T>()
            where T : ParsingEvent
        {
            if (!parser.TryConsume<T>(out _))
            {
                var current = parser.Current;
                throw new YamlException(
                    current?.Start ?? Mark.Empty,
                    current?.End ?? Mark.Empty,
                    $"Expected {typeof(T).Name} in a data file."
                );
            }
        }
    }
}
