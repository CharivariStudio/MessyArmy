using Godot;
using Loum.Presentation;

namespace Loum.GodotKit;

/// <summary>
/// Sends a command on behalf of a node, called back with what became of it only while that node lives: a view freed
/// before its order's outcome, a menu closed, a scene changed, is skipped rather than called on a freed object.
/// </summary>
/// <remarks>#407: <see cref="SimSession.Send{T, TState}"/>, the node and its callback as the state, checked with
/// <see cref="GodotObject.IsInstanceValid(GodotObject?)"/>; Loum.Presentation stays free of the engine.</remarks>
/// <example>
/// A building placed from the UI, its outline taken down by the callback, skipped once the node is freed:
/// <code source="Docs/Presenter/Snippets/Kit/Callbacks.cs" region="SendFor" lang="csharp"/>
/// </example>
public static class NodeSends
{
    /// <summary>
    /// Sends <paramref name="command"/> as <see cref="SimSession.Send{T, TState}"/> does, and calls
    /// <paramref name="onDone"/> with <paramref name="node"/> and the command's outcome at the end of the step whose
    /// snapshot shows it, unless the node has been freed by then. Give a static lambda, <c>static (ghost, outcome)
    /// =&gt; ghost.Placed(outcome)</c>: sending then allocates nothing once the session's lists have grown. A callback
    /// that throws fails the step that called it, which <see cref="SimHost"/> stops the game on, as on a failed tick.
    /// </summary>
    /// <typeparam name="T">One of the game's command types: Messy's <c>PlaceBuilding</c>, say.</typeparam>
    /// <typeparam name="TNode">The node the callback is for.</typeparam>
    /// <param name="session">The game's session.</param>
    /// <param name="node">The node the callback is for, given back to it.</param>
    /// <param name="command">The command, naming what it acts on.</param>
    /// <param name="onDone">What to do once the command has run, been refused, or been dropped.</param>
    /// <returns>
    /// The command's number among the player's, as <see cref="SimSession.Send{T}(in T)"/> returns it.
    /// </returns>
    /// <exception cref="ArgumentNullException">The session, the node or the callback is null.</exception>
    /// <exception cref="InvalidOperationException">No system of the game handles that kind of command.</exception>
    /// <exception cref="ObjectDisposedException">The session is disposed.</exception>
    public static long SendFor<T, TNode>(
        this SimSession session,
        TNode node,
        in T command,
        Action<TNode, CommandOutcome> onDone
    )
        where T : unmanaged
        where TNode : GodotObject
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(onDone);
        return session.Send(
            command,
            (Node: node, OnDone: onDone),
            static (sent, outcome) =>
            {
                if (GodotObject.IsInstanceValid(sent.Node))
                    sent.OnDone(sent.Node, outcome);
            }
        );
    }
}
