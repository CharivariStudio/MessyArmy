using YamlDotNet.RepresentationModel;

namespace Messy.Authoring;

public enum Severity
{
    Error,
    Warning,
}

/// <summary>One problem found in a data file, with its 1-based position.</summary>
public sealed record Diagnostic(Severity Severity, string Message, int Line, int Column)
{
    public override string ToString() =>
        $"{Line}:{Column}: {(Severity == Severity.Error ? "error" : "warning")}: {Message}";
}

/// <summary>Collects diagnostics while a data file is loaded and checked.</summary>
public sealed class Diagnostics
{
    private readonly List<Diagnostic> _items = new();

    public IReadOnlyList<Diagnostic> Items => _items;
    public IEnumerable<Diagnostic> Errors => _items.Where(d => d.Severity == Severity.Error);
    public IEnumerable<Diagnostic> Warnings => _items.Where(d => d.Severity == Severity.Warning);
    public bool HasErrors => _items.Any(d => d.Severity == Severity.Error);

    public void Error(YamlNode? at, string message) => Add(Severity.Error, at, message);

    public void Warning(YamlNode? at, string message) => Add(Severity.Warning, at, message);

    public void Add(Severity severity, int line, int column, string message) =>
        _items.Add(new Diagnostic(severity, message, line, column));

    private void Add(Severity severity, YamlNode? at, string message)
    {
        var line = at is null ? 0 : Convert.ToInt32(at.Start.Line);
        var column = at is null ? 0 : Convert.ToInt32(at.Start.Column);
        Add(severity, line, column, message);
    }
}
