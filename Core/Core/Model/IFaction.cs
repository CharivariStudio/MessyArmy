using Messy.Core.Data;
using SoftwareBrewer.Properties;
using SoftwareBrewer.Traits;

namespace Messy.Core.Model;

/// <summary>
/// <see cref="ITraitHost.Traits"/> should have <c>Family.Traits</c> as its parent, and the
/// faction's units/buildings should have this faction's container as theirs.
/// </summary>
public interface IFaction : IMessyData<IFactionData>, ITraitHost
{
    IFamily Family { get; } 
    IPropertyMinMax<int> Happiness { get; }
    IReadOnlyList<IRelation> Relations { get; }
}
