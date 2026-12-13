# Enum codes in ER XML

Codes that appear as numbers in ER configuration XML. Read from the enums of the ER
engine (`Microsoft.Dynamics365.ElectronicReportingMapping.dll` and related assemblies in
`PackagesLocalDirectory\ElectronicReporting\bin`) on a D365 F&SCM 10.0 development box,
and checked against the values used in Microsoft's published configurations.

| Where in the XML | Engine enum | Values |
|---|---|---|
| `ERSolutionVersion/@VersionStatus` | `SolutionVersionStatus` | 0 Draft, 1 Completed, 2 Shared, 3 Discontinued |
| `ERTextFormatNumeric/@Type` | (from bindings) | absent Real, 1 Int64, 2 Integer |
| `ERDataContainerDescriptorItem/@Type` | `LFDataItemType` | 0 Void, 1 Boolean, 2 Guid, 3 Int64, 4 Integer, 5 Real, 6 String, 7 Date, 8 Time, 9 Enum, 10 Record, 11 Record list, 13 Container, 14 DateTime |
| Format elements `@Multiplicity` | `Multiplicity` | 0 Unknown, 1 Exactly one, 10 Zero or one, 20 One or many, 200 Zero or many |
| `ERTextFormatSequence/@DelimiterType` | `DelimiterType` | 0 None, 1 CR LF, 2 CR, 3 LF, 4 Tab, 5 Space |
| `ERTextFormatExcelRange/@ReplicationDirection` | `ExcelRangeReplicationDirection` | 0 None, 1 Vertical, 2 Horizontal |
| `ERModelMapping/@Direction` | `ModelMappingDirection` | 0 To model (default, attribute absent), 1 To destination |
| `ERListJoinDatasource` join type | `ERListJoinType` | 0 Inner, 1 Outer |
| `ExecutionTarget` on group-by and join | `ERExecutionTarget` | 0 In memory, 1 Query |
| `ERPrerequisiteGroup/@Type` | `PrerequisiteGroupType` | 0 All of, 1 One of |
| `ERPrerequisiteComponent/@Type` | `PrerequisiteComponentType` | 0 Application, 1 Application suite, 2 Application update, 3 Application assembly, 4 Solution |
| `ERFormattingParameters/@LanguagePreference` | `LanguagePreference` | 0 Not selected, 1 User, 2 Company, 3 Defined, 4 Runtime defined |
| `ERFormattingParameters/@CultureUserPreference` | `CulturePreference` | 0 Not selected, 1 User, 2 Defined, 3 Runtime defined |
| JSON elements type | `JsonType` | 0 String, 1 Number, 2 Boolean, 3 Object, 4 Array, 5 Null, 6 Integer, 7 Enum |
| Barcode data source format | `ERBarcodeFormat` | 0 Codabar … 10 QR code … 18 GS1 QR code |
| Delta conflict handling | `Delta.ConflictResolutionMethod` | 0 Not selected, 1 Retain own value, 2 Set prior base value, 3 Set base value |
| Validation post action | `ValidationPostActionType` | 0 Error, 1 Warning, 2 Deferred error |

Data model types 2 (Guid) and 8 (Time) and the meanings of the other codes are
**confirmed**. Which attribute uses `LanguagePreference`, `CulturePreference`,
`ERListJoinType` and `ERExecutionTarget` is **likely** (from attribute names), not
checked one by one.

Not yet found in the engine: `ERTableDestination/@RecordAction`.
