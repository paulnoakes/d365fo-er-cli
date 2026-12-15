# ER configuration XML: what we know

This is the knowledge base for the XML that the ER designer exports. It is written
in our own words from a study of Microsoft's published configurations (the
"GER Configurations - All" package from the LCS shared asset library), plus the enum
values in the ER engine of a D365 F&SCM development box. **No Microsoft configuration
XML is stored in this repository.** Snippets here are cut down to show only the shape.

Each finding has a confidence mark:

- **Confirmed:** checked across the whole package with a script
  ([`scripts/er_inventory.py`](../../scripts/er_inventory.py),
  [`scripts/er_delta.py`](../../scripts/er_delta.py)), or read from the ER engine.
- **Likely:** seen in several files, not checked across all of them.
- **Guess:** inferred, needs proof.

Pages:

- This page: the file, components, data models, formats, bindings and formulas, data
  sources, derivation.
- [Study set](study-set.md): what six typical configurations look like.
- [Enums](enums.md): the codes that appear in the XML and what they mean.
- [Formula trees](formulas.md): how a formula's text becomes its stored tree of typed
  nodes: slots, paths, adapters, operators and functions.

## The package we studied

| Fact | Value |
|---|---|
| Files | 2,698 XML files, 3.6 GB, all parse without errors |
| File name | `<Configuration name> <solution GUID>,<version>.xml` (some have no `,<version>`) |
| Distinct configurations (solutions) | 1,397, all with vendor Microsoft |
| Versions per configuration | 1 to 12; 917 configurations have only 1 version in the package |
| Configurations by top component | 1,137 formats, 210 model mappings, 46 data models, 4 tax contexts |
| Configurations under another one in the tree | 1,302 of 1,397. Depth up to 4. Every parent is in the package |
| Most-used parents | LTM Tax Report (88), Customer invoice model (87), Payment model (58) |

## One file = one configuration version (confirmed)

```xml
<ERSolutionVersion Number="26" PublicVersionNumber="43.56.26" VersionStatus="1" DateTime="..." Description="...">
  <Prerequisites>...</Prerequisites>          <!-- optional: product versions / KBs -->
  <Solution>
    <ERSolution ID.="{solution GUID}" Name="..." Base="{parent solution GUID},56"
                CountryRegionCodes="BE" Description="...">
      <Labels>...</Labels>                     <!-- optional: label translations -->
      <Tags>...</Tags>                         <!-- optional: functional area tags -->
      <Vendor><ERVendor Name="Microsoft" Url="..." /></Vendor>
      <Contents.>
        <Ref. ID.="{component GUID}" />        <!-- the components of this configuration -->
      </Contents.>
    </ERSolution>
  </Solution>
  <Updates>...</Updates>                       <!-- optional: KB articles -->
  <Contents.>
    <!-- one ...Version element per component, see below -->
  </Contents.>
</ERSolutionVersion>
```

- `Number` is this configuration's own version.
- `PublicVersionNumber` is the version shown in the ER workspace: the version numbers of
  the parent chain, joined by dots and ending with this one. **Confirmed** in 2,687 of
  2,698 files; the 11 exceptions are old one-off numbers such as `1.1`.
- `VersionStatus`: 0 Draft, 1 Completed, 2 Shared, 3 Discontinued. **Confirmed** from
  the engine. The package has only 1 (2,313 files) and 2 (385 files).
- `Base="{GUID},N"` on `ERSolution` names the **parent configuration** in the
  configuration tree and the parent version. A format's parent is usually its data
  model configuration. This alone does **not** mean that the components are derived
  (see "Derivation" below).
- **Every component in a file belongs to that file's configuration** (6,396 of 6,397).
  A file does not carry its parent's components. To read a format with its model, you
  need the parent configuration's file too. **Confirmed.**

### Labels (confirmed)

`ERSolution/Labels` holds `ERLabel LabelId="..." LabelValue="..." LanguageId="..."`,
one per label and language. Formulas use them as `@"GER_LABEL:LabelId"`, stored as an
`ERExpressionStringLabel` node.

- A derived configuration uses the labels of its parents: a derived data model has the
  fields of its base, and their labels are in the base's file, not in its own. 18,027
  field labels in the package can only be resolved from a parent file. **Confirmed.**
- 229 field labels in 11 base models are in no file of the package (for example
  `NoteType` in "Invoice model"). **Confirmed.**

### Naming conventions in the serialiser (confirmed)

- An attribute ending in `.` is an identity: `ID.` is an object's own GUID.
- `Ref.` is a reference to an object by GUID.
- `Contents.` holds an object's child objects.
- A reference to a specific version is written `{GUID},N`.
- GUIDs appear in upper case and in lower case. Compare them case-insensitively.
- Property names in deltas (`parmValue`, `ParmValue`) also vary in case.

## Components (confirmed)

The root `Contents.` holds one `…Version` element for each component:

| Component version element | Inner element | Files | What it is |
|---|---|---|---|
| `ERDataModelVersion` | `ERDataModel` | 513 | Data model |
| `ERModelMappingVersion` | `ERModelMapping` | 802 | Model mapping (data sources → model, or model → tables for import) |
| `ERFormatVersion` | `ERTextFormat` | 1,814 | Format (layout) |
| `ERFormatMappingVersion` | `ERFormatMapping` | 1,818 | Format mapping (bindings from data sources to format elements) |
| `TaxDocumentContextVersion`, `TaxDefinitionContextVersion` | | 23 | Tax engine contexts; out of scope for now |

- A format configuration has a format and a format mapping. A model mapping
  configuration can hold several `ERModelMapping`s (one per model root, for example
  "Customer Invoice" and "Project Invoice").
- Each component version has its own `ID.="{component GUID},N"` and `Number`,
  separate from the configuration's version number.
- `ERModelMapping`: `Model="{model GUID}"`, `ModelVersion="{model GUID},N"`,
  `ModelName`, `DataContainerDescriptor="<model root name>"`, and `Direction`
  (absent = to model, `1` = to destination, used for import).
- `ERFormatMapping`: `Format="{format GUID}"`, `FormatVersion="{format GUID},N"`.
- `Prerequisites` can list an "Implementations" group with the data model that a model
  mapping implements (`ERPrerequisiteComponent IsImplementation="1" Type="4"`). Only 264
  of 802 model mapping files have it, so it is optional. **Confirmed.**
- `ERTextFormat` `Type` is an optional hint about the output: `…AttributeXML` (608),
  `…Excel` (430), `…Text` (153), `…JSON` (49), `…PDF` (19), `…Word` (1). 556 formats
  have no `Type`. `DataImportSupport="1"` (175) marks a format used to import files.

## Data models (confirmed)

A model is a set of `ERDataContainerDescriptor` records (one per record type), each with
`ERDataContainerDescriptorItem` fields. A record that mappings and formats can start from
has `IsRoot="1"`. A descriptor's `ID.` is always its `Name` (3,521 of 3,521 in 120 models).

- A model data source (`ERModelDataSourceHandler DataContainerDescriptorName`) names a
  root record in 1,487 of 1,652 cases. The other 165 name a record that is not marked as
  a root but that no other record uses, for example `CustomerCreditTransferInitiation`
  in Payment model, which the ISO 20022 formats use. So any record can be a starting
  point. **Confirmed.**
An enumeration is a descriptor with `IsEnum="1"`. Record, record list and enum fields
name their type in `TypeDescriptor`.

Field `Type` codes (engine enum `LFDataItemType`):

| `Type` | Meaning | Count in package |
|---|---|---|
| 1 | Boolean | 9,254 |
| 2 | Guid | 334 |
| 3 | Int64 | 1,602 |
| 4 | Integer | 3,707 |
| 5 | Real | 28,596 |
| 6 | String | 89,951 |
| 7 | Date | 8,727 |
| 8 | Time | 91 |
| 9 | Enumeration (`TypeDescriptor` = enum) | 38,634 |
| 10 | Record (`TypeDescriptor` = record type) | 20,766 |
| 11 | Record list (`TypeDescriptor` = record type) | 15,675 |
| 13 | Container (binary) | 546 |
| 14 | DateTime | 934 |

(0 is Void. 12 is not used.)

## Formats (confirmed)

Every format, whatever it produces, is an `ERTextFormat`. The output comes from the
elements inside it:

| Output | Elements | Files |
|---|---|---|
| XML | `ERTextFormatXMLElement`, `ERTextFormatXMLAttribute`, `ERTextFormatXMLSequence` | 961 |
| Excel (`.xlsx`) and Word (`.docx`) | `ERTextFormatExcelFileComponent`, `…ExcelSheet`, `…ExcelRange`, `…ExcelCell` | 718 |
| Text (fixed or delimited) | `ERTextFormatSequence`, `ERTextFormatString` | 341 |
| JSON | `ERTextFormatJSONObject`, `…JSONProperty`, `…JSONArray` | 61 |
| PDF (fillable form) | `ERTextFormatPDFFileComponent`, `…FieldComponent`, `…PDFTemplate` | 18 |

- The tree starts under `Root`. A `ERTextFormatFolderComponent` makes a ZIP. Inside it,
  each `ERTextFormatFileComponent` (text/XML/JSON) or `ERTextFormatExcelFileComponent`
  (Excel/Word) makes one file. One format can make several files of different types: BACS
  (UK) makes a text payment file and an Excel control report in one ZIP.
- 91 formats (mostly import formats) have no file component: their XML, JSON or text
  elements sit directly under `Root`. **Confirmed.**
- Almost every element under `Root` is an `ERTextFormat…` element. The one other kind is
  `ERExcelPictureComponent` (an image, for example a QR code, in an Excel or Word
  template; 16 elements in 8 files). **Confirmed** by a scan of the whole package.
- Every element has its own `ID.` GUID. Bindings point at elements by this GUID.
- `Multiplicity` on elements: 1 exactly one, 10 zero or one, 20 one or many, 200 zero or
  many. **Confirmed** from the engine.
- Leaf value elements: `ERTextFormatString` (`MinimalLength`, `MaximalLength`,
  `Alignment`, `AppendCharacter`, `Transformation`, or a fixed `Value`),
  `ERTextFormatDate` (`DateFormat`), `ERTextFormatNumeric`, `ERTextFormatBase64Component`
  and others.
- `ERTextFormatNumeric Type`: absent for a real number, `2` for an integer, `1` for an
  int64. `ERTextFormatDate Type="1"` holds a date and time. **Confirmed** from the
  formulas bound to them: a numeric with no `Type` is bound to real values (1,288
  times), `Type="2"` to integers (216), `Type="1"` to int64 values (17).
- A field of a repeating element is bound with the **full path** from the data source,
  not a path relative to the list: the element bound to `model.Lines` repeats, and an
  element inside it is bound to `model.Lines.Amount` (`ERExpressionRealItemValue
  ItemPath="model/Lines/Amount"`). **Confirmed** in several files.
- A plain path binding is one typed node: `ERExpressionStringItemValue`, `…RealItemValue`,
  `…IntItemValue`, `…Int64ItemValue`, `…DateItemValue`, `…DateTimeItemValue`,
  `…BooleanItemValue`, `…EnumItemValue`, `…GuidItemValue`, `…ListItemValue` (a record
  list) and others, with `ItemPath="model/Lines/Amount"`. **Confirmed.**
- **Text formats:** `ERTextFormatSequence` with `DelimiterType` (0 none, 1 CR LF, 2 CR,
  3 LF, 4 tab, 5 space) or a literal `Delimiter`. A fixed-width field is a string with
  `MinimalLength` = `MaximalLength`. The file's `Encoding` is set on the file component
  (for example `windows-1252` for BACS).
- **Named transformations:** `TransformationRepository/ERNamedTransformationsRepository`
  holds reusable `ERNamedTextTransformation`s (a formula over `parameter`). An element
  uses one with `Transformation="{transformation GUID}"`.

### Excel and Word templates (confirmed)

- Word formats use the **Excel** elements. The template name ends in `.docx` (120) or
  `.xlsx` (1,231).
- The template file is stored inside the format: the last child of the
  `ERTextFormatExcelFileComponent` is `<ERTextFormatExcelTemplate Filename="x.docx">`
  with a `Contents.` holding the file as **base64** (a ZIP, so it starts `UEsDB`).
  `AttachmentGuid` on the file component identifies it.
- `ERTextFormatExcelSheet ExcelSheetName="..."` → `ERTextFormatExcelRange ExcelRange="..."`
  → `ERTextFormatExcelCell ExcelRange="..."`. `ExcelRange` is the **name** of a range in
  the template (an Excel named range, or the matching name in the Word template).
  `ReplicationDirection` on a range: 0 none, 1 vertical, 2 horizontal.
- Word formats have `Type="ERComponentFormatTypeAttributeWord"` (newer files) or
  `ERComponentFormatTypeAttributeExcel` (older ones). The file component has two
  template elements: `Attachment/ERTextFormatExcelTemplate Filename="<descr/><format
  name>"` (empty), and, as its **last child**, `ERTextFormatExcelTemplate
  Filename="x.docx"` with the base64 file in `Contents.`. In a derived format the
  template can be in the `Delta` only.
- The Word template (from "Certificate of origin (Word)") has a custom XML part
  `customXml/item1.xml` with the root `<Report xmlns="Report">` and one element for each
  range and cell, named by its `ExcelRange` and nested as the ranges are. Its
  `itemProps1.xml` gives the store item ID. Each value is a content control (`w:sdt`)
  with `w:tag` = the cell's `ExcelRange` and `w:dataBinding w:xpath="/ns0:Report[1]/
  ns0:Header[1]/ns0:rptHeader_Title[1]"` (`ns0` = `Report`). A list range is a
  `w15:repeatingSection` with `w15:dataBinding` on the list element (no `[1]` at the
  end), around a `w15:repeatingSectionItem` that holds the table row.
- Format bindings in a Word format use full model paths, also for the cells of a list
  (`model.X.GoodsItem.Price.NetCost`), not `@`. A range that is not a list has no
  binding.

## Bindings and formulas (confirmed)

- A **format mapping** binds format elements with
  `ERFormatComponentPropertyBinding Component="{format element GUID}"`. Without
  `PropertyName` the binding gives the element's value (or, for a repeating element,
  the list to repeat over). With it, it sets another property. Counts across the
  package: `Enabled` 3,586,517; `CollectedDataKeyName` 2,289; `Validation` 2,074;
  `FileName` 1,677; `ShouldBeRemoved` 1,173; `CollectedDataKeyValue` 1,127;
  `ElementName` 504; `FileLanguage` 491; others fewer than 100.
- A **model mapping** binds model fields with
  `ERDataContainerPathBinding Path="Payments/DocumentNum"`. A validation is an
  `ERDataContainerPathValidationBinding`.
- **Every formula is stored twice:**
  1. `ExpressionAsString`: the formula text, as typed in the formula designer.
  2. `<Expression>`: the same formula as a tree of typed nodes, for example
     `ERExpressionStringLeft` with `Input` and `NumChars` children.

  A tool that writes a formula must write both, and they must agree. A reader can use
  either. [Formula trees](formulas.md) gives the rules. The package uses 228 node types and 104 function names.
- **Validation rules are in the formula tree only.** A binding with
  `PropertyName="Validation"` has `ExpressionAsString="Mapping validations"`, which is
  only a caption. The rules are under `<Expression>`:
  `ERExpressionValidationConditions/Contents./ERExpressionValidationCondition`, each with
  a `ConditionHost` and a `MessageHost` that hold the condition and the message formulas
  (`ExpressionAsString`). **Confirmed.**
- 98% of format bindings set `Enabled` to a fixed `false` (3.5 million of 3.6 million
  `Enabled` bindings). **Confirmed.**
- `SyntaxVersion="1"` is on most bindings (3.7 million of 3.8 million).
- Paths in the tree use `/`; in the formula text they use `.`. Names that start with `$`
  (calculated fields) or `<` (relations) are quoted in the text:
  `'$PaymentByDebtor'.Amount`, `CustInvoiceJour.'<Relations'.CustInvoiceTrans`.

Most-used formula functions: `IF`, `FIRSTORNULL`, `AND`, `FILTER`, `NOT`, `WHERE`,
`CASE`, `OR`, `ABS`, `ISEMPTY`, `CONCATENATE`, `REPLACE`, `TEXT`, `NUMBERFORMAT`, `LEN`,
`COUNT`, `DATEFORMAT`.

## Data sources (confirmed)

Data sources sit under `Datasource/ERModelDefinition/Contents.` as a **flat list** of
`ERModelItemDefinition`s. Nesting is given by `ParentPath`, not by XML nesting:
`ParentPath="CustInvoiceJour/<Relations/CustInvoiceTrans"` puts a data source under a
table relation. Each item is `ValueDefinition/ERModelItemValueDefinition Name="..."` →
`ValueSource` → one handler:

| Handler | Files | What it is |
|---|---|---|
| `ERModelDataSourceHandler` | 1,767 | The data model (`model`), with `ModelGuid` and `RevisionNumber` |
| `EREmptyContainerDataSourceHandler` | 1,555 | A container to group other data sources |
| `ERModelExpressionItem` | 2,024 | A calculated field (`$Name`), a formula |
| `ERModelGroupByFunction` | 1,545 | Group by (`ListToGroup`, `GroupedFields`, `Aggregations`) |
| `ERModelEnumDataSourceHandler` | 1,214 | A data model enumeration |
| `EREnumDataSourceHandler` | 730 | An application enum (`EnumName`) |
| `ERUserParameterDataSourceHandler` | 624 | A user input parameter (`ExtendedDataTypeName`) |
| `ERTableDataSourceHandler` | 604 | "Table records": the records of an application table, a record list (`Table`, `AskForQuery`, `IsCrossCompany`) |
| `ERTableDataSource` | | "Table": an application table's static methods, for example `Tables.CompanyInfo.'find()'` (`Table`) |
| `ERFormatEnumDataSourceHandler` | 594 | A format enumeration |
| `ERClassDataSourceHandler` | 340 | An X++ class (`ClassName`) |
| `ERObjectDataSourceHandler` | 276 | An X++ object (`ClassName`) |
| `ERListJoinDatasource` | 257 | Join of lists (inner 0 / outer 1) |
| `ERImportFormatDatasource` / `ERExportFormatDatasource` | 169 / 111 | A format as a data source (`FormatGUID`) |

- The list is not in tree order: a child can come before its parent. **Confirmed.**
- `ParentPath` can name a field of another data source, not a data source: a calculated
  field under `$PaymentsForCoveringLetter/Creditor/PostalAddress` (33,279 of 214,658 data
  sources). **Confirmed.**

- A `/` in a data source name is written `\/` in a path (`ParentPath="Country\/region
  entity"`); in a formula the name is quoted whole: `'Country/region entity'.Name`.
  A quoted name with `/` can also be a path: `'#Common/$ReportCoefficient'`.
  **Confirmed.**
- A calculated field's parameters are declared in its handler:
  `ERModelExpressionItem/Parameters/ERParametersDescriptor/Contents./ERParameterDescriptor
  Name="_transDate" Type="7"`. The formula uses them by name, unquoted. **Confirmed.**
- A calculated field can use the data sources next to it (same parent) by their name
  alone, for example `'$CustInvoiceJourTableId'` under `TableIds`. **Seen in Microsoft's
  files.**
- Two data sources can have the same path: 257 times in the package, for example two
  `format` data sources in one import mapping. ER accepts the file. **Confirmed.**

### What `validate` found in Microsoft's files

`d365fo-er validate` on all 2,698 files (with the whole package indexed):

- 2 files have errors: 12 model mapping bindings name fields that the data model does
  not have. In one, the model field was renamed from `CompanyInfo` to `Company Info`
  and the mapping still binds `CompanyInfo/...`.
- A model mapping names the model version it was made for (`ModelVersion`), but binds
  fields that were added in later model versions. ER runs a mapping with the newest
  model version, so `validate` checks paths against that version too.
- A derived data model file does not always hold the fields that its base got later, so
  `validate` also uses the base model's fields.
- About 80 formula names are not data sources. Some are real mistakes, for example
  `falso` in place of `false`, a quote with no end (`'$Invoices'e'`), and a quoted path
  (`'TaxReportingCodesLists.$ListR46'`). Others use parameters of a calculated field
  from a call further up.
- Of 1,664 distinct AOT names in data sources, 17 are not in our D365FO index when case
  is ignored and views, data entities and maps count as tables. Most are Brazilian tax
  credit and debit enums (`TaxCreditStatus_BR` ...) and Italian tables: objects of
  other releases or country features. Kernel types (`NoYes`, `RecId`, `Common`,
  `xSession`, `DateFormat` ...) have no AOT file, so `validate` accepts them.
- 257 duplicate data source paths, 81 formula names and 41 AOT name warnings, in all.
  A full run with AOT checks took 22 minutes (8 files at a time).

### How `scaffold mapping --spec` writes data sources (confirmed against the package)

- Each data source is one `ERModelItemDefinition` (`ParentPath` only when it has a
  parent) → `ValueDefinition/ERModelItemValueDefinition Name` → `ValueSource` → the
  handler, with attributes in name order: `ERObjectDataSourceHandler ClassName
  SRSAttributeSupport="1"`, `ERClassDataSourceHandler ClassName`,
  `ERTableDataSourceHandler AskForQuery IsCrossCompany Table` (Table records),
  `ERTableDataSource Table` (Table, static methods), `EREnumDataSourceHandler
  EnumName`, `EREmptyContainerDataSourceHandler`, `ERModelExpressionItem
  ExpressionAsString SyntaxVersion="1"` with its `<Expression>`.
- A group-by: `ERModelGroupByFunction ListToGroup` → `Aggregations/
  ERModelGroupByAggregations/Contents./ERModelGroupByAggregation FieldPath Name
  SelectionField` and `GroupedFields/ERModelGroupByFieldReferences/Contents./
  ERModelGroupByFieldReference FieldPath`. `FieldPath` is the full path (the list path,
  then the field). `SelectionField` is the function: 1 sum (8,407 in the package),
  2 min, 3 max, 4 count (the names `MinDueDate`, `DeliveryDate_Max`, `TaxTransTotalCount`
  show this); 5 (82) and no value (26) are not known yet. Formulas use `grouped.<field>`,
  `aggregated.<name>` and `lines`.
- Types of AOT paths in the stored trees: a method of an object with
  `SRSAttributeSupport="1"` that gives a table record is a **record list**
  (`ListItemValue ItemPath="ReportDataProvider/getSalesConfirmDetailsTmp"`), with no
  `()` in the path. Other methods have `()` in the path: `Tables/CompanyInfo/find()` is a
  record (`DataContainerItemValue`). A "Table records" data source is a record list; a "Table" data source
  (`ERTableDataSource`) gives the static methods: `find()` on `ERTableDataSourceHandler`
  is "Path not found" in ER. A group-by data source is a record list (one record for each
  group): a list field is bound to it (`ListItemValue`), not a record field. Both were
  found when the first generated mapping was imported. In the package, most table
  handlers also have a `Path` attribute; ER accepts them without it. Under a
  record, `>Relations/<relation name>` is the related record; `<Relations/...` is a
  list of records that point to it.
- Print management lists an ER format for a document type when the configuration has
  `<Tags><ERClassList><Contents.><ERBusinessDocumentTypeTag TagId="<PrintMgmtDocumentType
  value>" />` in `ERSolution`, after `Labels` and before `Vendor`
  (`ERPrintMgmtReportFormatSubscriber.addFormatsByBusinessDocumentTypeTag`; free text
  invoices also match by the model name "Invoice"). Microsoft's files also have
  `ERFunctionalAreaTag` and `ERFeatureAreaTag`; they do not matter to Print management.
  ER cannot import a `draft` version: "It is not possible to import configuration in
  state Draft".
- A Word plain-text content control needs `<w:text w:multiLine="1"/>` ("Allow carriage
  returns") to show the line breaks of a value such as an address. Without it, Word
  joins the lines with no break.
- In the package, relation steps are named after the relation, for example
  `>Relations/CustTable_InvoiceAccount`; a name from an older release can differ from
  the relation name in the AOT today.

`PathsToCache` lists data source paths to cache (`ERPathToCache Path="..."`), used in
364 files.

### Import (confirmed structure, likely meaning)

An import uses a format with `DataImportSupport="1"` that parses a file, and a model
mapping with `Direction="1"` whose `DestinationDefinition` writes to tables:
`ERTableDestination Table="..." RecordAction="..."`. `RecordAction` is 1 (143), 2 (333)
or 3 (1); the meaning is a **guess** (insert / insert or update / update).

## Derivation (confirmed)

A component can be **derived** from a component in the parent configuration. Then the
component's inner element has `Base="{base component GUID},N"` (for example
`<ERTextFormat ... Base="{...},18">`). The derived component version holds:

1. **Its full content**, as the designer shows it. In 428 of 598 derived formats we
   compared, the derived format holds at least 90% of its base's element GUIDs; the
   rest delete many base elements. Insert operations refer to objects in the derived
   component's own content (2,776 of 2,799). So a derived file **can be read on its own**.
2. A `<Delta>` with an `ERObjectOperationSequence`: the list of differences from the
   base. The designer uses it to rebase onto a new base version.
   - `ERObjectOperationInsert Destination="{parent GUID}" AppendBefore="{sibling GUID}"`
     with `Ref.` to the inserted objects;
   - `ERObjectOperationModify Object="{GUID}" ModifiedProperties="parmA,parmB"` with
     a `Data` element holding the new values. `Object` can name a part of an object:
     `{GUID}.FormattingParameters`, `.Attachment`, `.ConditionHost`, `.MessageHost`. For
     model mappings `Object` is a model path, not a GUID (12,134 times).
     `ModifiedProperties` are `parm` + property name, comma-separated, in either case;
   - `ERObjectOperationDelete Object="{GUID}" ObjectContainer="{parent GUID}"`.

1,999 component versions carry a delta. 46 derived formats (with their format mappings)
and 1 derived data model have none: a component derived with no changes yet. **Confirmed.**

- A derived format, format mapping or data model usually takes the name of its own
  configuration (1,393 of 1,467). A derived model mapping keeps its own name (565 of 565):
  a configuration can hold one mapping for each model root. **Confirmed.** The commonest change is a formula
(`parmExpressionAsString` and `parmExpression` together).

A configuration whose `ERSolution` has a `Base` but whose components have none (for
example BACS (UK) under Payment model) is **not** derived: it is a new format that
uses the parent's data model.

## Open questions

1. `ERTableDestination RecordAction` values.
2. How Word content controls map to `ExcelRange` names inside the `.docx`.
3. When a derived format holds less than 90% of its base: are those all deletes?
4. The rule the designer uses to apply a delta to a new base, and the
   `ConflictResolutionMethod` codes in the engine.
5. ~~The full list of `ERExpression…` node types and the function each one implements,
   to write formulas.~~ Answered in [Formula trees](formulas.md).
6. Does ER import a file with `VersionStatus="0"` (draft)? Microsoft's files are all
   completed or shared. `scaffold` writes completed by default and draft on request.
