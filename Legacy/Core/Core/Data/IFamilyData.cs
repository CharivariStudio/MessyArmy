using Messy.Core.Enums;
using Messy.Core.Fields;

namespace Messy.Core.Data;

public interface IFamilyData
{
    ILocalizedText Name { get; }
    ILocalizedText Description { get; }
    IAssetRef Icon { get; }
    Rgba32 Color { get; }
    
    FamilyType FamilyType { get; }
}