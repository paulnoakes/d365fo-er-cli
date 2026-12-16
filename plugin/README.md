# d365fo-er plugin

A Claude plugin for **Electronic Reporting (ER)** in Dynamics 365 Finance & Supply Chain
Management. Its skill tells Claude how to read, search, check and create ER configurations
(data models, model mappings, formats and their formulas) with the `d365fo-er` command-line
tool, and which rules apply. For example, Claude never edits ER XML by hand: it makes new
configurations from short JSON specs and checks them before you import them.

## Install

In Claude Code:

```
/plugin install d365fo-er --marketplace paulnoakes/d365fo-er-cli
```

## What you need

- The `d365fo-er` CLI, a .NET tool. See [Install](https://github.com/paulnoakes/d365fo-er-cli#install).
- [d365fo-cli](https://github.com/dynamics365ninja/d365fo-cli) and its skills, for tables,
  classes, enums and X++. The ER skill gives AOT questions to them.

The plugin has the skill only. It runs no code of its own: Claude runs the `d365fo-er` CLI
that you installed, and reads its JSON output.

## Learn more

- [The project README](https://github.com/paulnoakes/d365fo-er-cli#readme): what the CLI
  does and how it works.
- [EXAMPLE.md](https://github.com/paulnoakes/d365fo-er-cli/blob/main/EXAMPLE.md): a Word
  sales order confirmation, from two JSON specs to Print management.
- [The entry skill](skills/d365fo-er/SKILL.md) and its topic skills:
  [reading](skills/er-reading/SKILL.md), [scaffolding](skills/er-scaffolding/SKILL.md),
  [Word formats](skills/er-word-formats/SKILL.md), [formulas](skills/er-formulas/SKILL.md),
  [flatten](skills/er-flatten/SKILL.md).

This is an independent community project. It is not affiliated with or endorsed by
Microsoft. Dynamics 365 is a trademark of Microsoft Corporation.
