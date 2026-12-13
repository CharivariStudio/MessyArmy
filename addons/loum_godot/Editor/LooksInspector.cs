#if TOOLS
using Godot;

namespace Loum.GodotKit.Editor;

/// <summary>
/// The inspector of a look Write looks wrote (decision 504): each slot the data owns (decision 100) shown read-only, its
/// source under it, "set in buildings.yaml:24", and an Edit in YAML button opening that line (<see cref="LookInspection"/>);
/// a slot the data leaves out keeps Godot's own editor: the artist's. Added by <see cref="LoumEditorPlugin"/>. Its
/// buttons call its method by name through a group, as the Loum dock's do, never a closure: an assembly reload keeps
/// only a Godot object and a callable naming a method on one.
/// </summary>
[Tool]
public sealed partial class LooksInspector : EditorInspectorPlugin
{
    // The metadata an Edit in YAML button holds its source's file and line in.
    private static readonly StringName FileMeta = "loum_file";
    private static readonly StringName LineMeta = "loum_line";

    // The Edit in YAML buttons' group, whose signal names the button pressed (a C# callable binds no argument).
    private ButtonGroup? _buttons;

    // True while Godot makes a slot's own editor for it: Godot asks the inspector's plugins for it again, this one among
    // them, which then leaves it to Godot (else each ask asks again, until the editor's stack overflows).
    private bool _making;

    /// <summary>
    /// Made by the kit's editor plugin as it enters the editor, and made anew after each C# build reloads the editor's
    /// assemblies, as the plugin is.
    /// </summary>
    public LooksInspector() { }

    /// <summary>True for a look Write looks wrote, whose slots it then shows; false for anything else.</summary>
    public override bool _CanHandle(GodotObject @object) => @object is not null && LookInspection.IsLook(@object);

    /// <summary>
    /// Shows a slot the data owns read-only, with its source under it and an Edit in YAML button, and returns true;
    /// returns false for a slot the data leaves out, which keeps Godot's own editor, the artist's.
    /// </summary>
    // Godot's names, as its EditorInspectorPlugin declares them.
    public override bool _ParseProperty(
        GodotObject @object,
        Variant.Type type,
        string name,
        PropertyHint hintType,
        string hintString,
        PropertyUsageFlags usageFlags,
        bool wide
    )
    {
        if (_making || @object is null || name is null || LookInspection.Source(@object, name) is not var (file, line))
            return false;
        EditorProperty? editor;
        _making = true;
        try
        {
            editor = EditorInspector.InstantiatePropertyEditor(
                @object,
                type,
                name,
                hintType,
                hintString ?? "",
                (uint)usageFlags,
                wide
            );
        }
        finally
        {
            _making = false;
        }
        if (editor is null)
            return false;
        // After the inspector's own pass, which sets each editor's read-only state from the property's, over this one's.
        editor.SetDeferred(EditorProperty.PropertyName.ReadOnly, true);
        editor.TooltipText = "The data's (decision 100): edit it in the YAML, where it's set.";
        AddPropertyEditor(name, editor);
        AddCustomControl(Row(file, line));
        return true;
    }

    // Under the slot: its source, then the button opening it.
    private HBoxContainer Row(string file, int line)
    {
        var row = new HBoxContainer();
        var source = new Label
        {
            Text = LookInspection.Shown(file, line),
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            Modulate = new Color(1, 1, 1, 0.7f),
            TooltipText = "The data owns this slot: Write looks sets it from there, whatever is set here.",
        };
        row.AddChild(source);
        if (_buttons is null || !IsInstanceValid(_buttons))
        {
            _buttons = new ButtonGroup { AllowUnpress = true };
            _ = _buttons.Connect(ButtonGroup.SignalName.Pressed, new Callable(this, MethodName.EditPressed));
        }
        var button = new Button
        {
            Text = "Edit in YAML",
            TooltipText = $"Opens {file} at line {line}.",
            ToggleMode = true,
            ButtonGroup = _buttons,
        };
        button.SetMeta(FileMeta, file);
        button.SetMeta(LineMeta, line);
        row.AddChild(button);
        return row;
    }

    // An Edit in YAML button pressed: its source opened, said in the Output panel.
    private void EditPressed(BaseButton button)
    {
        button.SetPressedNoSignal(false); // a toggle button, for its group's signal: never left pressed
        if (button.ButtonGroup != _buttons || !button.HasMeta(FileMeta) || !button.HasMeta(LineMeta))
            return;
        try
        {
            GD.Print(
                $"Looks: {LookInspection.Open(EditorGame.Load().DataFolder, button.GetMeta(FileMeta).AsString(), button.GetMeta(LineMeta).AsInt32())}"
            );
        }
        catch (Exception error) // whatever failed, the artist reads why, and the editor runs on
        {
            GD.PushWarning($"Looks: {error.Message}");
        }
    }
}
#endif
