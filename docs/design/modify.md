# Design: change existing configurations (`modify`)

Status: **agreed**. Phase 1 (data models) is built.

## The problem

The CLI writes new configurations (`scaffold`, `derive`, `flatten`) and reads existing
ones. It cannot change an existing one. To add a field to a model, bind it in a mapping
and show it in a format, the user goes back to the ER designer, or edits the XML by hand,
which the skill forbids. `modify` closes that gap: the agent describes the change in a
JSON spec, the CLI checks it and writes the next version of the configuration.

## Rules

1. **The input file is never changed.** `modify` writes a new file,
   `<Name> <GUID>,<n+1>.xml`, in the output folder (`--out`, `.d365fo-er.json`,
   `D365FO_ER_OUT`), as `scaffold` does.
2. **All or nothing.** The CLI applies every change in memory, then runs `validate` and
   `formula check` on the result. If one change fails, or the result has an issue that
   the input did not have, nothing is written. The error names the change (`changes[3]`)
   and the reason.
3. **Same identity, next version.** The configuration GUID and the component GUIDs stay
   the same. The configuration `Number` becomes n+1; `PublicVersionNumber` changes its
   last part to match. A component that changed gets the next component number, m+1
   (open question 2); a component that did not change keeps its number. (From Microsoft's files: components
   keep their GUID between versions, and their number is separate from the
   configuration's number. 848 component versions kept their number, 2,346 got a new one.)
4. **Completed by default**, because ER does not import drafts.
5. **Only through the spec.** No free-form XPath edits: each kind of change is a named
   operation that the CLI knows how to write and check.

## Command

```
d365fo-er modify <file> --spec <changes.json> [--model <model file>] [--out <file|folder>] [--dry-run on|off]
```

- `<file>` is a model, mapping or format configuration. The CLI finds the component
  type from the file, so there is one command, not three.
- `--model` is the data model file, for a mapping or format (to check paths and types).
  Without it, the CLI finds the model in the index, as `scaffold mapping` does.
- `--dry-run on` applies and checks the changes, writes nothing, and returns the list of
  changes and the issues. (Every option of the CLI takes a value, as `--aot on|off` does.)

Output (`data`): the new file, the old and new version numbers, one line per change
applied, `labelsAdded`, and `dependents` (see "Changes that affect other
configurations").

## The spec

The spec uses the same shapes as the `scaffold` specs, so an agent that can write a
scaffold spec can write a modify spec. A key at the top level adds or replaces; `remove`
lists what to take out.

### Data model

```json
{
  "records": [
    { "name": "Invoice", "fields": [
        { "name": "DeliveryTerms", "type": "string", "label": "@SYS10091" },
        { "name": "Status", "type": "enum", "of": "InvoiceStatus" } ] },
    { "name": "Charge", "fields": [ { "name": "Amount", "type": "real" } ] }
  ],
  "enums": [ { "name": "InvoiceStatus", "values": [ "Cancelled" ] } ],
  "labels": { "Invoice/Amount": "@SYS1234" },
  "remove": { "fields": [ "Invoice/OldField" ], "records": [ "OldRecord" ] }
}
```

- A record that exists gets the new fields; a new record is added.
- An enum that exists gets the new values; a new enum is added.
- `labels` sets the label of a field that exists (an ER label in the spec's language, or
  an application label as a reference).
- A field that exists with the same name and type is left as it is; with another type,
  the change fails (`MODIFY_TYPE_CHANGE`), because every binding to it would break.
  Renames are not in the first version, for the same reason.

### Model mapping

```json
{
  "datasources": [
    { "name": "DlvTerm", "table": "DlvTerm" }
  ],
  "bindings": { "Invoice/DeliveryTerms": "DlvTerm.find('$Header'.DlvTerm).Txt" },
  "remove": { "bindings": [ "Invoice/OldField" ], "datasources": [ "OldSource" ] }
}
```

- Data sources use the `scaffold mapping` spec. A data source with a name that exists
  fails (`MODIFY_EXISTS`); remove it first to replace it.
- `bindings` adds or replaces a binding. The formula is compiled with the formula
  compiler and type-checked against the model field, as in `scaffold mapping`.
- Removing a data source that a binding or another data source uses fails, and lists
  the users.
- `"mapping": "<name>"` picks one mapping when the file holds several (one per model
  root).

### Format

```json
{
  "elements": [
    { "parent": "Document/Header", "name": "DeliveryTerms", "type": "string" }
  ],
  "bindings": { "Document/Header/DeliveryTerms": "model.Invoice.DeliveryTerms" },
  "enabled": { "Document/Header/DeliveryTerms": "model.Invoice.DeliveryTerms <> \"\"" },
  "remove": { "bindings": [ "Document/Header/Old" ], "elements": [ "Document/Header/Old" ] }
}
```

- `elements` adds XML elements and attributes, or Word cells (`ExcelRange`). For Word,
  the cell's content control must also be in the template: the user adds it in Word,
  then `template --set` puts the template back. `modify` checks that each Word cell has a
  content control in the template, and that each content control has a cell.
- `bindings` and `enabled` set the Value and Enabled bindings.
- Removing an element removes its bindings and its children.

### Point a mapping or format at a new model version

```json
{ "model": "Sales invoice model {GUID},2.xml" }
```

The mapping or format then refers to the new model version (`ModelVersion`), and every
binding is checked against the new model. This is how a change goes down the chain:
model → mapping → format.

## Changes that affect other configurations

Before writing, the CLI asks the index which configurations use what changes: the
mappings and formats that bind a removed field, or that are derived from the file. It
returns them as `dependents`, with the path each one uses. It does not change them: the
agent runs `modify` on each one, starting with the model.

## Derived components

A derived component holds its full content and a `<Delta>` with the changes from its
base. The designer uses the delta to rebase onto a new base version, so a change to the
content only would be lost, or would be wrong, at the next rebase.

- **Phase 1:** `modify` works on components that are not derived (new configurations,
  scaffolded ones, flattened ones). On a derived component it fails with
  `MODIFY_DERIVED` and says to make the change in the ER designer, or to flatten first.
- **Phase 2:** for a derived component, each change also writes the delta operation:
  `ERObjectOperationInsert` for a new element, `ERObjectOperationModify` with
  `ModifiedProperties` for a binding or formula, `ERObjectOperationDelete` for a removal.
  A change to an object that the delta already inserts changes that object only.
  We check this against Microsoft's derived files before we build it.

## Open questions, to test on a D365 system

1. **Answered (2026-12-17).** Import of version n+1 when the system already has a draft
   n+1 (ER makes a draft after each completed version). ER refuses it: "version is not
   completed" while it is a draft, and "Can not overwrite a version" after it is
   completed. A draft cannot be deleted. So `modify` has `--version <n>`: the user gives
   a number higher than the highest version in the owning environment, drafts included.
   The default stays n+1. Tested: ER imports a completed version 4 while draft 3 exists,
   and then makes draft 5. So an import also takes the next number.
2. **Answered (2026-12-17).** The next component number is m+1. Tests on D365, with
   versions 1, 2 and 4 completed and draft 5:
   - configuration 5 or 6 with component 5 or 6: refused, "Data model ... version is not
     completed";
   - configuration 6 with component 2: imported (the draft did not need to be
     completed);
   - configuration 4 with component 2 (while draft 3 existed): imported, with a warning
     that version 2 holds component version 2 with other content. ER removed draft 3
     and made draft 5.
   So ER refuses a component number at or above the draft's number. `modify` keeps m+1
   and the skill says the warning is expected.
3. After importing a new model version, does ER offer to rebase the mapping and format,
   or must they be imported with `ModelVersion` already pointing at it? (The "model"
   change above covers the second case.)

## Plan

1. Model changes, with the output rules above, `--dry-run` and `dependents`. Test on
   flattened and scaffolded files; import one into D365 to answer
   open questions 1 and 2.
2. Mapping changes and the "model" change.
3. Format changes: XML first, then Word cells with the template check.
4. Skill: a "Changing a configuration" section in `er-scaffolding`, or a new topic skill
   `er-modify`, and the rule "change a configuration with `modify`, never by hand".
5. Phase 2: derived components.

Each step is its own pull request with a CHANGELOG line.
