---
name: er-reading
description: "Read, explain, review and check exported ER configurations with the d365fo-er CLI: info, decompile, validate, the configuration index (index, search, show) and find. Use when the user asks what an ER configuration contains, how a format or mapping is built, why it fails validation, where a field or data source is used, or which configuration depends on which."
applies_when: "User intent mentions reading, explaining, reviewing, comparing, validating or searching ER configurations, an ER export XML file, the ER configuration tree, versions, parents, derived formats, or finding examples in Microsoft ER configurations."
---

# Reading and checking ER configurations

> **Load the `d365fo-er` skill first** (setup, rules, command table). Never hand-edit
> ER XML: every change goes through a `d365fo-er` command.

## Reading a configuration with `info`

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

## Reading a whole configuration with `decompile`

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

## Checking a configuration with `validate`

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


## The configuration index: `index`, `search` and `show`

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


## Searching inside configurations: `find`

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
