using System.ComponentModel;

namespace Loum.Ecs;

/// <summary>
/// A value valid for one iteration of its loop only, such as a query's chunk: its spans point into
/// Flecs' memory, which the next chunk reuses. The compiler keeps a <c>ref struct</c> out of
/// fields, but not out of a local declared before the loop; Loum.Analyzers' LOUM2001 does
/// (decision 54). For Loum's chunk and the generated ones: hidden like the generators' other doors
/// (decision 43).
/// </summary>
[EditorBrowsable(EditorBrowsableState.Never)]
[AttributeUsage(AttributeTargets.Struct, Inherited = false)]
public sealed class LoopScopedAttribute : Attribute;
