# Formula trees: how ER stores a formula

Every formula in an ER configuration is stored twice: as text (`ExpressionAsString`) and
as a tree of typed nodes (`<Expression>`). A tool that writes a formula must write both,
and they must agree. This page describes the tree, in our own words. The rules were found
by compiling the text of every formula in Microsoft's "GER Configurations - All" package
and comparing the result with the stored tree (`d365fo-er formula check` does the same
for one file), and by reading the node type names in the ER engine assemblies of a D365
F&SCM development box.

**Result:** of 4,216,166 formulas in 2,698 files, the compiler gives the stored tree for
**99.80%** (**confirmed**). See [What does not match](#what-does-not-match) for the rest.

## Nodes and slots

- A node is an element named `ERExpression<Kind>`, for example `ERExpressionStringLeft`.
- Its inputs are **slots**: child elements named for what they hold (`Input`, `NumChars`),
  each with one node inside. ER writes slots in **name order**, not in argument order:
  `IF(c, a, b)` is written `Condition`, `FalseValue`, `TrueValue`. **Confirmed.** (Some old
  trees have another order; the order does not change the meaning.)
- A function with a variable number of arguments (`AND`, `OR`, `CASE`, `CONCATENATE`,
  `FORMAT`, `LIST`, `ORDERBY`, a method call) holds them, in order, in a `Contents.`
  element. **Confirmed.**
- A default value is left out: an empty text constant has no `Value`, nor do `0` and
  `false`. `true` is `Value="1"`. **Confirmed.** (Old trees sometimes write `Value=""` or
  `Value="0"`.)

## Paths

- A path is one node, typed by the item it reaches: `ERExpressionRealItemValue
  ItemPath="model/Lines/Amount"`. The kinds are `BooleanItemValue`, `GuidItemValue`,
  `Int64ItemValue`, `IntItemValue`, `RealItemValue`, `StringItemValue`, `DateItemValue`,
  `TimeItemValue`, `EnumItemValue`, `DataContainerItemValue` (record),
  `ListItemValue` (record list), `ContainerItemValue`, `DateTimeItemValue`. **Confirmed.**
- `ItemPath` joins names with `/` and writes a `/` inside a name as `\/`:
  `'Province/state entity'` → `ItemPath="Province\/state entity"`. Quotes are not kept:
  `'$Total'.'find()'` → `$Total/find()`. **Confirmed.**
- An enum value is a path too: `Enums.NoYes.Yes` → `EnumItemValue ItemPath="Enums/NoYes/Yes"`.
- `@` stands for the data source that holds the calculated field: in a field under
  `$RRG/$section456`, `@.'$TaxBase'` is `ItemPath="$RRG/$section456/$TaxBase"`. **Confirmed.** It is the
  `ParentPath` of the calculated field's `ERModelItemDefinition`; `formula check` reads it
  from there.
- A method call with arguments is `ERExpressionGenericCall ItemPath="Class/method"` with
  the arguments in `Contents.`. A method without arguments, quoted with its parentheses
  (`'find()'`), stays a step of a plain path. **Confirmed.**
- A field of a function's result, `FIRSTORNULL(list).Name`, is
  `ERExpressionGenericRelativeItemValue RelativePath="Name"` with the function in its
  `DataContainer` slot. **Confirmed.**

## Generic nodes and adapters

`IF`, `CASE`, method calls, relative items and `LISTJOIN` are **generic**: their node
has no type of its own. Where a slot needs a type, ER wraps a generic value in an
**adapter** node of that type: `ERExpressionStringAdapter` with the value in its
`Expression` slot (also `Real`, `Int`, `Int64`, `Boolean`, `Date`, `DateTime`, `Enum`,
`Guid`, `List`, `DataContainer`, `Container` adapters). **Confirmed.**

- The adapter has the value's **real type** when ER knows it, not the slot's:
  `FIRSTORNULL(model.Lines).Amount > 0` gets a `RealAdapter` (Amount is a real), and
  `FIRSTORNULL(…).RecId <> 0` an `Int64Adapter`. ER knows the type of a field of
  `FIRSTORNULL`, `FIRST`, `WHERE`, `FILTER`, `ORDERBY` and `INDEX` of a list, the return
  type of a method, and the type of an `IF` from its values. **Confirmed.**
- The **binding target** adapts the root: an `IF` bound to a text element is wrapped in a
  `StringAdapter`, and `0` bound to a real field is a `RealConstant`. **Confirmed.**

## Operators

| Text | Node | Slots |
|---|---|---|
| `a + b`, `a - b`, `a * b` | `NumericAdd`, `NumericSubtract`, `NumericMultiply` | `FirstAddend`/`SecondAddend`, `Minuend`/`Subtraend`, `Multiplicand`/`Multiplier` |
| `a / b` | `NumericDivide` (a Real node) | `Dividend`, `Divisor` |
| `-a`, `+a` | `NumericUnarySubtract`, `NumericUnaryAdd` | `Expression` |
| `date + n` | `DateAddDays` (`DateAddDaysTo` for `n + date`) | `DateExpression`, `Days` |
| `a & b` | `StringConcatenate` | `Contents.` with two values |
| `=` `<>` `>` `>=` `<` `<=` | `<Type>Equals`, `NotEquals`, `Greater`, `GreaterOrEqual`, `Lesser`/`Less`, `LesserOrEqual`/`LessOrEqual` | `FirstExpression`, `SecondExpression` |

- Comparisons are typed by their operands: `String`, `Numeric` (all numbers), `Enum`,
  `Date`, `DateTime`, `Boolean`, `Guid`. Text and numbers use `Lesser`; dates use `Less`,
  and the date `<=` node is spelled `DateLessrOrEqual`. **Confirmed.**
- Precedence, lowest first: comparisons, then `+ - &`, then `* /`, then signs. One level
  groups from the left: `a & b & c` is `(a & b) & c`, two nested concatenations.
  Parentheses leave no node. **Confirmed** (some old trees have other shapes).
- The result of `+ - *` is a generic number: in a typed slot it gets an adapter of its
  kind, `NUMBERFORMAT(COUNT(x) + 1, "0")` → `IntAdapter`; as an operand of another
  operator it stays as it is. **Confirmed.**
- A whole number constant **before** a real value in `+` becomes a real constant
  (`0 + x.Amount`); after it, and in `- * /`, it stays whole (`x.Amount + 1`,
  `100 - x.Pct`). In `IF`, a whole number constant next to a real value becomes real
  (`IF(c, x.Amount, 0)`). **Confirmed.**

## Constants

`"text"` → `StringConstant` (a `"` inside is written `""`); `12` → `IntConstant`, or
`Int64Constant` when it does not fit in 32 bits; `1.5` and `3.` → `RealConstant`;
`true`/`false` → `BooleanConstant`; `@"GER_LABEL:Id"` → `StringLabel` with the id in a
`StringConstant` in its `LabelId` slot. **Confirmed.**

## Functions

The compiler's table of functions, with the node, the slots in argument order and the
result type of each form, is in
[`src/D365FO.Er.Cli/Formulas/Functions.cs`](../../src/D365FO.Er.Cli/Formulas/Functions.cs).
Points to know:

- One name can have several nodes, chosen by the number or the types of the arguments:
  `DATEFORMAT` with a culture is `DateFormatByCulture`; `SPLIT(text, 3)` is
  `ListSplitString` and `SPLIT(text, ";")` `ListSplitStringByDelimiter`; `INTVALUE` of a
  text is `StringToInt` and of a number `RealToInt`; `VALUE` of an enum is `EnumValue`.
- `SUMIF(sum key, key, key value)` stores the first argument in `SumKeyName`.
- `LEN` is `ERExpressionSTringLen`, with a capital T, as the engine names it (a few trees
  have `StringLen`).
- `TEXT` is `StringToString`, `ENUMERATE` is `ListCounter`, `LISTOFFIRSTITEM` is
  `ListFirstList`, `DAYOFYEAR` is `IntDayOfYr`.
- There is no `SUM` function: totals come from a group-by data source.

## Validations

A binding with `PropertyName="Validation"` holds an `ERExpressionValidationConditions`
tree; each condition holds its own formulas in `ERExpressionBooleanHost` (condition) and
`ERExpressionStringHost` (message), each with text and tree. `formula check` skips the
outer tree.

## What does not match

Of the 0.20% that do not match (8,310 formulas):

- 6,570 refer to a calculated field whose formula ER put in the tree in place of the
  reference (for example `Headers.'$InvoiceHeader'` stored as `FIRSTORNULL(...)` of the
  field's list). A tree that keeps the reference is also valid.
- Trees from older ER versions: other slot order, nested `&` chains written as one
  concatenation, `+` chains written from the right, adapters where the new rules have none.
- Trees that were not updated when the text was changed (for example a label in the
  tree and a plain text in the formula).
- Formulas that ER itself cannot read: a stray `)`, an empty argument, an unclosed quote.
- Country-specific functions that the compiler does not know yet (for example
  `CN_GBT_AdditionalDimensionID`).
