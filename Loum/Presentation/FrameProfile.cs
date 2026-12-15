using System.Runtime.CompilerServices;
#if LOUM_PROFILE
using Loum.Core;
#endif

namespace Loum.Presentation;

/// <summary>
/// Times a node's part of the frame in the profiler, Tracy, when the game runs its profiling build (the Manual's
/// "Getting started" says how): <c>using var zone = FrameProfile.Zone(this);</c> first in a view's <c>_Process</c>
/// shows how long the view took each frame, as a zone named by the node's type and its method,
/// <c>UnitsView._Process</c>. The sim's own work is timed already: each tick, its systems, and the snapshot taken or
/// built. In every other build it does nothing and costs nothing, so the zones stay in the code.
/// </summary>
/// <remarks>
/// #416. The profiling build is <c>-c Profile</c> (decision 369); a Godot game runs it through a tool that puts it in
/// place of the Debug build, the only one Godot's editor binary loads (the Manual says which). A zone is two native
/// calls: one per node and frame, never per unit drawn (CSharpRules X7). Its location is made the first time a node's
/// type and method ask, then read without allocating.
/// </remarks>
/// <example>
/// A view timing its frame:
/// <code source="Docs/Presenter/Snippets/Kit/Host.cs" region="ProfiledView" lang="csharp"/>
/// </example>
public static class FrameProfile
{
    /// <summary>
    /// Begins a zone named by <paramref name="node"/>'s type and the calling method, ended when the returned value is
    /// disposed: hold it in a <c>using</c> for the whole of the method.
    /// </summary>
    /// <param name="node">The node timed: <c>this</c>.</param>
    /// <param name="member">The calling method: given by the compiler.</param>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
    public static FrameZone Zone(object node, [CallerMemberName] string member = "")
    {
        ArgumentNullException.ThrowIfNull(node);
#if LOUM_PROFILE
        Tracy.BeginFrameZone(node.GetType(), member);
        return new FrameZone(open: true);
#else
        _ = member;
        return default;
#endif
    }
}

/// <summary>A zone <see cref="FrameProfile.Zone"/> began; disposing of it ends the zone.</summary>
public readonly ref struct FrameZone
{
#if LOUM_PROFILE
    private readonly bool _open;

    internal FrameZone(bool open) => _open = open;
#endif

    /// <summary>Ends the zone.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822",
        Justification = "using needs an instance Dispose; outside the Profile build it has nothing to end."
    )]
    public void Dispose()
    {
#if LOUM_PROFILE
        if (_open)
            Tracy.EndZone();
#endif
    }
}
