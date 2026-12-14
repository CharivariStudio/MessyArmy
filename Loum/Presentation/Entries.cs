using System.Globalization;
using Loum.Core;
using Loum.Ecs;

namespace Loum.Presentation;

/// <summary>
/// Which entry of the data <paramref name="Entity"/> was made from: a unit's type, a building's kind. It answers "is
/// this a warehouse?" for any entity, by its id, whether or not the snapshot holds it yet. Ask it with
/// <c>session.EntryOf(entity)</c>; its answer is one <see cref="MadeFrom"/>, or none when no entity has that id, or
/// it was made from no entry.
/// </summary>
/// <remarks>
/// Decision 517: Loum's own question, of the templates its entities are made from, answered from the entity's own as
/// the last tick left it (#382).
/// </remarks>
/// <param name="Entity">The entity, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot, or an answer's.</param>
/// <example>
/// A building found under a click told by its kind:
/// <code source="Docs/Presenter/Snippets/Queries/EntryOf.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct EntryOf(SimId Entity) : IQuery<MadeFrom>;

/// <summary>
/// The entry an entity was made from, which <see cref="EntryOf"/> asked about: its template, numbered as
/// <see cref="Snapshot.Templates"/> numbers them. <see cref="ContentLooks.TemplateOf{T}"/> gives an entry's number to
/// compare it with, <c>Looks.TemplateOf(Buildings.Warehouse)</c>, and <see cref="ContentLooks.Entry"/> its section and
/// key.
/// </summary>
/// <param name="Template">The template's number, from 0 below <see cref="ContentLooks.Count"/>.</param>
public readonly record struct MadeFrom(int Template)
{
    /// <summary>Its template's number, <c>template 3</c>, for a log or the console.</summary>
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"template {Template}");
}

/// <summary>
/// Answers <see cref="EntryOf"/> from the entity's template (decision 517): the prefab it was made from, numbered as
/// the snapshot's templates are. Loum's own, added by the session as it starts, since the question is the presenter's
/// and the templates Loum's.
/// </summary>
internal sealed class EntryAnswers(SpawnSystem spawning, World world, ContentLooks looks)
    : IQueryHandler<EntryOf, MadeFrom>
{
    /// <inheritdoc/>
    public void Answer(in EntryOf query, Answer<MadeFrom> answer)
    {
        var entity = spawning.Find(query.Entity);
        if (
            !entity.IsNone
            && world.TryLookup<OwnPrefab>(entity, out var own, out _)
            && looks.Templates.TryGetValue(own.Prefab, out var template)
        )
        {
            answer.Add(new MadeFrom(template));
        }
    }
}
