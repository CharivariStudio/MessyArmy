using Messy.Core.Data;
using SoftwareBrewer.Traits;

namespace Messy.Core.Model;

/// <summary>Family-level traits (Brute, Scout, Mage, …) are inherited by every faction of the family.</summary>
public interface IFamily : IMessyData<IFamilyData>, ITraitHost
{
}
