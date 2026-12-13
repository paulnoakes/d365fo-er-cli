# Study set: six typical configurations

What six configurations from Microsoft's package look like, as examples of each kind.
Descriptions only; no XML is copied. See the [overview](README.md) for the rules.

## Payment model (data model)

- A root configuration: `ERSolution` has no `Base`. Its file holds one
  `ERDataModelVersion`.
- 58 configurations in the package sit under it, BACS (UK) and the ISO 20022 formats
  among them.
- Record types are `ERDataContainerDescriptor`s; the root record is marked
  `IsRoot="1"`. Formats reach it as the `model` data source
  (`ERModelDataSourceHandler` with the model GUID and revision).

## ISO20022 Credit transfer and ISO20022 Credit Transfer (BE) (XML format, derived)

- The BE configuration sits under ISO20022 Credit transfer, which sits under Payment
  model: `PublicVersionNumber` `43.56.26` is Payment model 43 → ISO 20022 56 → BE 26.
- The BE file holds three components: a model mapping, a format and a format mapping.
  **Each one is derived** (has its own component `Base`), and each holds its full content
  plus a `Delta`.
- The format: a ZIP folder → an XML file component (`Encoding="utf-8"`) → the
  `pain.001.001.03` element tree. The namespace and schema location are fixed
  `ERTextFormatXMLAttribute` values. Leaf values are strings with `MaximalLength` (for
  example 35 for a message ID), dates with a `DateFormat`, and named transformations.
- The format mapping binds about every element by GUID; many bindings use calculated
  fields such as `$PaymentByDebtor` and functions such as `LEFT`, `MID`, `REPLACE`.

## BACS (UK) (text format, not derived)

- Sits under Payment model (`ERSolution Base`) but its components have no `Base`: it is
  a new format, not a derived one.
- One format makes a ZIP with two files:
  - the payment file: text, `Encoding="windows-1252"`, an outer
    `ERTextFormatSequence` with `DelimiterType="1"` (CR LF per record), and a record
    sequence of fixed-width `ERTextFormatString`s (`MinimalLength` = `MaximalLength`:
    8 for sort code and account, 18 for names, 11 for amount);
  - a control report: an Excel file component with its template inside, ranges with
    vertical replication, and cells bound to label formulas (`@"GER_LABEL:..."`).
- Data sources: `model`, an application enum (`NoYes`), a group-by (`PaymentByCurrency`)
  and calculated fields. 77 bindings in all.
- `ERSolution/Labels` holds the label translations for 54 languages.

## Free text invoice (Excel) and Free text invoice (Word) (template formats)

- The Word format is an `ERTextFormatExcelFileComponent` whose template has a `.docx`
  file name. Sheets, ranges and cells are the same elements as for Excel; a range or
  cell names a named part of the template in `ExcelRange`.
- The template is inside the file as base64 (about 336 KB of base64 for the Word
  invoice template), in an `ERTextFormatExcelTemplate` at the end of the file component.
- The derived Word format's delta changes the template (`parmFilename`,
  `parmAttachmentGuid`) and the date and number formats
  (`{GUID}.FormattingParameters`).
- `ERFormattingParameters` on the file component sets the date, date-time, number and
  time formats and the language and culture preference.

## Customer invoice model mapping (model mapping)

- One configuration holds two `ERModelMapping`s: "Customer Invoice" (model root
  `InvoiceCustomer`) and "Project Invoice" (`InvoiceProject`), both for the Invoice model
  version 31.
- About 440 data sources in one mapping. They are a flat list; `ParentPath` nests them,
  for example under `CustInvoiceJour/<Relations/CustInvoiceTrans`.
- Most data sources are calculated fields (`ERModelExpressionItem`, 103 in the project
  mapping), then application enums, model enums, tables (`AskForQuery="1"` on the main
  journal table), group-bys, and a few classes and objects.
- The model is filled with `ERDataContainerPathBinding Path="..."` bindings, one per
  model field used.
