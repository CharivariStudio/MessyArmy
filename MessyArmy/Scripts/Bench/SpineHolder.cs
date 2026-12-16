using Godot;

namespace MessyArmy;

/// <summary>
/// A node holding a Spine skeleton the way decision 518's generated look would (its S10): a <c>Resource</c> the inspector
/// restricts to spine-godot's <c>SpineSkeletonDataResource</c>, so the class compiles with the stock GodotSharp.
/// </summary>
internal sealed partial class SpineHolder : Node2D
{
    /// <summary>The skeleton's data, a <c>SpineSkeletonDataResource</c>.</summary>
    [Export(PropertyHint.ResourceType, "SpineSkeletonDataResource")]
    public Resource? Skeleton { get; set; }
}
