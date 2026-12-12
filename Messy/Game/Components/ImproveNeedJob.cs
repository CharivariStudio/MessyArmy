using Loum.Authoring;
using Loum.Core;
using Loum.Ecs;
using Messy.Game.TraitComponents;

namespace Messy.Game;

/// <summary>
/// A unit seeing to one of its needs (decision 513), <c>jobs.improve_need</c>, on the need layer above its task: given
/// when the need enters a zone that interrupts what the unit does, the task paused under it with its grant, and
/// completed once the need is in a zone that no longer would, the task resuming (<see cref="Systems.SeeingToNeeds"/>).
/// One job for every need; using the building it goes to comes with #326's PR 4.
/// </summary>
/// <param name="Target">What it sees to the need at: a building that restores it, picked by PR 4's seam.</param>
/// <param name="Need">The need, its named trait (<c>NeedId</c>), saved by key.</param>
[State, Job(Jobs.ImproveNeed)]
public record struct ImproveNeedJob(SimId Target, Ref<TraitEntry> Need) : IJob;
