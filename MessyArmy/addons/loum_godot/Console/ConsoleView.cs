using System.Text;
using Godot;
using Loum.Presentation;
using Loum.Presentation.Console;

namespace Loum.GodotKit.Console;

/// <summary>
/// The in-game console's view, the scene <c>ConsoleView.tscn</c>: the console's log, the line being typed, its hint
/// and its completions, drawn over everything. Load it once, as an overlay, when the game starts
/// (<see cref="KitScenes.Console"/>): it lives as long as the game. The <see cref="ToggleAction"/> key opens and closes
/// it, the key under Esc unless rebound in Project Settings > Input Map. Enter runs the line, Tab completes the word,
/// Up and Down browse what was typed, Esc closes. While it's open its line has the keyboard, and the keys it doesn't
/// take stop at it: the game's <c>_UnhandledInput</c> gets none, and a node that polls the keyboard skips its keys
/// while <see cref="Typing"/>; a click outside its panel still reaches the game. Its look is the scene's: restyle it
/// in the editor. In a dev build it shows Godot's warnings and errors too, each starting <see cref="GodotLine"/>.
/// </summary>
/// <remarks>
/// #227. It draws on a canvas layer of its own, above the other overlays (the menu's, a HUD's). Godot's lines come
/// through the kit's <c>ConsoleLogger</c>.
/// </remarks>
public sealed partial class ConsoleView : Control
{
    /// <summary>The input action that opens and closes it: added, on the key under Esc, when the project has none.</summary>
    public const string ToggleAction = "loum_console";

    /// <summary>How a line of Godot's own starts in the log: told from a command's answer by it.</summary>
    public const string GodotLine = "godot: ";

    private const string Failed = "#ff7070";
    private const string Warned = "#ffcc66";
    private const string Typed = "#8fa3b8";

    [Export]
    private RichTextLabel _log = null!; // !: set in ConsoleView.tscn

    [Export]
    private LineEdit _input = null!; // !: set in ConsoleView.tscn

    [Export]
    private Label _hint = null!; // !: set in ConsoleView.tscn

    [Export]
    private ItemList _completions = null!; // !: set in ConsoleView.tscn

    // The caret's place when the completions were shown: moved, they're for a word it left, so they go.
    private int _listedAt = -1;

    // The log's lines copied for drawing, reused; the log's version last drawn.
    private readonly List<ConsoleEntry> _entries = [];
    private int _drawn = -1;

#if LOUM_NAMES
    private ConsoleLogger? _logger;
#endif

    /// <summary>The console it shows, the game's one.</summary>
    [Inject]
    internal IConsole Console { get; set; } = null!; // !: filled by the composition, in the constructor

    /// <summary>Whether it's open.</summary>
    public bool IsOpen => Visible;

    /// <summary>
    /// Hides it until opened, adds its <see cref="ToggleAction"/> on the key under Esc when the project has none, and
    /// hooks its line: Enter runs it, typing updates the hint, a completion picked completes the word.
    /// </summary>
    public override void _Ready()
    {
        Visible = false;
        AddToggleAction();
        _input.TextSubmitted += Run;
        _input.TextChanged += _ =>
        {
            _completions.Visible = false; // shown for the line as it was: typing on drops them
            Hinted();
        };
        _completions.ItemActivated += index => Complete(_completions.GetItemText((int)index));
    }

    /// <summary>In a dev build, starts showing Godot's warnings and errors in the log.</summary>
    public override void _EnterTree()
    {
#if LOUM_NAMES
        _logger ??= new ConsoleLogger(Console);
        OS.AddLogger(_logger);
#endif
    }

    /// <summary>In a dev build, stops showing Godot's warnings and errors in the log.</summary>
    public override void _ExitTree()
    {
#if LOUM_NAMES
        if (_logger is not null)
            OS.RemoveLogger(_logger);
#endif
    }

    /// <summary>Opens it, its line taking the keyboard, or closes it, giving the keyboard back to the game.</summary>
    public void Toggle()
    {
        Visible = !Visible;
        if (Visible)
        {
            _input.GrabFocus();
            Hinted();
        }
        else
        {
            _input.ReleaseFocus();
            _completions.Visible = false;
        }
    }

    /// <summary>Runs <paramref name="line"/> as if typed and entered: its answer comes in the log.</summary>
    /// <param name="line">The line, a command and its values: <c>pause off</c>.</param>
    /// <exception cref="ArgumentNullException"><paramref name="line"/> is null.</exception>
    public void Run(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        _input.Clear();
        _completions.Visible = false;
        // The answer is the log's: the task is only awaited by the console, which says what a command throws.
        _ = Console.Submit(line).AsTask();
        Hinted();
    }

    /// <summary>The log as drawn, its text without colours: for a check that reads it, as the smoke run does.</summary>
    public string LogText => _log.GetParsedText();

    /// <summary>The line typed, for a check that types into it, as the smoke run does.</summary>
    internal LineEdit Line => _input;

    /// <summary>
    /// While it's open, stops the keys its line doesn't take (F1, F2…): the game's <c>_UnhandledInput</c> gets none.
    /// Input a node polls, <c>Input.IsActionPressed</c> or <c>Input.GetVector</c>, isn't an event: such a node checks
    /// <see cref="Typing"/> itself.
    /// </summary>
    /// <remarks>The overlay comes after the world in the tree, so it's asked first.</remarks>
    public override void _UnhandledInput(InputEvent @event)
    {
        if (Visible && @event is InputEventKey)
            GetViewport().SetInputAsHandled();
    }

    /// <summary>
    /// Whether a line of text has the keyboard in <paramref name="node"/>'s viewport (the console's, or any other): a
    /// node polling the keyboard in <c>_Process</c> skips its keys then.
    /// </summary>
    /// <param name="node">The node asking, usually <c>this</c>.</param>
    /// <returns>True while a <c>LineEdit</c> or a <c>TextEdit</c> of that viewport has the keyboard.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="node"/> is null.</exception>
    public static bool Typing(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.GetViewport()?.GuiGetFocusOwner() is LineEdit or TextEdit;
    }

    /// <summary>
    /// Takes the console's keys before the game sees them: the <see cref="ToggleAction"/> key opens or closes it, and
    /// while it's open Esc closes it, Tab completes the word, and Up and Down browse what was typed.
    /// </summary>
    public override void _Input(InputEvent @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.IsActionPressed(ToggleAction) && !@event.IsEcho())
        {
            Toggle();
            GetViewport().SetInputAsHandled(); // not typed into the line, nor seen by the game
            return;
        }

        if (!Visible || @event is not InputEventKey { Pressed: true } key)
            return;
        switch (key.Keycode)
        {
            case Key.Escape:
                Toggle();
                break;
            case Key.Tab:
                Complete(null);
                break;
            case Key.Up:
                Browse(Console.History.Previous());
                break;
            case Key.Down:
                Browse(Console.History.Next());
                break;
            default:
                return;
        }

        GetViewport().SetInputAsHandled();
    }

    /// <summary>
    /// Hides the completions once the caret leaves the word they complete, and draws the log again when it changed:
    /// idle, it reads one number a frame.
    /// </summary>
    public override void _Process(double delta)
    {
        if (_completions.Visible && _input.CaretColumn != _listedAt)
            _completions.Visible = false; // the caret left the word they complete
        // Idle, it reads a number a frame: the log is drawn again only when it changed.
        if (Console.Log.Version == _drawn)
            return;
        _drawn = Console.Log.CopyTo(_entries);
        var text = new StringBuilder();
        foreach (var entry in _entries)
        {
            if (text.Length > 0)
                text.Append('\n');
            var colour =
                entry.Kind == ConsoleEntryKind.Input ? Typed
                : entry.Status == ConsoleStatus.Failed ? Failed
                : entry.Status == ConsoleStatus.Warning ? Warned
                : null;
            if (colour is not null)
                text.Append("[color=").Append(colour).Append(']');
            if (entry.Kind == ConsoleEntryKind.Input)
                text.Append("> ");
            text.Append(entry.Text.Replace("[", "[lb]", StringComparison.Ordinal));
            if (colour is not null)
                text.Append("[/color]");
        }

        _log.Text = text.ToString();
    }

    // The line browsed to, its caret at its end.
    private void Browse(string? line)
    {
        if (line is null)
            return;
        _input.Text = line;
        _input.CaretColumn = line.Length;
        Hinted();
    }

    // Tab: the word at the caret completed when one thing fits, the choices shown when several do; a choice picked
    // from the list (choice) replaces the word.
    private void Complete(string? choice)
    {
        var line = _input.Text;
        var with = choice;
        // The word at the caret now: a choice picked from the list replaces the line's as it is.
        var completions = Console.Complete(line, _input.CaretColumn);
        var (start, length) = (completions.Start, completions.Length);
        if (with is null)
        {
            if (completions.Items.Count == 0)
                return;
            if (completions.Items.Count > 1)
            {
                _completions.Clear();
                foreach (var item in completions.Items)
                    _completions.AddItem(item);
                _completions.Visible = true;
                _listedAt = _input.CaretColumn;
                return;
            }

            with = completions.Items[0];
        }

        var after = start + length < line.Length && line[start + length] == ' ' ? "" : " ";
        _input.Text = string.Concat(line.AsSpan(0, start), with, after, line.AsSpan(start + length));
        _input.CaretColumn = start + with.Length + 1;
        _completions.Visible = false;
        _input.GrabFocus();
        Hinted();
    }

    // The command being typed, how it's typed, the parameter at the caret marked.
    private void Hinted()
    {
        if (Console.Hint(_input.Text, _input.CaretColumn) is not { } hint)
        {
            _hint.Text = "";
            return;
        }

        var at =
            hint.Parameter >= 0 && hint.Parameter < hint.Command.Parameters.Length
                ? $"  ← {hint.Command.Parameters[hint.Parameter].Name}"
                : "";
        _hint.Text = hint.Signature + at;
    }

    // The action on the key under Esc, by its place (` on QWERTY, ² on AZERTY), unless the project names one.
    private static void AddToggleAction()
    {
        if (InputMap.HasAction(ToggleAction))
            return;
        InputMap.AddAction(ToggleAction);
        InputMap.ActionAddEvent(ToggleAction, new InputEventKey { PhysicalKeycode = Key.Quoteleft });
    }
}
