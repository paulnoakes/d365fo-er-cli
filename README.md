# d365fo-er-cli

> An AI-ready command-line toolkit for **Electronic Reporting (ER)** in Dynamics 365 Finance & Supply Chain Management.

**Status: early days, built in public.** The CLI does nothing useful yet. It is being built one small, working step at a time, and the commit history is meant to be readable as a learning log.

## Why

ER configurations (data models, model mappings and formats) are built in the ER designer and exported as dense XML full of GUIDs and version references. That XML is hard for people to review and hard for AI agents to read or edit safely.

`d365fo-er-cli` aims to make ER configurations:

- **Readable:** decompile an exported configuration into a clear tree of models, mappings, formats, bindings and formulas.
- **Searchable:** find where a field is bound, or every formula that touches a data source.
- **Checkable:** validate references, versions and bindings *before* importing into an environment.
- **Agent-friendly:** every command returns a stable JSON envelope, so tools such as GitHub Copilot, Claude Code and Copilot Studio (via MCP) can drive it.

It is inspired by, and follows the project shape of, [d365fo-cli](https://github.com/dynamics365ninja/d365fo-cli), which does the same job for X++ and AOT metadata.

## Roadmap

1. Project skeleton and a `version` command.
2. Tests and CI.
3. Read one exported ER configuration and report its name, type and version.
4. Decompile, search, validate and scaffold.
5. Agent skills, then an MCP adapter.

## Contributing

Ideas, issues and sample (non-confidential) ER exports are welcome. Please don't upload configurations that contain customer data or licensed Microsoft content you aren't allowed to share.

## License

[MIT](LICENSE)

## Disclaimer

This is an independent community project. It is not affiliated with or endorsed by Microsoft. Dynamics 365 is a trademark of Microsoft Corporation.
