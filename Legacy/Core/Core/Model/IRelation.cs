using SoftwareBrewer.Properties;

namespace Messy.Core.Model;

public interface IRelation
{
    IFaction Source { get; }
    IFaction Target { get; }
    
    IPropertyMinMax<int> DiplomacyScore { get; }
}
