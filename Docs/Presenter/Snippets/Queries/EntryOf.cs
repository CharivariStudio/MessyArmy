using Loum;
using Loum.Presentation;
using Loum.Presentation.Looks;
using Messy.Content;
using Messy.Game.Commands;

namespace Messy.Snippets;

/// <summary>A clicked building told by its kind: its entry asked by its id, which a slot may not hold yet.</summary>
internal sealed class EntryOfSnippets(SimSession session)
{
    #region Ask
    private readonly int _warehouse = session.Looks.TemplateOf(Buildings.Warehouse); // looked up once
    private QueryHandle<MadeFrom> _kind; // the clicked building's entry, asked: kept while its answer waits

    // A building found under a click, by At's answer: which entry it is, asked by its id.
    public void Clicked(OnTile on)
    {
        if (!on.HasBuilding)
            return;
        _kind = session.EntryOf(on.Building);
        Show(); // answered at once where the sim can, else by the next frame
    }

    // Once a frame, after the session's step: the building's panel, once its entry has come.
    public void Show()
    {
        if (!_kind.Ready || !_kind.TryGet(out var answer))
            return; // nothing asked, or not yet
        _kind = default; // read once
        if (answer.IsEmpty)
            return; // gone since the click
        var template = answer[0].Template;
        if (template == _warehouse)
            ShowStock(); // a warehouse's own part of the panel
        ShowTitle(session.Looks.Entry(template)); // buildings and warehouse: the names its look goes by
    }
    #endregion

    private static void ShowStock() { }

    private static void ShowTitle(LookId entry) => _ = entry;
}
