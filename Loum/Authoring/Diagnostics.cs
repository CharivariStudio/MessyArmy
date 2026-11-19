namespace Loum.Authoring;

/// <summary>How bad a diagnostic is, for the developer and the designer.</summary>
public enum Severity
{
    /// <summary>Data the code can't use: a syntax error, a missing required field, a wrong type.</summary>
    Error,

    /// <summary>Data the code can use but probably isn't what was meant.</summary>
    Warning,

    /// <summary>
    /// A trait, field or section the designer wrote that has no code yet: the developer's to-do
    /// (decisions 76 and 79), shown in blue by the language server (decision 81).
    /// </summary>
    New,
}

/// <summary>Where something is in a data file: 1-based lines and columns, the end exclusive.</summary>
/// <param name="File">The file's path relative to the data folder, with <c>/</c> separators.</param>
public readonly record struct SourceRange(string File, int Line, int Column, int EndLine, int EndColumn)
{
    /// <summary><c>units.yaml:12</c>: how a message points at another place.</summary>
    public string Place => $"{File}:{Line}";

    /// <inheritdoc/>
    public override string ToString() => $"{File}:{Line}:{Column}";
}

/// <summary>One problem or to-do found in the data.</summary>
/// <param name="Subject">
/// For <see cref="Severity.New"/>, the dotted path of what has no code yet (<c>destructible</c>,
/// <c>needs.hunger.decy</c>): <c>check</c> groups the to-dos by it. Empty otherwise.
/// </param>
public sealed record Diagnostic(Severity Severity, string Message, SourceRange Range, string Subject = "")
{
    /// <inheritdoc/>
    public override string ToString() => $"{Range}: {Name(Severity)}: {Message}";

    private static string Name(Severity severity) =>
        severity switch
        {
            Severity.Error => "error",
            Severity.Warning => "warning",
            _ => "new",
        };
}

/// <summary>Collects the diagnostics of a load: every one is reported, never only the first.</summary>
internal sealed class Diagnostics
{
    private readonly List<Diagnostic> _items = [];

    /// <summary>Every diagnostic, by file, then line, then column, then the order they were found.</summary>
    public IReadOnlyList<Diagnostic> Items
    {
        get
        {
            List<(Diagnostic Item, int Index)> sorted = _items
                .AsValueEnumerable()
                .Select((item, index) => (Item: item, Index: index))
                .ToList();
            sorted.Sort(
                static (a, b) =>
                {
                    var order = string.CompareOrdinal(a.Item.Range.File, b.Item.Range.File);
                    if (order == 0)
                        order = a.Item.Range.Line.CompareTo(b.Item.Range.Line);
                    if (order == 0)
                        order = a.Item.Range.Column.CompareTo(b.Item.Range.Column);
                    return order != 0 ? order : a.Index.CompareTo(b.Index); // every tie broken (D5)
                }
            );
            return [.. sorted.AsValueEnumerable().Select(pair => pair.Item)];
        }
    }

    /// <summary>The errors, in the order of <see cref="Items"/>.</summary>
    public Diagnostic[] Errors => Items.AsValueEnumerable().Where(d => d.Severity == Severity.Error).ToArray();

    /// <summary>The warnings, in the order of <see cref="Items"/>.</summary>
    public Diagnostic[] Warnings => Items.AsValueEnumerable().Where(d => d.Severity == Severity.Warning).ToArray();

    /// <summary>What the designer wrote that has no code yet, in the order of <see cref="Items"/>.</summary>
    public Diagnostic[] New => Items.AsValueEnumerable().Where(d => d.Severity == Severity.New).ToArray();

    /// <summary>True once any error is reported: such data never makes a sim (decision 69).</summary>
    public bool HasErrors => _items.Exists(d => d.Severity == Severity.Error);

    /// <summary>
    /// The to-dos grouped by what has no code yet, in ordinal order of the subject, each with every
    /// place it's used: <c>check</c>'s list for the developer (decision 76).
    /// </summary>
    public IReadOnlyList<(string Subject, IReadOnlyList<SourceRange> Places)> NewBySubject()
    {
        // Sorted by subject, ties kept in Items order (a stable sort over a list already in it).
        List<(Diagnostic Item, int Index)> news = New.AsValueEnumerable()
            .Select((item, index) => (Item: item, Index: index))
            .ToList();
        news.Sort(
            static (a, b) =>
            {
                var order = string.CompareOrdinal(a.Item.Subject, b.Item.Subject);
                return order != 0 ? order : a.Index.CompareTo(b.Index);
            }
        );
        var groups = new List<(string Subject, IReadOnlyList<SourceRange> Places)>();
        var places = new List<SourceRange>();
        for (var i = 0; i < news.Count; i++)
        {
            places.Add(news[i].Item.Range);
            if (i + 1 < news.Count && news[i + 1].Item.Subject == news[i].Item.Subject)
                continue;
            groups.Add((news[i].Item.Subject, places));
            places = [];
        }
        return groups;
    }

    /// <summary>Reports data the code can't use.</summary>
    public void Error(SourceRange at, string message)
    {
        _items.Add(new Diagnostic(Severity.Error, message, at));
        ErrorCount++;
    }

    /// <summary>How many errors were reported so far: whether one read said its own.</summary>
    public int ErrorCount { get; private set; }

    /// <summary>Reports data that is usable but probably not what was meant.</summary>
    public void Warning(SourceRange at, string message) => _items.Add(new Diagnostic(Severity.Warning, message, at));

    /// <summary>
    /// Reports something with no code yet, "<c>destructible</c> isn't implemented yet", with a
    /// "did you mean" when a known name is close (decision 76).
    /// </summary>
    /// <param name="subject">The dotted path of what has no code, as <c>check</c> groups it.</param>
    /// <param name="known">The names that are implemented at this place, for the hint.</param>
    /// <param name="shown">The path the message shows, when it says more than the subject (<c>needs.hunger.decy</c>).</param>
    public void NotImplemented(
        SourceRange at,
        string subject,
        string name,
        IEnumerable<string> known,
        string? shown = null
    )
    {
        var message = $"`{shown ?? subject}` isn't implemented yet";
        if (Suggestions.Closest(name, known) is { } closest)
            message += $": did you mean `{closest}`?";
        NotImplemented(at, subject, message);
    }

    /// <summary>Reports something with no code yet, with a message of its own.</summary>
    public void NotImplemented(SourceRange at, string subject, string message)
    {
        _items.Add(new Diagnostic(Severity.New, message, at, subject));
        NewCount++;
    }

    /// <summary>How many things with no code yet were reported so far: whether one read named one.</summary>
    public int NewCount { get; private set; }

    /// <summary>
    /// What a game's check says of the data as a whole, for the designer (decision 474's report of the route sets): no
    /// diagnostic, with no place, in the order said; <c>check</c> prints them after the diagnostics, the language
    /// server none.
    /// </summary>
    public IReadOnlyList<string> Notes => _notes;

    private readonly List<string> _notes = [];

    /// <summary>Says something of the data as a whole: a <see cref="Notes"/>' line.</summary>
    public void Note(string message) => _notes.Add(message);
}
