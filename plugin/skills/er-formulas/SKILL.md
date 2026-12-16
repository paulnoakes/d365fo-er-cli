---
name: er-formulas
description: "ER formulas with the d365fo-er CLI: how ER stores a formula (text and typed tree), compiling a formula (formula compile), checking the formulas of a configuration (formula check), adapters, and labels in formulas. Use when the user writes, debugs or reviews an ER formula or expression, or formula check reports DIFFERENT."
applies_when: "User intent mentions an ER formula, ER expression, calculated field, binding expression, ER function (IF, FORMAT, FIRSTORNULL, WHERE ...), ExpressionAsString, an expression tree, a formula check difference, or a label in a formula."
---

# ER formulas

> **Load the `d365fo-er` skill first** (setup, rules, command table). Never hand-edit
> ER XML: every change goes through a `d365fo-er` command.

ER stores each formula twice: the text (`ExpressionAsString`) and a tree of typed nodes
(`<Expression>`). Both must agree. `formula compile` turns text into the tree; the
compiler gives Microsoft's stored tree for 99.8% of the 4.2 million formulas in their
configurations ([docs/er-xml/formulas.md](https://github.com/paulnoakes/d365fo-er-cli/blob/main/docs/er-xml/formulas.md)).

- `d365fo-er formula compile "<text>" --model <m> [--root <record>]` types the paths
  under `model` from a data model. `--types <file.json>` adds other paths, written as ER
  writes them (`{ "Tables/CustTable": "list", "Tables/CustTable/AccountNum": "string" }`).
  `--target <type>` is the type of the field or element that the formula is bound to
  (adds the adapter ER puts on an `IF` or a method call). The result has `type` and
  `expression`, the `<Expression>` XML.
- It is for planning and checking: other commands use the compiler to write formulas.
  Never paste its output into a configuration file (rule 1).
- `d365fo-er formula check <file>` compiles every formula of an exported file with the
  types that its own trees give, and lists the formulas whose text and tree differ
  (`issues`: `holder`, `text`, `code`, `detail`). A difference often means that the text
  was changed without the tree, or that the tree is from an older ER version; ER rebuilds
  the tree when the formula is saved in the designer.
- Error codes: `MISSING_ARGUMENT`, `INVALID_ARGUMENT`, `FILE_NOT_FOUND`, `INVALID_XML`,
  `INVALID_TYPES`, `SYNTAX_ERROR`, `UNKNOWN_PATH`, `UNKNOWN_FUNCTION`, `WRONG_ARGUMENTS`,
  `TYPE_MISMATCH`, `CANNOT_COMPARE`, `NOT_SUPPORTED`, and the `--model` codes of `scaffold`.

## Labels in formulas

- `@"GER_LABEL:Id"` is an ER label: its text is in the configuration or one of its
  parents (`ERLabel`, one per language).
- `@"SYS12345"` or `@"Module:LabelId"` is an application label: ER looks it up at run
  time in the user's language, so the configuration holds no text for it. The label
  must exist in a deployed model. `formula compile '@"Module:LabelId"'` compiles it.
- A model field caption can also be an application label: give `"label": "@SYS4376"`
  or `"@Module:LabelId"` in a model spec (**er-scaffolding**).
