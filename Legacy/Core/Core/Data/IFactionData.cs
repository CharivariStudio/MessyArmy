using Messy.Core.Fields;

namespace Messy.Core.Data;

public interface IFactionData
{
    ILocalizedText Name { get; }
    ILocalizedText Description { get; }
    IAssetRef Icon { get; }
    Rgba32 Color { get; }
}