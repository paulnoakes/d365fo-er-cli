# d365fo-er-cli

> An AI-ready command-line toolkit for **Electronic Reporting (ER)** in Dynamics 365 Finance & Supply Chain Management.

**Status: early days, built in public.** The CLI reads, searches and checks exported ER
configurations, and writes new ones to import: data models, model mappings, XML and Word
formats, and derived configurations. It is built one small, working step at a time, and
the commit history is meant to be readable as a learning log.

## Why

ER configurations (data models, model mappings and formats) are built in the ER designer
and exported as dense XML full of GUIDs and version references. That XML is hard for
people to review and hard for AI agents to read or edit safely.

`d365fo-er-cli` makes ER configurations:

- **Readable:** decompile an exported configuration into a clear tree of models, mappings, formats, bindings and formulas.
- **Searchable:** find where a field is bound, or every formula that touches a data source.
- **Checkable:** validate references, versions, bindings and formulas *before* you import into an environment.
- **Writable:** generate new configurations from short JSON specs, so nobody hand-edits ER XML.
- **Agent-friendly:** every command returns a stable JSON envelope, so tools such as GitHub Copilot, Claude Code and Copilot Studio (via MCP) can drive it.

It is a sister project of [d365fo-cli](https://github.com/dynamics365ninja/d365fo-cli),
which does the same job for X++ and AOT metadata, and it follows the same project shape.

## How it works

```mermaid
flowchart LR
    subgraph CREATE["Create a configuration"]
        direction LR
        SPEC["JSON specs<br/>model, mapping"] --> WRITE["d365fo-er scaffold<br/>model, mapping,<br/>format, derive,<br/>flatten"]
        WRITE --> NEW["Configuration XML<br/>+ .docx template"]
        NEW --> VAL["d365fo-er validate"]
    end

    AOT[("d365fo-cli<br/>AOT index:<br/>tables, classes,<br/>enums, EDTs")]

    subgraph STUDY["Study and check existing ones"]
        direction LR
        EXP["ER exports<br/>yours and Microsoft's"] --> IDX[("d365fo-er index")]
        IDX --> READ["d365fo-er<br/>search, show, find,<br/>info, decompile,<br/>validate"]
        READ --> JSON["JSON envelope<br/>for people and agents"]
    end

    VAL --> ER["D365 FSCM<br/>ER import, then<br/>Print management"]
    AOT -. "types of fields<br/>and methods" .-> WRITE
    AOT -. "AOT names" .-> READ
    IDX -. "references to<br/>models and bases" .-> VAL
```

"Create a configuration" makes a new configuration to import. "Study and check
existing ones" works on configurations that already exist, such as your exports and
Microsoft's published configurations.

- **Index.** `index add` reads a folder of ER exports once. Then `search`, `show` and
  `find` work across files: a format's data model and base are resolved to the file that
  holds them.
- **Read.** `info` and `decompile` show one file; `find` looks for examples (a field, a
  format element, a data source, a formula function) in all indexed configurations.
- **Check.** `validate` checks references, versions, bindings, formulas and AOT names
  before import.
- **Write.** `scaffold` turns a JSON spec into a configuration file (version 1, completed).
  For a model mapping it asks `d365fo` for the type of each table field and method, and
  compiles each formula to the typed tree that ER stores. An error stops the write and
  says where it is.
- **d365fo-cli.** ER data sources refer to AOT objects, and d365fo-cli already keeps an
  index of them. So `d365fo-er` asks `d365fo` and keeps no second AOT index.

For the full flow, from two JSON specs to a Word sales order confirmation in Print
management, see [EXAMPLE.md](EXAMPLE.md).

## Install

You need:

1. [d365fo-cli](https://github.com/dynamics365ninja/d365fo-cli), installed and indexed
   (`d365fo doctor` reports no errors). See its setup guide.
2. The [.NET 10 SDK](https://dotnet.microsoft.com/download).

Then install `d365fo-er` as a .NET tool from [NuGet](https://www.nuget.org/packages/d365fo-er-cli):

```sh
dotnet tool install --global d365fo-er-cli
d365fo-er doctor
```

To update it, run `dotnet tool update --global d365fo-er-cli`.

`d365fo-er doctor` checks the CLI, d365fo-cli and the configuration index. It reports
`"healthy": true` when the setup is complete. Each failed check has a `fix` that says
what to do.

### Install from source

To use a build that is not released yet, build and install it from a clone of this repository:

```sh
dotnet pack src/D365FO.Er.Cli --configuration Release --output artifacts
dotnet tool install --global d365fo-er-cli --add-source artifacts
```

To get a newer build, run `dotnet tool update --global d365fo-er-cli --add-source artifacts`.

## Commands

| Command | What it does |
|---|---|
| `d365fo-er info <file>` | Read one exported ER configuration (the XML file from the ER workspace) and report its name, kind, version, status, parent configuration and components. |
| `d365fo-er decompile <file> [--component <kind\|name>] [--path <path>] [--depth <n>] [--max-nodes <n>] [--language <id>]` | Show one exported ER configuration as a readable tree: data model records and fields with label texts, data sources, format elements with their properties and bindings (values, file names, enabled conditions, validation rules), model mapping bindings, import destinations, and the delta of a derived component. |
| `d365fo-er template <file> [--out <folder>] [--placeholders on\|off] [--set <template file>]` | Write the template files (.docx, .xlsx) of a format configuration to disk, named after the configuration, to edit in Word or Excel. Existing files are not overwritten. `--placeholders on` fills bound Word controls with sample values; `--set` puts a template back in the format file. |
| `d365fo-er validate <file> [--aot on\|off] [--max-issues <n>]` | Check one exported ER configuration before import: references to other configurations and their versions (in the index), model mapping bindings against the data model, format mapping bindings against the format, data source parents, the data source names that formulas use, and the AOT names (tables, classes, enums, EDTs) in data sources, through `d365fo`. Reports errors, warnings and notes. |
| `d365fo-er scaffold model\|mapping\|format\|derive\|flatten --name <name> --provider <provider> ...` | Write a new configuration file (version 1, completed) to import into ER: a data model from a JSON spec, a model mapping (with data sources and bindings from a JSON spec, typed through d365fo-cli) or a format for a data model (an XML format gets one element for each model field, a Word format one content control for each field in a generated .docx template, bound to it), or a configuration derived from another one, with each component derived. `flatten` copies a model, a model mapping and its formats into new configurations that are not derived and keep only what the formats use; it can also remove fonts embedded in Word templates. See the skill for all options. |
| `d365fo-er modify <file> --spec <changes.json> [--version <n>] [--dry-run on\|off] ...` | Change an existing data model configuration: add or remove records, fields, enums and enum values, and set labels, from a JSON spec of changes. The result is checked as `validate` does and written as the next version (same GUIDs, version n+1 or `--version`, completed); the input file is not changed. With an index, it lists the mappings and formats that use what was removed. Mappings and formats come next. |
| `d365fo-er formula compile <text> \| check <file>` | Compile a formula into the typed expression tree that ER stores next to its text, or list the formulas in a file whose text and tree do not agree. The compiler gives Microsoft's stored tree for 99.8% of the 4.2 million formulas in their configurations. |
| `d365fo-er index add <folder>` | Add a folder of ER exports (searched recursively) to the configuration index. `index refresh` reads new and changed files again, `index status` lists the folders and counts, `index remove <folder>` drops a folder. |
| `d365fo-er search [text] [--kind <kind>] [--country <code>] [--parent <id\|name>] [--limit <n>]` | Find configurations in the index by name, description, ID, kind, country or parent. |
| `d365fo-er show <id\|name> [--version <n>]` | Show one configuration: its versions in the index, its parent chain, the configurations derived from it, and its components, with each data model, format and base resolved to the configuration and file that holds it. |
| `d365fo-er find <field\|element\|datasource\|formula\|function> [text] [--kind <kind>] [--in <id\|name>] [--limit <n>]` | Search inside the newest version of each indexed configuration: model fields, format elements (with their path), data sources (by table, class or enum), formulas, and formula functions with the shortest example. |
| `d365fo-er doctor` | Check the setup: this CLI, d365fo-cli (installed, its version, and `d365fo doctor`), and the configuration index. |
| `d365fo-er version` | Show the CLI version. |
| `d365fo-er help` | Show the commands. |

### Output

Every command prints one JSON envelope: `{ "ok": true, "command": "...", "data": { ... } }`
on success, or `{ "ok": false, "command": "...", "error": { "code": "...", "message": "..." } }`
on failure. The exit code is 0 on success and 1 on failure.

```sh
d365fo-er info "BACS (UK).xml"
```

```json
{
  "ok": true,
  "command": "info",
  "data": {
    "configuration": { "name": "BACS (UK)", "kind": "Format", "version": 12, "publicVersion": "43.12", "status": "Completed", "parent": { "id": "{...}", "version": 43 } },
    "components": [
      { "kind": "Format", "name": "UK BACS", "version": 2, "fileTypes": ["Text", "Excel"], "hasDelta": false },
      { "kind": "FormatMapping", "name": "UK BACS", "version": 9, "format": { "id": "{...}", "version": 2 } }
    ]
  }
}
```

(Shortened.)

### The configuration index

A file holds only its own components. To see what a format is built on, index your
exports once, then use `show`:

```sh
d365fo-er index add "C:\ER exports"
d365fo-er show "ISO20022 Credit Transfer (BE)"
```

In the result, `parentChain` lists the configurations above it (here "ISO20022 Credit
transfer" v61, then "Payment model" v43). In each component, `model`, `format` and
`derivedFrom` give the configuration and file that hold the reference, and `found` says
if that exact version is in the index (`exact`, `otherVersion` or `missing`).

To find examples inside the configurations:

```sh
d365fo-er find element EndToEndId            # XML elements named EndToEndId, with their paths
d365fo-er find datasource CustInvoiceJour --kind Table
d365fo-er find function DATEFORMAT           # configurations that call DATEFORMAT, with an example
d365fo-er find formula NUMBERFORMAT --in "BACS (UK)"
```

The index is a SQLite file in `%LOCALAPPDATA%\d365fo-er-cli`; set `D365FO_ER_INDEX` to
put it somewhere else. Indexing all 2,698 files of Microsoft's "GER Configurations - All"
package takes about 30 seconds and makes an index of about 120 MB. A refresh with no
changes takes less than a second.

### The output folder

`scaffold` writes new configuration files to an output folder. Give each workspace (for
example each customer's repository) a `.d365fo-er.json` file in its root:

```json
{ "output": "er" }
```

The CLI finds the file in the current folder or the nearest parent folder; a relative
path is relative to the file's folder. `D365FO_ER_OUT` wins over the file for one shell,
and `--out` wins over both for one command. With none of them, the output folder is the
current folder. `d365fo-er doctor` shows the folder and where it comes from in its
`output` check.

## Use with Claude Code

This repository is also a Claude Code plugin. The plugin adds the `d365fo-er` skill,
which tells Claude when to use the CLI, which commands to run and which rules apply
(for example: never hand-edit ER XML).

```
/plugin install d365fo-er --marketplace paulnoakes/d365fo-er-cli
```

On older versions of Claude Code, add the marketplace first:

```
/plugin marketplace add paulnoakes/d365fo-er-cli
/plugin install d365fo-er@d365fo-er-cli
```

The plugin contains the skill only. Install the CLI as shown above, so that `d365fo-er`
is on your PATH. Claude runs it through its shell tool and reads the JSON output.
Install the d365fo-cli skills as well: the `d365fo-er` skill hands AOT questions (tables,
classes, enums, X++) to the `d365fo-cli` skill.

The plugin is in [`plugin/`](plugin). The entry skill,
[`plugin/skills/d365fo-er/SKILL.md`](plugin/skills/d365fo-er/SKILL.md), has the setup,
the rules and the command table, and routes to five topic skills in `plugin/skills/`
(`er-reading`, `er-scaffolding`, `er-word-formats`, `er-formulas`, `er-flatten`). Tests
fail if the command table and `d365fo-er help` disagree, or if a topic skill is missing
from the routing table, so add each new command and topic to both.

## Knowledge base

[`docs/er-xml/`](docs/er-xml/README.md) describes how ER configuration XML works: the
file, components, data models, formats, bindings and formulas, derivation, and the enum
codes. It is written in our own words from a study of Microsoft's published
configurations and the ER engine (its enums and formula node types). It ships with the
repository, so you do not need to download anything to read it.

## Roadmap

1. Project skeleton and a `version` command. **Done.**
2. Tests and CI. **Done.**
3. Read one exported ER configuration and report its name, type and version (`info`). **Done.**
4. A `doctor` command that checks the setup, including that `d365fo` is installed and its
   index is healthy. **Done.**
5. A configuration index. **Done:** configurations, versions, parents and components,
   with `search` and `show` (5a); model fields, format elements, data sources, formulas
   and functions, with `find` (5b). The folder can hold your own exports and, if you want
   them, Microsoft's configurations from the LCS shared asset library ("GER
   Configurations - All"). Each developer downloads that package from LCS; it is licensed
   Microsoft content, so it is not shipped here.
6. Decompile and validate. **Done:** `decompile` (6a) and `validate`, with AOT names
   checked through `d365fo` (6b).
7. Scaffold new and derived configurations. **Done:** `scaffold model`, `scaffold
   mapping`, `scaffold format` (XML), `scaffold derive` and `scaffold flatten`.
8. Formulas, mappings and Word formats, to generate whole configurations. **Done:** a formula compiler (`formula compile`, `formula check`; 8a, done), data
   sources and bindings in `scaffold mapping --spec` (8b, done), and Word formats with a
   generated template, `scaffold format --type word` (8c, done). A whole configuration
   ([EXAMPLE.md](EXAMPLE.md)) is generated, imported and printed through Print
   management.
9. Topic skills for agents, then an MCP adapter. **Done:** the `d365fo-er` skill is the
   entry point (setup, rules, commands) and routes to five topic skills: `er-reading`,
   `er-scaffolding`, `er-word-formats`, `er-formulas` and `er-flatten`.
10. Change existing configurations: `modify` with a spec of changes, for a model, a
    mapping or a format, written as the next version. Design:
    [docs/design/modify.md](docs/design/modify.md). **Phase 1 done:** data models.
    Next: mappings, then formats.
11. More mapping data sources (user input parameters, joins, validations, import
    mappings) and format elements for new Excel, text, JSON and PDF formats.
12. Formula compiler: group the formulas that still compile differently from what ER
    stores, and fix them by cause.
13. Test output: fill a model with generated data or a data file, evaluate a format's
    bindings, and write the output file (Word first), to check a layout without D365.

## Releases

Each release is a version tag (`v0.2.0`). A workflow tests it, pushes the package to
NuGet and makes a [GitHub release](https://github.com/paulnoakes/d365fo-er-cli/releases).
See [docs/RELEASING.md](docs/RELEASING.md).

## Contributing

Ideas, issues and sample (non-confidential) ER exports are welcome. Please don't upload
configurations that contain customer data or licensed Microsoft content you aren't
allowed to share.

Each pull request that changes what users see adds a line under **Unreleased** in
[CHANGELOG.md](CHANGELOG.md): a new command or option (Added), a change in behaviour
(Changed), or a fix (Fixed).

## License

[MIT](LICENSE)

## Disclaimer

This is an independent community project. It is not affiliated with or endorsed by
Microsoft. Dynamics 365 is a trademark of Microsoft Corporation.
