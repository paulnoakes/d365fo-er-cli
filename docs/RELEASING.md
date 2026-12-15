# Releasing

A release puts the CLI on [NuGet](https://www.nuget.org/packages/d365fo-er-cli) as the
.NET tool `d365fo-er-cli`, and makes a GitHub release with the package. The Claude Code
plugin is released from the same version: its users get the new skill when the version
in `.claude-plugin/plugin.json` changes.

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

1. Set the new version in two places, in a pull request:
   - `<Version>` in [`Directory.Build.props`](../Directory.Build.props)
   - `"version"` in [`.claude-plugin/plugin.json`](../.claude-plugin/plugin.json)
2. After the pull request is merged, tag the merge commit on `main` and push the tag:

   ```sh
   git switch main
   git pull --ff-only
   git tag v0.2.0
   git push origin v0.2.0
   ```

3. The **Release** workflow then:
   - runs the tests on Windows and Linux;
   - stops if the tag, `<Version>` and the plugin version are not the same;
   - packs the tool and pushes it to nuget.org;
   - makes a GitHub release with notes from the merged pull requests, and the package.

nuget.org checks a new package before it shows it, which can take some minutes. Then:

```sh
dotnet tool install --global d365fo-er-cli
d365fo-er version
```

## If something goes wrong

| What happens | What to do |
|---|---|
| "The tag must be v&lt;Version&gt;" | Set both versions to the tag's version in a pull request, then delete the tag (`git push origin :refs/tags/v0.2.0`, `git tag -d v0.2.0`) and tag again. |
| NuGet login fails | Check that the policy names `paulnoakes`, `d365fo-er-cli` and `release.yml`, that it is active, and that `NUGET_USER` is your nuget.org user name. |
| The version is already on nuget.org | The push skips it (`--skip-duplicate`). A version can be published once only, so raise the version. |

## The Claude plugin directory

To list the plugin in Anthropic's plugin directory
([claude.ai/directory](https://claude.ai/directory)), submit this repository once at
[claude.ai/directory/manage](https://claude.ai/directory/manage) as a **Plugin bundle**
(this needs a paid claude.ai plan). Before you submit, run:

```sh
claude plugin validate --strict .
```

Anthropic scans and reviews each new version before it is listed.
