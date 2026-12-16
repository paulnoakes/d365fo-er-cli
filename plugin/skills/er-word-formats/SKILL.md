---
name: er-word-formats
description: "Word formats in Electronic Reporting with the d365fo-er CLI: generating a Word format and its .docx template (scaffold format --type word), content controls and the custom XML part, the footer, print management (business document type tag), embedded fonts, sample values in templates, and exporting or replacing a template (template, --set). Use when the user works on an ER Word document layout or template."
applies_when: "User intent mentions an ER Word format, a .docx or Word template in ER, content controls, a template that shows placeholders or sample values, embedded fonts, a large or slow Word format, the page footer of an ER document, print management for an ER format, or editing an ER template in Word."
---

# Word formats and templates

> **Load the `d365fo-er` skill first** (setup, rules, command table). Never hand-edit
> ER XML: every change goes through a `d365fo-er` command.

The common `scaffold` options (provider, output folder, status) are in
**er-scaffolding**.

## A new Word format: `scaffold format --type word`

A Word format gets a generated .docx template, stored in the format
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

## Getting and replacing a template: `template`

- `d365fo-er template <file> [--out <folder>]` writes the template of the newest
  format version to disk, named after the configuration (for example
  `Sales invoice (Word).docx`). More than one template: each name also has the
  template's own file name. An existing file is not overwritten (`FILE_EXISTS`).
- `--placeholders on` puts sample values in the saved copy (see below);
  `placeholdersNotFilled` lists the controls left as they are.
- `d365fo-er template <file> --set <template file>` puts a template back in place of
  the format's template (all versions in the file) and saves the file. It keeps all
  IDs and the version, so import the file only if that version is not in ER yet;
  otherwise replace the template in the ER designer (Attachments). Run `validate` after.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `FILE_NOT_FOUND`, `NOT_XML`,
  `NOT_A_FORMAT`, `NO_TEMPLATE`, `FILE_EXISTS`, `INVALID_TEMPLATE`, `NOT_SUPPORTED`.

## Embedded fonts

- Fonts that Word embeds ("Embed fonts in the file") can make a format many MB, which
  ER loads at the first run. `scaffold format --type word` and `scaffold flatten`
  remove them by default; `--embedded-fonts keep` (or `"removeEmbeddedFonts": false` in
  a flatten spec) keeps them.
- Check that the fonts are installed where the documents are converted to PDF;
  otherwise Word uses other fonts.

## Sample values in Word templates

Sample values are optional: a help for editing the layout in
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
