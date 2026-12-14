# EntryOf

[EntryOf](xref:Loum.Presentation.EntryOf) asks which entry of the data an entity was made from: a unit's type, a
building's kind. It answers "is this a warehouse?" for any entity, by its id, so it works where the snapshot has no slot
for it yet: a building [At](at.md) found under a click, say. It's Loum's own question, so it works for every game.

## What it answers

One [MadeFrom](xref:Loum.Presentation.MadeFrom); none when no entity has that id any more, or it was made from no
entry.

- **[Template](xref:Loum.Presentation.MadeFrom.Template)**, its template's number, the one the snapshot's
  [Templates](xref:Loum.Presentation.Snapshot.Templates) holds for it. Compare it with an entry's number, looked up
  once by its handle, [Looks.TemplateOf(Buildings.Warehouse)](xref:Loum.Presentation.ContentLooks.TemplateOf*), or
  read its entry's section and key, [Looks.Entry(template)](xref:Loum.Presentation.ContentLooks.Entry*),
  `buildings` and `warehouse`: the names its look goes by.

## Asking it

`session.EntryOf(entity)`, after `using Loum;`, the entity by its id: an answer's, or the snapshot's
[IdOf(slot)](xref:Loum.Presentation.Snapshot.IdOf*). A view asks once it knows the entity, and reads the answer in that
frame, or in the next one when it's still to come:

[!code-csharp[](../../Snippets/Queries/EntryOf.cs#Ask)]

For an entity the snapshot holds, its template is already in the snapshot's
[Templates](xref:Loum.Presentation.Snapshot.Templates) channel, by its slot: no need to ask.

## In the console

The entity by its id:

```text
entry_of 42
```

The console answers with its template's number, `template 7`, or `none, at tick 120`.

## Design notes

- A query of Loum's, of the templates its entities are made from: decision 517, built in
  [#382](https://forgejo.nchomelab.ovh/ncadmin/Messy/issues/382).
- Templates and the data's `is` chains: decision 97.
