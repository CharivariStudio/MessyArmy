using Loum.GodotKit;
using Messy.Game;

namespace Messy.Presenter;

/// <summary>
/// The smoke runs' part of the host (decision 506): the sim's own map, which the smoke runs, being tests, compare what
/// the views draw with, and the smoke run's seed (<see cref="Smoke.Seed"/>), which <c>-- --smoke</c> starts on unless a
/// <c>--seed</c> is given. A file the presenter profile's ban names apart (<c>.editorconfig</c>), as the smoke runs'
/// are: no view reads the sim's map, only its facts (<see cref="MessySimHost.Map"/>) and what the session's queries
/// answer.
/// </summary>
public sealed partial class MessySimHost
{
    private MessyMap? _simMap;

    // A restart's new map, made on the sim's thread before the session took or refused the restart: the sim's map once
    // the host sees the restart ran, dropped if it was refused (#404).
    private MessyMap? _madeMap;

    /// <summary>
    /// The sim's own map, for the smoke runs alone: from <c>_Ready</c> on. With the sim on a worker, read only while
    /// it's idle (<see cref="SimHost.SimIdle"/>): paused and settled by <see cref="SimHost.StepNow"/>, with no tick
    /// asked since. Read while the worker may tick, it throws rather than give a map a tick is editing (#404). After a
    /// restart, the new game's once the session has taken it, the old game's while it hasn't.
    /// </summary>
    internal MessyMap SimMap
    {
        get
        {
            if (!SimIdle)
            {
                throw new InvalidOperationException(
                    "The sim's map is read while its worker may tick: pause the host and StepNow before reading it."
                );
            }
            // Taken here, on the main thread, the sim idle: the restart's outcome is the session's by now. Of several
            // restarts carried together only the last made is kept, which the console's one at a time never meets.
            if (!Session.Restarting && Interlocked.Exchange(ref _madeMap, null) is { } made)
                _simMap = Session.LastRestart is null ? made : _simMap; // refused: its sim was disposed
            return _simMap
                ?? throw new InvalidOperationException("The sim's map comes with the session: read it from _Ready on.");
        }
    }

    /// <inheritdoc/>
    public override void _Ready()
    {
        // A smoke run starts on its own seed (#396), unless the command line gives one, which the kit's host reads over
        // Seed.
        if (Godot.OS.GetCmdlineUserArgs().AsSpan().Contains(Smoke.Argument))
            Seed = Smoke.Seed;
        base._Ready();
    }

    partial void Started(MessyGame game) => _simMap = game.Map;

    partial void Made(MessyGame game) => Volatile.Write(ref _madeMap, game.Map);
}
