# Changelog

All notable changes to `d365fo-er-cli` (the `d365fo-er` tool and its Claude plugin) are
in this file. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and the project uses [semantic versioning](https://semver.org/).

Each pull request that changes what users see adds a line under **Unreleased**. A
release moves those lines under its version ([docs/RELEASING.md](docs/RELEASING.md)).

## [Unreleased]

### Added

- `modify <file> --spec <changes.json>`: changes an existing data model configuration
  and writes it as the next version (same GUIDs, version n+1, completed). It adds
  records, fields, enums and enum values, sets labels (one language, several, or an
  application label) and removes fields, records, enums and values. It checks the result
  as `validate` does and writes nothing if that finds a new error. `--dry-run on` writes
  nothing. With the index, it refuses a version that is not the newest and lists the
  mappings and formats whose bindings use what was removed. Derived models, mappings and
  formats are not supported yet (docs/design/modify.md).
  `--version <n>` sets a higher version number. Use it when ER already has version n+1:
  completing version n in ER makes draft n+1, and ER does not overwrite a version.

## [0.3.0] - 2026-12-16

### Added

- `scaffold flatten --spec <file.json>`: copies a data model, one of its model mappings
  and the formats that use them into new configurations that are not derived. The model
  keeps only the records, fields and enums that the formats use; the mapping keeps only
  the bindings and data sources that they need. Options: label languages
  (`labels.languages`), no model captions (`labels.model: false`), embedded fonts and
  sample values.
- `template <file>`: writes the template files (.docx, .xlsx) of a format to disk.
  `--placeholders on` puts sample values in Word content controls; `--set <file>` puts
  an edited template back in the format file.
- Model specs: a `label` can be an application label (`@SYS123`, `@Module:LabelId`).
  It stays a reference, and no ER label is written for it.
- `scaffold format --type word`: `--placeholders on|off` (default `on`) and
  `--embedded-fonts remove|keep` (default `remove`).
- The skill is now an entry skill (`d365fo-er`) and five topic skills: `er-reading`,
  `er-scaffolding`, `er-word-formats`, `er-formulas` and `er-flatten`.

### Changed

- Word templates that the CLI writes have no embedded fonts, unless you keep them.
- Content controls of a generated Word template show sample values (`[Label]`,
  `1,234.56`, `2026-12-31`) in Word. ER replaces them at run time.

### Fixed

- Sample values go only into controls that ER always writes: a cell with a value
  binding and no Enabled condition. Before, a sample value could be printed.
- Formula compiler: the arguments of `FORMAT` are strings, so an `IF` inside `FORMAT`
  gets a `StringAdapter`, as ER stores it. 28 more of Microsoft's formulas now compile
  as stored.

## [0.2.0] - 2026-12-15

The first release on NuGet.

### Added

- Read configurations: `info`, `decompile`, `validate` (with AOT names checked through
  d365fo-cli) and `doctor`.
- The configuration index: `index`, `search`, `show` and `find`.
- Write configurations: `scaffold model`, `mapping` (data sources and bindings from a
  JSON spec), `format` (XML, text, JSON and Word, with a generated template),
  `derive`, and an output folder (`.d365fo-er.json`, `D365FO_ER_OUT`).
- `--document-type`: a print management tag, so that Print management lists the format.
- A formula compiler: `formula compile` and `formula check`.
- The Claude Code plugin with the `d365fo-er` skill, and EXAMPLE.md (a Word sales order
  confirmation from two JSON specs to Print management).

### Fixed

- Word content controls allow carriage returns, so multi-line values such as addresses
  keep their lines.

[Unreleased]: https://github.com/paulnoakes/d365fo-er-cli/compare/v0.3.0...HEAD
[0.3.0]: https://github.com/paulnoakes/d365fo-er-cli/compare/v0.2.0...v0.3.0
[0.2.0]: https://github.com/paulnoakes/d365fo-er-cli/releases/tag/v0.2.0
