namespace Messy.Core.Fields;

/// <summary>Broad asset category an <see cref="IAssetRef"/> points at —
/// tells a preloader which typed load to issue.</summary>
public enum AssetKind
{
    Sprite,
    Prefab,
    Audio,
    /// <summary>Another data asset (e.g. a Skin reference).</summary>
    Data,
}

/// <summary>
/// Engine-agnostic identity of an asset reference. The core NEVER loads —
/// it only carries the identity (into presentation events, manifests, …).
/// Each engine's UI/loading layer downcasts to its own concrete ref type
/// (UnityAssetRef wrapping <c>AssetReference</c>; GodotAssetRef wrapping a
/// <c>res://</c> path) and loads with its native loader.
/// </summary>
public interface IAssetRef
{
    bool IsEmpty { get; }

    /// <summary>Stable identity string — Addressables GUID on Unity,
    /// resource path on Godot. Cache / dedupe key for preloaders.</summary>
    string Key { get; }

    AssetKind Kind { get; }
}