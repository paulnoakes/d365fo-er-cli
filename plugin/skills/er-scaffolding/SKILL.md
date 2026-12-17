---
name: er-scaffolding
description: "Create new ER configurations with d365fo-er scaffold (data models and model mappings from JSON specs, XML, text and JSON formats, derived configurations) and change existing data models with d365fo-er modify. Covers the provider, the output folder, model and mapping specs, change specs, data sources, bindings and the import steps. Use when the user wants a new ER data model, model mapping or format, a configuration derived from another one, or to add, remove or relabel fields, records or enum values in an existing data model."
applies_when: "User intent mentions creating, generating or scaffolding an ER data model, model mapping, format, data source, binding, mapping spec or model spec, deriving an ER configuration, changing or modifying an existing ER data model (adding or removing fields, records, enums or labels), the ER configuration provider, or importing a new configuration or version into ER."
---

# Creating ER configurations with `scaffold`

> **Load the `d365fo-er` skill first** (setup, rules, command table). Never hand-edit
> ER XML: every change goes through a `d365fo-er` command.

Related topics: Word formats and templates are in **er-word-formats**; simplifying a
derived hierarchy (`scaffold flatten`) is in **er-flatten**; how formulas are typed is
in **er-formulas**.

`scaffold` writes a **new** configuration file (version 1) for the user to import with
**Exchange > Load from XML file** in the ER configurations page. It never changes an
existing file. Every subcommand needs `--name` and `--provider`. Ask the user for the
name **and the Internet address** of their **active ER configuration provider**, and give
both (`--provider`, `--provider-url`) exactly as ER shows them: they can edit only
configurations of that provider, and ER matches the provider by name and address. A
difference (also in case) makes the import fail with "Cannot create a record in
Configuration provider table (ERVendorTable) ... The record already exists". For a whole
configuration (model, mapping, Word format), follow [EXAMPLE.md](https://github.com/paulnoakes/d365fo-er-cli/blob/main/EXAMPLE.md). Options for all subcommands: `--provider-url`, `--description`,
`--country <codes>`, `--status completed|draft` (default `completed`), `--out <file|folder>`
(default: the output folder, see below; file name `<name> <GUID>,1.xml`; an existing
file is never overwritten), `--language` (of labels, default `en-us`).

**Output folder.** Without `--out`, `scaffold` writes to the first of these: the
`D365FO_ER_OUT` environment variable; the `output` of the workspace file
`.d365fo-er.json`, found in the current folder or the nearest parent folder (a relative
path is relative to the file's folder); the current folder. The folder is created if it
does not exist. Each workspace (for example each customer's repository) can have its own
file, `{ "output": "er" }`, so run `scaffold` from inside the workspace. `doctor` shows
the folder and where it comes from in its `output` check; a broken workspace file gives
`INVALID_WORKSPACE`.

| Subcommand | What it writes |
|---|---|
| `model [--spec <file.json>] [--root <name>]` | A data model. Without `--spec`, one empty root record (`--root`, default `Root`). |
| `mapping --model <m> [--root <record>] [--spec <file.json>] [--aot on\|off]` | A model mapping (to model) for the data model. With `--spec`, its data sources and bindings (see below); without, none. |
| `format --model <m> [--root <record>] [--type xml\|text\|json\|word] [--file-name <name>] [--footer <field>] [--document-type <type>]` | A format and its format mapping, with the data model as the `model` data source. |
| `derive --from <c>` | A configuration under `<c>`, with each of its components derived (`Base`), all content kept, and no changes yet. |
| `flatten --spec <file.json>` | New configurations, not derived from anything, for a data model, one of its model mappings and the formats that use it. See "Flatten" below. `--name` is not used. |

- `--model` and `--from` take a file, or a configuration GUID or name in the index
  (its newest indexed version).
- `--root` names the model record to use. It is needed when the model has more than one
  root record (`ROOT_REQUIRED` lists them). Any record of the model is accepted: some of
  Microsoft's formats use records that are not marked as roots.
- **A model spec** is JSON:

  ```json
  { "records": [
      { "name": "Invoice", "root": true, "fields": [
        { "name": "Number", "type": "string", "label": "Invoice number" },
        { "name": "Lines", "type": "list", "of": "Line" },
        { "name": "Status", "type": "enum", "of": "InvoiceStatus" } ] },
      { "name": "Line", "fields": [ { "name": "Amount", "type": "real" } ] } ],
    "enums": [ { "name": "InvoiceStatus", "values": [ "Open", "Closed" ] } ] }
  ```

  Types: `string`, `integer`, `int64`, `real`, `boolean`, `date`, `datetime`, `time`,
  `guid`, `container`, `enum`, `record`, `list` (a record list). `enum`, `record` and
  `list` need `of`. A `label` becomes an ER label in `--language`; an application label
  (`@SYS4376`, `@Module:LabelId`) stays a reference that ER looks up at run time in the
  user's language, with no ER label written. It must exist in a deployed model. Names cannot hold
  `/ \ . ' "`.
- **A mapping spec** gives the data sources and the bindings of `scaffold mapping`:

  ```json
  { "datasources": [
      { "name": "ReportDataProvider", "object": "SalesConfirmDP", "rdp": true },
      { "name": "Enums", "container": true },
      { "name": "NoYes", "parent": "Enums", "enum": "NoYes" },
      { "name": "CompanyInfo", "table": "CompanyInfo" },
      { "name": "$Header", "formula": "FIRSTORNULL(ReportDataProvider.getSalesConfirmHeaderTmp)" },
      { "name": "$ByItem", "groupBy": "$Lines", "fields": [ "ItemId" ],
        "aggregations": [ { "name": "Amount", "function": "sum", "field": "LineAmount" } ] } ],
    "bindings": {
      "Document/SalesId": "'$Header'.SalesId",
      "Lines": "'$Lines'",
      "Lines/ItemId": "'$Lines'.ItemId" },
    "types": { "ReportDataProvider/getSalesConfirmHeaderTmp": "list" } }
  ```

  - A data source has a `name`, an optional `parent` (the path of the data source that
    holds it, `/` between names) and **one** of: `container: true`, `object` (an X++
    object; `rdp: true` for a report data provider, `SRSAttributeSupport`), `class`
    (static methods), `table` (ER's "Table": the table's static methods, such as
    `'find()'`), `tableRecords` (ER's "Table records": a list of records;
    `crossCompany`, `askForQuery`), `enum` (an application
    enum), `formula` (a calculated field) or `groupBy` (a list path, with `fields` and
    `aggregations` of `sum`, `min`, `max` or `count`).
  - `bindings` maps model paths (from the root record, `/` between names) to formulas.
    A list field is bound to a list; its fields are bound with the same list path
    (`'$Lines'.ItemId`), as in Microsoft's mappings.
  - Every formula is compiled (`formula compile`): ER needs the typed tree next to the
    text. The **types of paths** come from d365fo: table fields, table and class
    methods (`'find()'`), relations (`'>Relations'.Name`), enum values. A method of an
    `rdp` object that gives a table record is a record list (`getSalesConfirmDetailsTmp`).
    A path under a calculated field goes on from the path its formula gives
    (`'$Header'.SalesId` → `getSalesConfirmHeaderTmp/SalesId`). A group-by is a
    record list (one record for each group, so bind it to a list) with
    `grouped.<field>`, `aggregated.<name>` and `lines`. `types` gives a type for an exact
    path that d365fo cannot type; with `--aot off` (or no d365fo) all AOT paths need it.
  - All errors are listed in `data.errors` (`at`, `code`, `message`, `formula`,
    `position`) with the code `MAPPING_ERRORS`, and nothing is written. Fix the spec and
    run it again. `details.unbound` lists the model fields that have no binding.
  - d365fo reads each table and class once (about 3 s a call), so a first run can take
    a minute.
- **An XML format** gets one XML element for each field of the root record, nested for
  record fields, repeating (`Zero or many`) for list fields. String, number and date
  fields get a value element bound to the field (`model.Lines.Amount`). Boolean, enum,
  GUID, time and container fields get an element **without** a binding: they are listed
  in `details.unbound`, for the user to bind in the ER format designer. A record field
  inside a record of the same type is left out (`details.skipped`). A `text` or `json`
  format gets an empty file element.
- For a **Word format** (`--type word`), load **er-word-formats**.
- `derive` gives the new components new GUIDs and keeps the GUIDs of format elements,
  so the bindings still apply. Formats, format mappings and data models take the new
  name; model mappings keep theirs. The parent's delta is not copied.
- For **`flatten`**, load **er-flatten**.
- Run `validate` on the new file, then tell the user to import it. Do not edit the new
  file by hand. To change a data model later, use `modify` ("Changing a data model",
  below); other changes are made in the ER designer for now.
- A new file is a `completed` version by default. Keep it so: ER does not import a
  `draft` version ("It is not possible to import configuration in state Draft"), and none of Microsoft's
  2,698 files is a draft (they are `completed` or `shared`). Do not use
  `--status draft` for a file to import. To change a configuration after import, the
  user makes a new draft version of it in ER.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `INVALID_SPEC`, `FILE_NOT_FOUND`,
  `FILE_EXISTS`, `FOLDER_NOT_FOUND`, `INVALID_WORKSPACE`, `NOT_A_DATA_MODEL`, `NOT_ER_CONFIGURATION`,
  `NOT_SUPPORTED`, `ROOT_REQUIRED`, `ROOT_NOT_FOUND`, `NOT_FOUND`, `AMBIGUOUS`, `MAPPING_ERRORS`.

## Changing a data model (`modify`)

`modify <file> --spec <changes.json>` changes an existing data model configuration and
writes it as the **next version**: the same configuration and component GUIDs,
configuration version n+1 (or `--version <n>`), model component version m+1, completed. The input file is
not changed. Mappings and formats cannot be changed this way yet: they come in later
versions of the CLI (docs/design/modify.md).

The change spec uses the model spec's shapes. What exists is left alone; what is new is
added:

```json
{ "records": [
    { "name": "Invoice", "fields": [
      { "name": "DeliveryTerms", "type": "string", "label": { "en-us": "Delivery terms", "sv": "Leveransvillkor" } },
      { "name": "Charges", "type": "list", "of": "Charge" } ] },
    { "name": "Charge", "fields": [ { "name": "Value", "type": "real", "label": "@SYS1234" } ] } ],
  "enums": [ { "name": "Status", "values": [ "Cancelled" ] } ],
  "labels": { "Invoice/Amount": "Total amount" },
  "remove": { "fields": [ "Invoice/OldField" ], "records": [ "OldRecord" ],
              "enumValues": [ "Status/Old" ], "enums": [ "OldEnum" ] } }
```

- Records and enums are found by ID (as `decompile` shows it), or by name when only one
  has it. A record that does not exist is added; `"root": true` marks it as a root.
- A label is a text in `--language` (default `en-us`), an object of language → text, or
  an application label (`@SYS123`), which stays a reference. Give every language that
  the configuration's labels have: `warnings` names the missing ones.
- New fields go in name order when the record's fields are in name order. A new enum
  value goes last, because ER numbers values by position.
- `remove` takes paths `<record or enum>/<field or value>`. A record that a removed field
  hosted (made for that field in the designer) goes with it. A record or enum that a
  field still uses cannot be removed (`MODIFY_IN_USE`).
- Not possible in this version: changing a field's type (`MODIFY_TYPE_CHANGE`; remove the
  field and add it again, then fix its bindings), renaming, and derived models
  (`MODIFY_DERIVED`; change them in the ER designer, or flatten first).
- The new file is `<name> <GUID>,<version>.xml` in `--out`, else the output folder
  (`D365FO_ER_OUT` or `.d365fo-er.json`), else the input file's folder.
- Use `--dry-run on` first: it applies and checks everything and writes nothing.
- The result is checked as `validate` does. A new validation error stops it, and nothing
  is written (`MODIFY_INVALID`, with the issues).
- With an index, `modify` refuses a file that is not the newest indexed version
  (`MODIFY_NOT_NEWEST`, with the newest file), and lists in `dependents` the mappings and
  formats whose bindings use a removed field or record, with the binding and formula.
  `modelUsers` is the number of components that use the model. Formats are found through
  the configuration tree (the formats under the model). The match is by name, so check
  each one. Show the user the dependents: they need a change in the ER designer, or a new
  version from `modify` once mappings and formats are supported.
- **The version number.** ER refuses to import a version that the system already has,
  draft or completed ("Can not overwrite a version"), and a draft cannot be deleted. When
  the user completes version n in ER, or imports a completed version n, ER makes draft
  n+1 at once. So version n+1 is usually taken. Before you run `modify`, ask the user for
  the highest version of the configuration in ER, drafts included, and give `--version`
  one higher. Use the environment where the configuration is changed (the one that
  owns it); other environments usually have fewer versions. A gap in the numbers does no
  harm. `--version` must be higher than the file's version (`INVALID_VERSION`). Never
  change the number by hand.
- On import, ER may warn that an older configuration version holds a component of the
  same version with other content. This is expected: the component number is m+1, and a
  higher component number is refused while a draft exists. The import still works.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `INVALID_SPEC`, `FILE_NOT_FOUND`,
  `FILE_EXISTS`, `FOLDER_NOT_FOUND`, `INVALID_WORKSPACE`, `NOT_ER_CONFIGURATION`,
  `MODIFY_NOT_SUPPORTED`, `MODIFY_DERIVED`, `MODIFY_NOT_NEWEST`, `MODIFY_NOT_FOUND`,
  `MODIFY_EXISTS`, `MODIFY_WRONG_KIND`, `MODIFY_TYPE_CHANGE`, `MODIFY_IN_USE`,
  `MODIFY_EMPTY_ENUM`, `MODIFY_INVALID`, `INVALID_VERSION`, `AMBIGUOUS`, `NO_CHANGES`.
