---
name: er-flatten
description: "Simplify a deep or derived ER configuration hierarchy with d365fo-er scaffold flatten: copy a data model, one model mapping and its formats into new configurations that keep only what the formats use, with labels and without embedded fonts. Use when an ER format is derived several levels deep, is slow at the first run, carries a large model or a mapping file with many mappings, or must stop following Microsoft updates."
applies_when: "User intent mentions flattening, simplifying or rebasing an ER hierarchy, a derived ER format or model, removing unused model fields or mappings, an ER format that is slow the first time, a large ER configuration file, or new configurations under another provider."
---

# Flattening an ER hierarchy: `scaffold flatten`

> **Load the `d365fo-er` skill first** (setup, rules, command table). Never hand-edit
> ER XML: every change goes through a `d365fo-er` command.

The common `scaffold` options (provider, output folder, status) are in
**er-scaffolding**; templates and fonts in **er-word-formats**.

## Before you start

- Ask the user for the provider (name and Internet address, exactly as ER shows them)
  and the names of the new configurations.
- Add the folders of all source files **and their parents** (for example Microsoft's
  package) to the index, so that labels can be found.
- Tell the user the cost: the new configurations no longer follow Microsoft's updates
  of the base model and formats.

## How it works

**Flatten** replaces a deep hierarchy (a format derived from a format derived from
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
  as they are. See "Sample values in Word templates" in **er-word-formats**.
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
