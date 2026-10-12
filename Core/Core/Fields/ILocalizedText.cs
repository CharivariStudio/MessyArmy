namespace Messy.Core.Fields;

public interface ILocalizedText
{
    bool IsEmpty { get; }

    /// <summary>
    /// Resolves against the active locale. Never throws — sim / log /
    /// presentation paths may run before any locale is selected
    /// (headless tests, AIvsAI harness, early startup), so failures
    /// degrade to <paramref name="fallback"/> instead.
    /// </summary>
    string Resolve(string fallback = "");
}