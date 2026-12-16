using Godot;

namespace Messy.Presenter;

/// <summary>
/// The loading screen (Loading.tscn), the game's transition: a bar over everything, the console included. Loaded once
/// by the Bootstrap, it stays for the whole game, hidden: whoever waits on a load opens it, passes it as that load's or
/// switch's progress (it is the progress it shows), then closes it.
/// </summary>
public sealed partial class LoadingScreen : CanvasLayer, IProgress<float>
{
    [Export]
    private ProgressBar _bar = null!; // !: set in Loading.tscn

    /// <summary>Shown, its bar empty: a wait begins.</summary>
    public void Open()
    {
        _bar.Value = 0;
        Show();
    }

    /// <summary>Hidden until the next wait.</summary>
    public void Close() => Hide();

    /// <inheritdoc/>
    public void Report(float value)
    {
        // A report can arrive late (a Progress<T> posts them): after Close it fills a hidden bar, which Open empties;
        // after the screen is freed, at the game's end, it's dropped.
        if (IsInstanceValid(this) && IsInstanceValid(_bar))
            _bar.Value = value;
    }
}
