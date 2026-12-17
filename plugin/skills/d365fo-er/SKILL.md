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
| `d365fo-er modify <file> --spec <changes.json> [--language <id>] [--description <text>] [--version <n>] [--dry-run on\|off] [--out <file\|folder>]` | Change an existing data model configuration from a JSON spec of changes and write it as the next version (same GUIDs, version n+1 or `--version`, completed); the input file is not changed. See **er-scaffolding**, "Changing a data model". |
| `d365fo-er formula compile <text> [--model <file\|id\|name>] [--root <record>] [--types <file.json>] [--target <type>] \| check <file> [--max-issues <n>]` | Compile a formula into the expression tree that ER stores next to its text (compile), or find the formulas in a configuration whose text and stored tree do not agree (check). |
| `d365fo-er index add <folder> \| refresh \| status \| remove <folder>` | Keep the configuration index: a catalogue of the ER exports in the folders you add. |
| `d365fo-er search [text] [--kind <kind>] [--country <code>] [--parent <id\|name>] [--limit <n>]` | Find configurations in the index by name, description, ID, kind, country or parent. |
| `d365fo-er show <id\|name> [--version <n>]` | Show one configuration from the index: versions, parent chain, children, and components with their data model and base resolved. |
| `d365fo-er find <field\|element\|datasource\|formula\|function> [text] [--kind <kind>] [--in <id\|name>] [--limit <n>]` | Search inside the newest version of each indexed configuration: model fields, format elements, data sources, formulas, and formula functions with examples. |
| `d365fo-er doctor` | Check the setup: this CLI, d365fo-cli (installed, its version, and `d365fo doctor`), and the configuration index. |
| `d365fo-er version` | Show the CLI version. |
| `d365fo-er help` | Show this list of commands. |
<!-- commands:end -->

## Topic skills

Load the topic skill for the task before you work on it. Each one has the details,
options, file shapes and error codes of its commands.

| Task | Topic skill |
|---|---|
| Read, explain, review or validate a configuration; the index, `search`, `show`, `find` | **er-reading** |
| Create a data model, model mapping, XML/text/JSON format, or derive a configuration (`scaffold`); change a data model (`modify`) | **er-scaffolding** |
| Word formats: generate one, its .docx template, sample values, fonts, print management, `template` | **er-word-formats** |
| Write, debug or check a formula (`formula compile`, `formula check`), labels in formulas | **er-formulas** |
| Replace a deep or derived hierarchy with new, smaller configurations (`scaffold flatten`) | **er-flatten** |

A task can need more than one, for example a new Word format (er-scaffolding for the
model and mapping, er-word-formats for the format). If a topic skill is not loaded in
this session, the same text is in the plugin's `skills/<topic>/SKILL.md`.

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
