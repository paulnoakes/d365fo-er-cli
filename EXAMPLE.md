# Example: a Word sales order confirmation

This page shows how to generate a complete ER configuration with `d365fo-er` and import
it into Dynamics 365 Finance and Supply Chain Management. The configuration has three parts:

- A **data model** for the document: header, lines, totals by item, grand totals and
  company details.
- A **model mapping** that fills the model from the sales confirmation report data
  provider (`SalesConfirmDP`). It follows the pattern of Microsoft's "Sales confirm
  model mapping (RDP)".
- A **Word format** with a generated .docx template, used through Print management in
  place of the SSRS report.

The two spec files are in [`examples/sales-confirmation`](examples/sales-confirmation):
[`model.json`](examples/sales-confirmation/model.json) and
[`mapping.json`](examples/sales-confirmation/mapping.json).

> **Status:** tested end to end in ER. The three files import with no validation
> errors, Print management lists the Word format for Sales order confirmation, and the
> printed document has the header, the lines, the item totals, the totals and the
> company details in the page footer. Two known limits: a multi-line address prints on
> one line with no break between its lines, and line tax was tested only on an order
> with no sales tax.

## 1. Before you start

- A development box (OneBox) with `d365fo-cli` and its index (`d365fo doctor` passes).
  The mapping step reads table, class and EDT types through `d365fo`.
- `d365fo-er` on `PATH` (`d365fo-er doctor`).
- In ER (**Organization administration > Electronic reporting > Configuration
  providers**), a provider that is **active**. Write down its **Name** and **Internet
  address** exactly: you give both to `scaffold`.

> ER matches the provider in an imported file to a provider in the environment by its
> name **and** its Internet address. If one of them is different (also only in upper
> and lower case), the import tries to create a new provider and fails:
> "Cannot create a record in Configuration provider table (ERVendorTable). ... The
> record already exists." Then generate the files again with the correct `--provider`
> and `--provider-url`.

## 2. Choose the output folder

Put a workspace file in the root of your repository, so that `scaffold` writes to the
same folder each time:

```powershell
'{ "output": "er" }' | Set-Content -Encoding utf8 .d365fo-er.json
```

Copy the two spec files to `er\specs`, and change them if you need other fields. Run
all `scaffold` commands from the repository folder.

## 3. Generate the data model

```powershell
d365fo-er scaffold model --name "Contoso Sales confirmation model" --provider "Contoso" --provider-url "http://www.contoso.com" --description "Sales order confirmation (Word)" --spec er\specs\model.json
```

The answer gives the new file in `data.file`. You need it in the next two steps.

## 4. Generate the model mapping

```powershell
d365fo-er scaffold mapping --name "Contoso Sales confirmation mapping (RDP)" --provider "Contoso" --provider-url "http://www.contoso.com" --model "er\Contoso Sales confirmation model <GUID>,1.xml" --spec er\specs\mapping.json
```

- The first run takes about a minute: `d365fo` reads each table and class once.
- If a formula has an error (an unknown field, a wrong type), the command writes
  nothing and lists each error in `data.errors`, with the data source or binding, the
  formula and the position. Correct `mapping.json` and run it again.
- `details.unbound` lists model fields that have no binding.

What the mapping does:

| Model | Source |
|---|---|
| Document | `FIRSTORNULL(ReportDataProvider.getSalesConfirmHeaderTmp)` (`$Header`) |
| Lines | `SalesConfirmDetailsTmp` rows where `ConfirmTransOrTax = Yes` (`$Lines`) |
| Line tax | `'$Lines'.'>Relations'.CustConfirmTrans.TaxAmount`: the report data provider fills `TaxAmount` on the tax summary rows only |
| Item totals | A group-by of `$Lines` on `ItemId`, with sums of quantity, amount and tax |
| Totals | `ConfirmAmount` and `SumTax` of the header |
| Company | `CompanyInfo.find()`, through a "Table" data source (`"table"` in the spec, not `"tableRecords"`): `name()`, `postalAddress().Address`, `phone()`, `email()`, `VATNum`, `CoRegNum` |

## 5. Generate the Word format

```powershell
d365fo-er scaffold format --type word --footer Company --document-type SalesOrderConfirmation --name "Contoso Sales confirmation (Word)" --provider "Contoso" --provider-url "http://www.contoso.com" --model "er\Contoso Sales confirmation model <GUID>,1.xml"
```

- The template is stored in the format, and a copy is written next to it
  (`details.template`).
- To change the layout, edit the .docx in Word. Keep the content controls: their tags
  and data bindings connect them to the format. Then load the changed .docx in the ER
  format designer (**Attachments**).
- `--footer Company` puts the company details on one line in the page footer.
- `--document-type SalesOrderConfirmation` tags the configuration with the Print
  management document type. **Without this tag, Print management does not list the
  format**: only the SSRS report shows. The value is a `PrintMgmtDocumentType` enum
  value (for example `SalesOrderInvoice`, `SalesOrderPackingSlip`).

## 6. Validate

```powershell
d365fo-er index add er
```

```powershell
d365fo-er validate "er\Contoso Sales confirmation mapping (RDP) <GUID>,1.xml"
```

Do this for all three files. With the index, `validate` also checks the references
between them (the mapping and the format find their data model).

## 7. Import into ER

The files are **completed** versions. ER does not import a draft version ("It is not
possible to import configuration in state Draft"), so do not use `--status draft`. To change a configuration
after import, make a new draft version of it in ER.


In **Organization administration > Electronic reporting > Configurations**, use
**Exchange > Load from XML file** for each file, in this order:

1. The data model.
2. The model mapping.
3. The Word format.

## 8. Use the format for sales order confirmations

1. In **Accounts receivable > Setup > Forms > Form setup > Print management**, open
   **Sales order confirmation**.
2. Set **Report format** to the Word format. The list shows the name of the format
   configuration. If it is not there, check that the format was generated with
   `--document-type SalesOrderConfirmation`.
3. Confirm a sales order with lines that have sales tax, and print the confirmation.

## 9. What to check

- The header, the lines and the grand totals have the same values as the SSRS report.
- Line tax and "amount incl. tax" are correct for each line.
- Item totals: one row for each item, with summed values.
- The company details show in the page footer.
- Amounts show as `#,##0.00`.

## When something goes wrong

| What happens | What to do |
|---|---|
| Import: "Cannot create a record in Configuration provider table" | The provider name or Internet address in the files is different from the provider in ER. See step 1. |
| Print management shows only `SalesConfirm.Report` | The format has no business document type tag. Generate it again with `--document-type SalesOrderConfirmation`, delete the imported format, and import the new one. |
| Import: "It is not possible to import configuration in state Draft" | Generate the files without `--status draft`. |
| `scaffold mapping` gives `MAPPING_ERRORS` | Read `data.errors`. `UNKNOWN_PATH` is usually a field name that the table does not have. Check it with `d365fo get table <name> --brief`. |
| A field is empty in the document | Check the binding in the model mapping designer, and run the mapping with **Run** in the designer to see the data. |
