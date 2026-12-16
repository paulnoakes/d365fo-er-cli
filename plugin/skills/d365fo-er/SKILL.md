---
name: d365fo-er
description: "Electronic Reporting (ER) configuration skill for Dynamics 365 Finance & Supply Chain Management, powered by the d365fo-er CLI. Use whenever the user works with ER configurations as files: exported ER XML, data models, model mappings, formats, format mappings, bindings, ER formulas, or configuration versions and dependencies — reading, reviewing, searching, validating or creating them. Not for X++ code or AOT objects (use the d365fo-cli skill for those, including X++ that runs an ER format)."
---

# Electronic Reporting (ER) configurations — `d365fo-er` CLI

This skill tells Claude how to work with **ER configurations** (the XML that the ER
designer in D365 F&SCM exports and imports) through the `d365fo-er` command-line tool.

> **Scope.** This skill covers ER *configuration files*: data models, model mappings,
> formats and their formulas. `d365fo-er` is the sister tool of `d365fo` (d365fo-cli)
> and depends on it. For X++, AOT objects, or X++ code that calls an ER format, use the
> **d365fo-cli** skill. A task can need both: for example, a new table field (d365fo-cli)
> that a model mapping then binds (this skill).

## Mandatory first steps

Run the CLI through the shell tool (Bash, or PowerShell on Windows):

```sh
d365fo-er doctor
```

It checks this CLI and d365fo-cli (installed, its version, and `d365fo doctor`). It
can take up to a minute, because `d365fo doctor` checks the index. Run it once per
session, not before every command.

- If it returns `"ok": true`, continue. If `data.hasWarnings` is true, tell the user
  which checks warn.
- If it returns `"ok": false` (`SETUP_INCOMPLETE`), read `data.checks`: each failed
  check has a `detail` and a `fix`. Tell the user. If only the `d365fo.*` checks fail,
  you can still read ER files, but you cannot check AOT names, so say that any table,
  class or enum name you report is unchecked.
- If `d365fo-er` is not found, **stop** and ask the user to install it:
  `dotnet tool install --global d365fo-er-cli` (it needs the .NET 10 SDK). If a command
  in this skill is unknown to the installed CLI, ask the user to update it:
  `dotnet tool update --global d365fo-er-cli`.
  Do not fall back to reading or writing ER XML by hand.
- If the installed `d365fo-er` has no `doctor` command (`UNKNOWN_COMMAND`), it is an
  older version: run `d365fo-er version` and `d365fo doctor --output json` instead.

Then run `d365fo-er help` to get the commands that this installed version has. The
installed version can be older or newer than this skill: **`help` is the truth.**

## How to read the output

Every command prints one JSON envelope and sets the exit code:

```json
{ "ok": true,  "command": "version", "data": { "...": "..." } }
{ "ok": false, "command": "frobnicate", "error": { "code": "UNKNOWN_COMMAND", "message": "..." } }
```

- Exit code `0` means `ok: true`; exit code `1` means `ok: false`.
- Read `data` on success. On failure, act on `error.code` (stable, for logic) and show
  `error.message` (for people) to the user. Do not guess past an error.
- Do not parse anything outside the envelope.

## Rules

1. **Never hand-edit ER XML.** Do not write or change an exported configuration with
   Edit/Write, `sed`, PowerShell `Set-Content`, or a script. ER XML is full of GUIDs,
   version references and cross-references that break silently, and a broken file can
   fail on import or, worse, import and produce wrong output. Use a `d365fo-er` command.
   If no command can do the change, say what change is needed and in which file, and
   let the user make it in the ER designer.
2. **Never invent GUIDs, version numbers or configuration names.** Take them from CLI
   output or from the user.
3. **Check AOT names with `d365fo`.** ER data sources name AOT objects: tables and
   their relations (`Table`, `<Relations` paths), classes (`ClassName`), enums
   (`EnumName`) and extended data types (`ExtendedDataTypeName`). Look them up with
   `d365fo search` / `d365fo get` before you use or report them; never guess a table,
   field, relation or enum name.
4. **Keep customer data out of git and out of issues.** Real ER exports can contain
   customer data and licensed Microsoft content. Keep local samples in `local-samples/`
   (git ignores it). Only shareable, anonymised samples go in `tests/samples/`.
5. **Say what the CLI cannot do yet.** If the user asks for something that no command
   in `help` does, say so plainly, and suggest that a command for it is added to the
   CLI. Do not work around it with raw XML.
6. **Import is the user's step.** Claude prepares and checks files; the user imports them
   into an environment through the ER workspace.

## Commands

The table lists the commands in this version of the CLI. A test in the d365fo-er-cli
repository fails if this table and `d365fo-er help` disagree, so keep them in step.

<!-- commands:start -->
| Command | What it does |
|---|---|
| `d365fo-er info <file>` | Read one exported ER configuration and report its name, kind, version, parent and components. |
| `d365fo-er decompile <file> [--component <kind\|name>] [--path <path>] [--depth <n>] [--max-nodes <n>] [--language <id>]` | Show one exported ER configuration as a readable tree: model records and fields, data sources, format elements with their bindings, mapping bindings, and the delta of a derived component. |
| `d365fo-er template <file> [--out <folder>] [--placeholders on\|off] [--set <template file>]` | Write the template files (.docx, .xlsx) of a format configuration to disk, to edit in Word or Excel. With `--placeholders on` (optional), Word text controls whose element ER always writes get a sample value (`[Label]`) instead of Word's placeholder, which shows only in Design Mode; `placeholdersNotFilled` lists the others. `--set` puts a template file back in place of the format's template (all versions in the file); import the file only if that version is not in ER yet. |
| `d365fo-er validate <file> [--aot on\|off] [--max-issues <n>]` | Check one exported ER configuration: references to other configurations and their versions (in the index), bindings against the data model and the format, the data source names in formulas, and AOT names in data sources (through d365fo). |
| `d365fo-er scaffold model\|mapping\|format\|derive\|flatten --name <name> --provider <provider> [--spec <json>] [--model <file\|id\|name>] [--from <file\|id\|name>] [--root <record>] [--type xml\|text\|json\|word] [--footer <field>] [--document-type <type>] [--placeholders on\|off] [--embedded-fonts remove\|keep] [--aot on\|off] [--status completed\|draft] [--out <file\|folder>]` | Write a new configuration file to import into ER: a data model (from a JSON spec), a model mapping (with data sources and bindings from a JSON spec) or a format for a data model (an XML format gets one element per model field, a Word format one content control per field in a generated template, bound to it), or a configuration derived from another one, or (`flatten`) a model, a model mapping and its formats copied into new configurations that keep only what the formats use. |
| `d365fo-er formula compile <text> [--model <file\|id\|name>] [--root <record>] [--types <file.json>] [--target <type>] \| check <file> [--max-issues <n>]` | Compile a formula into the expression tree that ER stores next to its text (compile), or find the formulas in a configuration whose text and stored tree do not agree (check). |
| `d365fo-er index add <folder> \| refresh \| status \| remove <folder>` | Keep the configuration index: a catalogue of the ER exports in the folders you add. |
| `d365fo-er search [text] [--kind <kind>] [--country <code>] [--parent <id\|name>] [--limit <n>]` | Find configurations in the index by name, description, ID, kind, country or parent. |
| `d365fo-er show <id\|name> [--version <n>]` | Show one configuration from the index: versions, parent chain, children, and components with their data model and base resolved. |
| `d365fo-er find <field\|element\|datasource\|formula\|function> [text] [--kind <kind>] [--in <id\|name>] [--limit <n>]` | Search inside the newest version of each indexed configuration: model fields, format elements, data sources, formulas, and formula functions with examples. |
| `d365fo-er doctor` | Check the setup: this CLI, d365fo-cli (installed, its version, and `d365fo doctor`), and the configuration index. |
| `d365fo-er version` | Show the CLI version. |
| `d365fo-er help` | Show this list of commands. |
<!-- commands:end -->

### Reading a configuration with `info`

`d365fo-er info <file>` returns, in `data`:

- `configuration`: `id`, `name`, `kind` (`DataModel`, `ModelMapping` or `Format`),
  `version`, `publicVersion` (the version chain shown in the ER workspace, for example
  `43.56.26`), `status` (`Draft`, `Completed`, `Shared`, `Discontinued`), `vendor`,
  `countryRegionCodes`, and `parent` (the configuration it sits under, with version).
- `components`: one entry per data model, model mapping, format or format mapping, with
  `id`, `version`, `name`, `derivedFrom` (the base component, if derived) and `hasDelta`.
  A data model lists its `roots`. A model mapping gives its `model` and `direction`
  (`ToModel`, or `ToDestination` for import). A format gives its `fileTypes` (`XML`,
  `Text`, `Excel`, `Word`, `JSON`, `PDF`: the files it makes, or the file it reads when
  `import` is true). A format mapping gives the
  `format` it binds.

Facts to remember when you explain the output:

- `parent` places the configuration in the configuration tree (usually a format under
  its data model). Only `derivedFrom` on a component means that it is derived from a
  base component.
- A file holds only its own components. The data model of a format is in the parent's
  file.
- Error codes: `MISSING_ARGUMENT`, `FILE_NOT_FOUND`, `INVALID_XML`,
  `NOT_ER_CONFIGURATION`.

### Reading a whole configuration with `decompile`

`decompile` shows everything in one file as a tree. Use it to explain, review or copy
a configuration.

- **Data model:** `records`, each with `fields` (name, type, typeDescriptor, label) or,
  for an enumeration, `values`.
- **Model mapping:** `model`, `root`, `direction`, `dataSources` (a tree), `bindings`
  (model path and formula), `validations` and, for import, `destinations` (tables).
- **Format:** `elements` (a tree). Each element has its `kind`, `properties`, the
  `binding` that gives its value and other `bindings` (FileName, Enabled, Validation
  rules with condition and message). The format mapping's bindings are put on the
  elements, so the format mapping shows only its `dataSources`.
- **Derived component:** `delta` lists the Insert, Modify and Delete operations, with
  element paths where they can be found.
- Labels (`@GER_LABEL:Id`) are shown as text in `--language` (default `en-us`). The
  top-level `labels` map gives the text for a formula that uses a label
  (`@"GER_LABEL:Id"`). A derived configuration uses labels of its parents: with an index,
  `labelsFrom` says which parent files gave them. Without an index, they stay as
  `@GER_LABEL:Id`. A few Microsoft exports name labels that are in no file.
- Large formats can have 50,000 elements. The output stops after `--max-nodes` (default
  2,000) and `limits` says how many were left out. Look at the top first with
  `--depth 3`, then show one part with `--path Root/Child/Element`, or one component
  with `--component Format`.
- A data source with `under` sits below a field of another data source, for example a
  calculated field under `'$Payments'/Creditor/PostalAddress`.
- Error codes: `FILE_NOT_FOUND`, `INVALID_XML`, `NOT_ER_CONFIGURATION`, `PATH_NOT_FOUND`,
  `COMPONENT_NOT_FOUND`, `INVALID_ARGUMENT`.

### Checking a configuration with `validate`

Run `validate` before you import a configuration, and after you change one. It reads one
file and reports `issues`, each with `severity`, `code`, `component`, `path` and
`message`. `valid` is false when there is an error. `checks` says which checks ran.

- **References (needs the index):** the parent configuration, the data model of a model
  mapping, the format of a format mapping, and the base of a derived component. The file
  must be indexed (`REFERENCE_NOT_INDEXED`), with the version that is named
  (`VERSION_NOT_INDEXED`). Both are warnings: the referenced file is only missing from
  the index. Without an index, these checks are skipped.
- **Bindings (errors):** each model mapping binding must name a field path of its data
  model (`MODEL_PATH_NOT_FOUND`, `MODEL_ROOT_NOT_FOUND`), and each format mapping binding
  an element of its format (`BINDING_TARGET_MISSING`). Paths are checked against the
  model version that the mapping names, its newest indexed version, and the base of a
  derived model, because ER runs a mapping with later model versions.
- **Data sources:** a parent that does not exist is an error
  (`DATA_SOURCE_PARENT_MISSING`); two data sources with the same path are a warning
  (`DUPLICATE_DATA_SOURCE`).
- **Formulas (warnings):** the first name of each path in a formula must be a data
  source, a parameter of the calculated field, or a data source next to it
  (`FORMULA_NAME_NOT_FOUND`). The check reads names only; it does not parse types.
- **AOT names (warnings, through d365fo):** tables, views, data entities, maps, classes,
  enums and EDTs that data sources and import destinations use
  (`AOT_NAME_NOT_FOUND`). Case is ignored. X++ kernel types (`NoYes`, `RecId`,
  `Common`, `xSession` ...) are accepted. Use `--aot off` to skip, for example on a
  machine with no D365FO index. `AOT_NAME_NOT_CHECKED` (info) means d365fo could not
  answer.
- In Microsoft's 2,698 published files, `validate` finds errors in 2 files (12 stale model
  bindings) and 81 formula warnings. So a warning is a thing to look at, not proof
  of a fault.
- Error codes of the command: `FILE_NOT_FOUND`, `INVALID_XML`, `NOT_ER_CONFIGURATION`,
  `MISSING_ARGUMENT`, `INVALID_ARGUMENT`.

### Creating a configuration with `scaffold`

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
- **A Word format** (`--type word`) gets a generated .docx template, stored in the format
  (base64, as ER stores it) and also written next to the file (`details.template`):
  - The format tree is the one Microsoft's Word formats use: an
    `ERTextFormatExcelFileComponent` with one `ERTextFormatExcelRange` for each record
    and list field (a list is vertical, bound to the model list) and one
    `ERTextFormatExcelCell` for each other field, bound to it. Names are the model path
    joined by `_` (`Lines_ItemId`).
  - The template has a title, a two-column table for each record, a table with a
    repeating row for each list (the fields of a record in a list are more columns), and
    the root's own fields as "Label: value" lines. Each value is a content control whose
    tag is the cell name, bound to the custom XML part `Report` (one element for each
    range and cell). A list inside a list is left out (`details.skipped`).
  - `--footer <field>` puts a record field of the root (for example `Company`) on one
    line in the page footer. ER fills these content controls (tested).
  - Every content control allows carriage returns (`<w:text w:multiLine="1"/>`, "Allow
    carriage returns" in Word), so a multi-line value such as an address keeps its
    lines. Without it, Word joins the lines with no break.
  - `--document-type <type>` (any format type) writes a business document type tag
    (`ERBusinessDocumentTypeTag`) with a `PrintMgmtDocumentType` value, for example
    `SalesOrderConfirmation`. **Print management lists an ER format for a document type
    only when its configuration has this tag** (`ERPrintMgmtReportFormatSubscriber`);
    without it, only the SSRS report shows. The value is checked against the enum
    through `d365fo` (`--aot off` skips the check).
  - Numbers use `NumericFormat="#,##0.00"`. Boolean, enum and other cells that are not
    text, number or date are not bound (`details.unbound`).
  - Each bound content control, and its value in the custom XML part, holds a sample
    value: `[Label]` for text, `1,234.56` for real, `1` for integers, `2026-12-31` for
    dates. So the layout can be edited in Word with text in place; ER replaces the values
    at run time. Controls that the format does not bind (booleans, enums) stay empty.
    `--placeholders off` leaves all of them empty. See "Sample values in Word templates". Embedded fonts are removed from the
    template (`--embedded-fonts keep` keeps them).
  - To change the layout, edit the .docx in Word and keep the content controls (their
    tags and data bindings), then load it in the ER format designer (Attachments).
- `derive` gives the new components new GUIDs and keeps the GUIDs of format elements,
  so the bindings still apply. Formats, format mappings and data models take the new
  name; model mappings keep theirs. The parent's delta is not copied.
- **Flatten** replaces a deep hierarchy (a format derived from a format derived from
  Microsoft's, a model derived from Microsoft's) with three levels of your own: a data
  model, a model mapping under it, and formats under it. The spec is JSON; paths are
  relative to the spec file:

  ```json
  { "model":   { "file": "Invoice model.xml", "name": "Sales invoice model" },
    "mapping": { "file": "Invoice model mapping.xml", "component": "Sales invoice", "name": "Sales invoice mapping" },
    "formats": [ { "file": "Sales invoice.xml", "name": "Sales invoice (Word)" } ],
    "labels": { "languages": [ "en-us", "sv" ], "model": false } }
  ```

  - `component` names the model mapping in the mapping file (needed when the file has
    more than one for the model; `MAPPING_REQUIRED` lists them). Its root record is the
    root of the new model.
  - The model keeps the records, fields and enums under the root that the formats bind
    (`ItemPath`s under their model data source), and the enums that model enum data
    sources name. The mapping keeps the bindings of those fields and the data sources
    that they need, also through formulas, group-by lists, parents and caches. Formats
    keep all their content, with new GUIDs, and their model data sources point at the
    new model, version 1.
  - Labels (all languages) are copied from the source files and their parents. Put the
    parents in the index first (`index add`), because a derived model often has no
    labels of its own. `labelsNotFound` lists labels that no configuration of the chain
    holds; they stay references, as in the source.
  - `"placeholders": true` puts sample values (`[Label]`) in the bound text controls of
    Word templates, as `template --placeholders on` does. Default: templates are copied
    as they are. See "Sample values in Word templates".
  - `labels.languages` copies only those languages (default: all). A derived model can
    carry Microsoft's 60+ languages, which makes the model file large.
  - `labels.model: false` copies no captions or descriptions of model records and fields
    (the ER designer then shows the names). Labels of enum values are still copied,
    because a format can print them. Labels in formulas are always copied.
  - Fonts that Word embedded in .docx templates ("Embed fonts in the file") are removed
    by default. `"removeEmbeddedFonts": false` or `--embedded-fonts keep` keeps them. They can make a format many MB, which ER loads at the
    first run. Check that the fonts are installed where the documents are converted to
    PDF.
  - The print management tag of each format is kept (`documentType` overrides it).
  - Nothing is written if a check fails. Run `validate` and `formula check` on each new
    file (with the output folder in the index), then import the model, the mapping and
    the formats.
- **Sample values in Word templates** are optional: a help for editing the layout in
  Word, not part of the report. Turn them off with `--placeholders off` (scaffold) or
  leave them off (`template`, `flatten`, the default there).
  - ER writes a value into a control only when the format has a cell with a value
    binding for it, and the cell is enabled. A sample value in any other control is
    printed as it is. The CLI fills only controls whose cell has a value binding and no
    Enabled condition, and lists the rest (`placeholdersNotFilled`).
  - It cannot see everything: a binding that gives no value in some cases, or a
    template edited later, can still leave a sample on a document. So tell the user to
    print test documents (with data for each optional field, and without) and to check
    for `[...]`, `1,234.56`, `1` or `2026-12-31` text. Samples that show up must be
    removed by hand in Word, or the template regenerated without them, before the
    format goes live.
- Run `validate` on the new file, then tell the user to import it. Do not edit the new
  file: further changes are made in the ER designer.
- A new file is a `completed` version by default. Keep it so: ER does not import a
  `draft` version ("It is not possible to import configuration in state Draft"), and none of Microsoft's
  2,698 files is a draft (they are `completed` or `shared`). Do not use
  `--status draft` for a file to import. To change a configuration after import, the
  user makes a new draft version of it in ER.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `INVALID_SPEC`, `FILE_NOT_FOUND`,
  `FILE_EXISTS`, `FOLDER_NOT_FOUND`, `INVALID_WORKSPACE`, `NOT_A_DATA_MODEL`, `NOT_ER_CONFIGURATION`,
  `NOT_SUPPORTED`, `ROOT_REQUIRED`, `ROOT_NOT_FOUND`, `NOT_FOUND`, `AMBIGUOUS`, `MAPPING_ERRORS`.

### Formulas: `formula compile` and `formula check`

ER stores each formula twice: the text (`ExpressionAsString`) and a tree of typed nodes
(`<Expression>`). Both must agree. `formula compile` turns text into the tree; the
compiler gives Microsoft's stored tree for 99.8% of the 4.2 million formulas in their
configurations ([docs/er-xml/formulas.md](https://github.com/paulnoakes/d365fo-er-cli/blob/main/docs/er-xml/formulas.md)).

- `d365fo-er formula compile "<text>" --model <m> [--root <record>]` types the paths
  under `model` from a data model. `--types <file.json>` adds other paths, written as ER
  writes them (`{ "Tables/CustTable": "list", "Tables/CustTable/AccountNum": "string" }`).
  `--target <type>` is the type of the field or element that the formula is bound to
  (adds the adapter ER puts on an `IF` or a method call). The result has `type` and
  `expression`, the `<Expression>` XML.
- It is for planning and checking: other commands use the compiler to write formulas.
  Never paste its output into a configuration file (rule 1).
- `d365fo-er formula check <file>` compiles every formula of an exported file with the
  types that its own trees give, and lists the formulas whose text and tree differ
  (`issues`: `holder`, `text`, `code`, `detail`). A difference often means that the text
  was changed without the tree, or that the tree is from an older ER version; ER rebuilds
  the tree when the formula is saved in the designer.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `FILE_NOT_FOUND`, `INVALID_XML`,
  `INVALID_TYPES`, `SYNTAX_ERROR`, `UNKNOWN_PATH`, `UNKNOWN_FUNCTION`, `WRONG_ARGUMENTS`,
  `TYPE_MISMATCH`, `CANNOT_COMPARE`, `NOT_SUPPORTED`, and the `--model` codes of `scaffold`.

### The configuration index: `index`, `search` and `show`

`info` reads one file. A file holds only its own components, so to see a format's data
model or the base of a derived format, you need other files. The index catalogues all
the ER exports in the folders that the user adds, and `show` resolves those references.

- `d365fo-er index status` says if there is an index and which folders it holds. If
  there is none, ask the user which folder holds their ER exports, then run
  `d365fo-er index add <folder>`. Do not guess a folder.
- After the user exports or changes configurations, run `d365fo-er index refresh`. It
  reads only new and changed files.
- `d365fo-er search <text>` finds configurations (newest version of each). Filter with
  `--kind DataModel|ModelMapping|Format`, `--country GB`, `--parent <id|name>`.
- `d365fo-er show <id|name>` gives `versions`, `parentChain`, `children` and
  `components`. In a component, `model`, `format` and `derivedFrom` are resolved to the
  configuration and file that hold them. `found` is `exact`, `otherVersion` (the index
  has other versions only: `versionsInIndex` lists them) or `missing` (not in the index).
  Say so when a reference is not `exact`.
- Microsoft's own configurations are in the "GER Configurations - All" package in the LCS
  shared asset library. If the user has downloaded and unzipped it, they can add that
  folder too. It is licensed Microsoft content: never commit it or copy it into a
  repository.
- Error codes: `INDEX_NOT_FOUND` (run `index add` first), `FOLDER_NOT_FOUND`,
  `FOLDER_NOT_IN_INDEX`, `NOT_FOUND`, `AMBIGUOUS` (`data.candidates` lists the matches;
  ask the user or use the GUID), `VERSION_NOT_FOUND`, `INVALID_ARGUMENT`.


### Searching inside configurations: `find`

`find` searches the content of the **newest version** of each configuration in the index.
Use it to find real examples before you plan a new model, mapping or format.

| Target | Searches | `--kind` filters |
|---|---|---|
| `field` | Data model fields. `Record/Field` searches both parts. | Field type: `String`, `Real`, `Record list`, `Enum`, `EnumValue`, ... |
| `element` | Format elements by name. Each result has its `path` from the format root. | `XMLElement`, `XMLAttribute`, `ExcelCell`, `ExcelRange`, `String`, `JSONProperty`, ... |
| `datasource` | Data sources by path or by what they use (table, class, enum, EDT). | `Table`, `Class`, `Object`, `Enum`, `ModelExpressionItem` (calculated field), `ModelGroupByFunction`, ... |
| `formula` | The text of bindings and calculated fields. Each result has its `target`. | `Format`, `Model`, `Validation` (bindings), or a data source kind |
| `function` | Without text: all formula functions, most used first. With a name: the configurations that call it, with the shortest example. | Component kind |

- `--in <id|name>` limits the search to one configuration. Without text, it lists all of
  that configuration's fields, elements or data sources.
- Bindings of `Enabled` to a fixed `true` or `false` are not indexed: they are 98% of all
  bindings and say nothing.
- A table, class or enum name from `find datasource` is an AOT name: check it with
  `d365fo` before you use it in a new configuration.
- `show` gives `content` counts for each component of the newest version, and `null`
  for older versions, whose content is not indexed.

## Not yet possible

The CLI is at an early stage. These are on the roadmap but **do not exist yet**:

- Change an existing configuration: add or remove fields, elements, data sources or
  bindings. (A **new** model mapping can have them: `scaffold mapping --spec`.)
- In a new model mapping: user input parameters, model enumerations, format data
  sources, joins, `'<Relations'` (reverse relations), validations, and import (to
  destination) mappings.
- Elements of new text, JSON, Excel and PDF formats. (A new Word format gets them from the model, with a template.)

For these, tell the user that the change must be made in the ER designer, and offer to
help plan it: which records, fields, elements, data sources and formulas it needs.
