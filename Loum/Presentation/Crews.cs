using System.Globalization;
using Loum.Core;

namespace Loum.Presentation;

/// <summary>
/// Who works on <paramref name="Target"/>: every unit holding a job on it, a site's builders say, whether it's doing
/// that job now or has paused it for another. Ask it with <c>session.CrewOf(target)</c>; its answer is a
/// <see cref="CrewMember"/> per job, by unit then layer, empty when nobody works on it.
/// </summary>
/// <remarks>
/// Decision 517: Loum's own question, of its jobs (decisions 512 and 513), answered from the jobs' index as the last
/// tick left it. A unit holding two jobs on the same target, on two layers, is in it twice.
/// </remarks>
/// <param name="Target">What the crew works on, by its id: the snapshot's <see cref="Snapshot.IdOf"/> of its slot.</param>
/// <example>
/// A site's crew asked by a view each frame, the waiting path shown as such:
/// <code source="Docs/Presenter/Snippets/Queries/CrewOf.cs" region="Ask" lang="csharp"/>
/// </example>
public readonly record struct CrewOf(SimId Target) : IQuery<CrewMember>;

/// <summary>
/// A unit working on what <see cref="CrewOf"/> asked about: which unit, on which layer its job is, and whether that job
/// is the one it's doing now.
/// </summary>
/// <param name="Unit">The unit, by its id: <see cref="Snapshot.SlotOf"/> gives its slot.</param>
/// <param name="Layer">
/// The layer its job is on, from 0, the top one: the same place as <see cref="Snapshot.Jobs"/> takes.
/// </param>
/// <param name="Active">
/// True when it's the job the unit is doing now; false when it has paused it for a job on a layer above, a need it sees
/// to, and will come back to it.
/// </param>
public readonly record struct CrewMember(SimId Unit, int Layer, bool Active)
{
    /// <summary>The unit, its layer and whether it's active, <c>unit 3, layer 1, active</c>, for a log or the console.</summary>
    public override string ToString() =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"unit {Unit.Value}, layer {Layer}, {(Active ? "active" : "paused")}"
        );
}

/// <summary>
/// Answers <see cref="CrewOf"/> from the sim's jobs (decision 517): the crew <see cref="Assigning.On"/> holds. Loum's
/// own, added by the session as it starts, since the question is the presenter's and the jobs are Loum's.
/// </summary>
internal sealed class CrewAnswers(Assigning assigning) : IQueryHandler<CrewOf, CrewMember>
{
    /// <inheritdoc/>
    public void Answer(in CrewOf query, Answer<CrewMember> answer)
    {
        foreach (var holder in assigning.On(query.Target))
            answer.Add(new CrewMember(holder.Unit, holder.Layer, holder.Active));
    }
}
