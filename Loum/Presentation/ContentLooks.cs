using System.Globalization;
using Loum.Authoring;
using Loum.Ecs;
using Loum.Presentation.Looks;

namespace Loum.Presentation;

/// <summary>
/// What the data's entries show (decision 97, #104): each template, an entry units are spawned from or one above it
/// in an <c>is</c> chain (a unit type, its faction, its family), with its <c>is</c> and its <c>look</c>'s colors. A
/// presenter takes its visuals from here, never from a branch on an entry ("Presenters" in Docs/Architecture.md).
/// Read once, when the session starts.
/// </summary>
public sealed class ContentLooks
{
    /// <summary>No template: the top of a chain, or a unit from no entry.</summary>
    public const int None = -1;

    private readonly int[] _parents;
    private readonly Dictionary<string, LookColor>[] _colors;
    private readonly IReadOnlyList<string> _jobs; // decision 512: each job's key, by its kind

    /// <summary>The looks of every prefab of <paramref name="data"/>, numbered in <paramref name="prefabs"/>' order.</summary>
    internal ContentLooks(GameData data, List<(string Section, int Index, Entity Prefab, Entity Base)> prefabs)
    {
        Templates = new Dictionary<Entity, int>(prefabs.Count);
        for (var t = 0; t < prefabs.Count; t++)
            Templates.Add(prefabs[t].Prefab, t);
        _parents = new int[prefabs.Count];
        _colors = new Dictionary<string, LookColor>[prefabs.Count];
        _jobs = [.. data.Ids<JobEntry>().ToArray().AsValueEnumerable().Select(data.Key)];
        for (var t = 0; t < prefabs.Count; t++)
        {
            var (section, index, _, @base) = prefabs[t];
            _parents[t] = !@base.IsNone && Templates.TryGetValue(@base, out var parent) ? parent : None;
            _colors[t] = new Dictionary<string, LookColor>(StringComparer.Ordinal);
            foreach (var look in data.Looks.Of(section, index))
            {
                if (look.Type == LookType.Color)
                    _colors[t].Add(look.Field, LookColor.Parse(look.Value));
            }
        }
    }

    /// <summary>Each template's number, by its prefab: what the template channel holds.</summary>
    internal Dictionary<Entity, int> Templates { get; }

    /// <summary>How many templates the data has: each is a number from 0 below it.</summary>
    public int Count => _parents.Length;

    /// <summary>The template <paramref name="template"/> is (its <c>is</c>): a unit type's faction, a faction's family; <see cref="None"/> at the top.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No template has that number.</exception>
    public int ParentOf(int template) => _parents[Checked(template)];

    /// <summary>
    /// The color field <paramref name="field"/> of the template's own <c>look</c>; false when its look has no such
    /// field. Its parents' looks aren't read: which look a presenter shows is its own choice.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">No template has that number.</exception>
    public bool TryColor(int template, string field, out LookColor color) =>
        _colors[Checked(template)].TryGetValue(field, out color);

    /// <summary>
    /// The kind of the job <paramref name="job"/> names, what <see cref="Snapshot.Jobs"/> and its moments hold (decision
    /// 512): <c>JobKind(Jobs.Build)</c>, the bake's handle; <see cref="None"/> when this data has no such job.
    /// </summary>
    public int JobKind(EntryKey<JobEntry> job)
    {
        ArgumentNullException.ThrowIfNull(job);
        for (var kind = 0; kind < _jobs.Count; kind++)
        {
            if (_jobs[kind] == job.Key)
                return kind;
        }
        return None;
    }

    /// <summary>The look of the job of kind <paramref name="kind"/>, its name, description and icon (decision 512): <c>jobs.build</c>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">No job has that kind.</exception>
    public LookId JobLook(int kind) =>
        (uint)kind < (uint)_jobs.Count
            ? new LookId(JobEntry.Section.Key, _jobs[kind])
            : throw new ArgumentOutOfRangeException(nameof(kind), kind, "No job has that kind.");

    private int Checked(int template) =>
        (uint)template < (uint)_parents.Length
            ? template
            : throw new ArgumentOutOfRangeException(nameof(template), template, "No template has that number.");
}

/// <summary>A look's color (decision 97), as the data writes it, <c>"#5A8C3C"</c>: 0 to 255 a channel, opaque.</summary>
public readonly record struct LookColor(byte Red, byte Green, byte Blue)
{
    /// <summary>Reads <c>#RRGGBB</c>, the one form the data's check lets through.</summary>
    internal static LookColor Parse(string text) => new(Channel(text, 1), Channel(text, 3), Channel(text, 5));

    private static byte Channel(string text, int at) =>
        byte.Parse(text.AsSpan(at, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
}
