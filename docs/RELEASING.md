# Releasing

A release puts the CLI on [NuGet](https://www.nuget.org/packages/d365fo-er-cli) as the
.NET tool `d365fo-er-cli`, and makes a GitHub release with the package. The Claude Code
plugin is released from the same version: its users get the new skill when the version
in `plugin/.claude-plugin/plugin.json` changes.

## One-time setup

The workflow [`release.yml`](../.github/workflows/release.yml) uses nuget.org
**Trusted Publishing**: GitHub gives the workflow a short-lived token, and nuget.org
changes it into an API key that is valid for one hour. No API key is stored in GitHub.

1. Sign in to [nuget.org](https://www.nuget.org) (create an account if you have none).
2. Select your user name, then **Trusted Publishing**, and add a policy:
   - **Repository Owner:** `paulnoakes`
   - **Repository:** `d365fo-er-cli`
   - **Workflow File:** `release.yml` (the file name only)
   - **Environment:** leave empty.
3. In GitHub, **Settings > Secrets and variables > Actions**, add the repository secret
   `NUGET_USER` with your nuget.org **user name** (the profile name, not the email address).

A new policy can be temporary for 7 days. The first successful publish makes it
permanent. If no publish succeeds in that time, restart the period on nuget.org.

## Make a release

1. In a pull request, set the new version and its changelog:
   - In [`CHANGELOG.md`](../CHANGELOG.md), put a heading `## [x.y.z] - <date>` under
     `## [Unreleased]`, so that the Unreleased lines belong to the release, and add the
     compare link at the end of the file. `Unreleased` stays, empty.
   - `<Version>` in [`Directory.Build.props`](../Directory.Build.props)
   - `"version"` in [`plugin/.claude-plugin/plugin.json`](../plugin/.claude-plugin/plugin.json)
2. After the pull request is merged, tag the merge commit on `main` and push the tag:

   ```sh
   git switch main
   git pull --ff-only
   git tag v0.3.0
   git push origin v0.3.0
   ```

3. The **Release** workflow then:
   - runs the tests on Windows and Linux;
   - stops if the tag, `<Version>` and the plugin version are not the same;
   - packs the tool and pushes it to nuget.org;
   - stops if `CHANGELOG.md` has no section for the version;
   - makes a GitHub release with that section as its notes, the list of merged pull
     requests, and the package.

nuget.org checks a new package before it shows it, which can take some minutes. Then:

```sh
dotnet tool install --global d365fo-er-cli
d365fo-er version
```

## If something goes wrong

| What happens | What to do |
|---|---|
| "The tag must be v&lt;Version&gt;" | Set both versions to the tag's version in a pull request, then delete the tag (`git push origin :refs/tags/v0.3.0`, `git tag -d v0.3.0`) and tag again. |
| NuGet login fails | Check that the policy names `paulnoakes`, `d365fo-er-cli` and `release.yml`, that it is active, and that `NUGET_USER` is your nuget.org user name. |
| The version is already on nuget.org | The push skips it (`--skip-duplicate`). A version can be published once only, so raise the version. |

## The Claude plugin directory

To list the plugin in Anthropic's plugin directory
([claude.ai/directory](https://claude.ai/directory)), submit it once at
[claude.ai/directory/manage](https://claude.ai/directory/manage) as a **Plugin bundle**,
with **plugin path** `plugin` (this needs a paid claude.ai plan). Before you submit, run:

```sh
claude plugin validate --strict plugin
```

The plugin is in its own folder because the directory accepts no code, scripts or build
files from a community plugin. `plugin/` holds only the manifest, the icon, the skill, a
README and the license; a test fails if another kind of file is put there. The
marketplace manifest (`.claude-plugin/marketplace.json`, for `/plugin marketplace add`)
stays at the repository root and points to `./plugin`.

The icon (`plugin/.claude-plugin/icon.png`) becomes the listing icon the first time the
plugin is saved in the portal. A later change does not change the listing icon.

Anthropic scans and reviews each new version before it is listed.
