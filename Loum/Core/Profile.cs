using System.Runtime.CompilerServices;

namespace Loum.Core;

/// <summary>
/// Tracy's zones for game code (decision 371), in the Profile build: <c>using (Profile.Zone()) { ... }</c>
/// times what it wraps, named by the system it runs in, its method and its line
/// (<c>HungerSystem.Run:42</c>), from the call site: no string written by hand. Loum zones each
/// tick, each system and each worker's share on its own; a zone inside a system shows where its
/// time goes, which Tracy's sampling can't see in JIT-compiled C#. In every other build it does
/// nothing, and the JIT removes the call.
/// </summary>
public static class Profile
{
    /// <summary>Begins a zone, ended by the returned value's <see cref="ProfileZone.Dispose"/>.</summary>
    /// <param name="member">The calling method: given by the compiler.</param>
    /// <param name="line">The calling line: given by the compiler.</param>
    public static ProfileZone Zone([CallerMemberName] string member = "", [CallerLineNumber] int line = 0)
    {
#if LOUM_PROFILE
        Tracy.Begin(Tracy.CallSite(member, line));
        return new ProfileZone(open: true);
#else
        _ = (member, line);
        return default;
#endif
    }
}

/// <summary>A zone <see cref="Profile.Zone"/> began; <see cref="Dispose"/> ends it.</summary>
public readonly ref struct ProfileZone
{
#if LOUM_PROFILE
    private readonly bool _open;

    internal ProfileZone(bool open) => _open = open;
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
            Tracy.End();
#endif
    }
}
