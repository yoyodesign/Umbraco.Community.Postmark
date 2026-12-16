# Umbraco.Community.Postmark

Sends Umbraco's emails (password resets, user invites, notifications) through the
[Postmark](https://postmarkapp.com) API instead of SMTP.

**Using the package?** Installation and configuration are in
[`src/Umbraco.Community.Postmark/PACKAGE.md`](src/Umbraco.Community.Postmark/PACKAGE.md), which is also the
package's readme on nuget.org and the Umbraco Marketplace. This README is for working on the package.

## Development

| Path | What it is |
|---|---|
| `src/Umbraco.Community.Postmark` | The package. |
| `src/Umbraco.Community.Postmark.Website` | A sample Umbraco site that references the package, for trying it out. |
| `tests/Umbraco.Community.Postmark.Tests` | Unit tests, against a fake Postmark API. |

Build and test everything with:

```
dotnet test Umbraco.Community.Postmark.slnx
```

Shared build settings are in `Directory.Build.props`: warnings are errors, and build output goes to `/artifacts`
instead of each project's `bin` and `obj`. `global.json` pins the .NET SDK, and `nuget.config` restores from
nuget.org only.

### Branches
Each Umbraco major the package supports has its own branch, as Umbraco's own repository does:

| Branch | Umbraco | Package |
|---|---|---|
| `main` | 19 | 19.x |
| `v18/dev` | 18 | 18.x |
| `v17/dev` | 17 | 17.x |

`main` is the newest major. Before `main` moves to the next one, branch it as `v<major>/dev`.

Fix a bug on the oldest branch that has it, then merge that branch up into each newer one in turn (`v17/dev` into
`v18/dev`, then `v18/dev` into `main`).
New features go on `main`; cherry-pick one into an older branch only if that Umbraco major needs it.

The sample site's database is gitignored, so it's shared by whatever branch is checked out, and running the site on a
newer Umbraco upgrades it for good. Work on each branch in its own folder with `git worktree`, e.g.
`git worktree add ..\Umbraco.Community.Postmark-v17 v17/dev`, and copy the site's `umbraco/` and `wwwroot/media/`
folders into the new one.

### Umbraco version support
Each branch is built against the **lowest** Umbraco version it supports, set in
`src/Umbraco.Community.Postmark/Directory.Packages.props`: `[19.0.0, 20.0.0)` on `main`. That range becomes the
package's dependency, and the Umbraco Marketplace shows it as the supported versions. Raise the minimum when a newer
Umbraco fixes something the package would otherwise work around: 17.9.0 and 18.4.0 are the first releases where a
failed password-reset email no longer reveals which addresses have accounts, and 19.0.0 has the fix from the start.

`main` also needs .NET 11 (Umbraco 19 targets `net11.0`); `v17/dev` and `v18/dev` use .NET 10. Each branch's
`global.json` names its SDK.

### Keep the sample site's secrets out of source control
The sample site reads `Postmark:ServerToken` from user-secrets or `appsettings.Local.json` (gitignored; copy
`appsettings.Local.json.example`).

It also keeps `Umbraco:CMS:Imaging:HMACSecretKey` in user-secrets, which ASP.NET Core only loads in the Development
environment. Every other environment needs its own key from environment configuration
(e.g. `Umbraco__CMS__Imaging__HMACSecretKey`). If no key is configured, Umbraco generates one at startup and
writes it into `appsettings.json`, so check that file is not modified on deployed servers.

## Versions

The major version is the Umbraco major version the package is for: 17 for Umbraco 17, as Umbraco's own packages do.
The first release is 17.0.0. After that, a patch for fixes and a minor version for new features. A breaking change
can't take a new major version, since that's Umbraco's, so it goes in a minor version and the release notes say what
to change. The package for Umbraco 18 starts again at 18.0.0.

Prereleases add a suffix, e.g. `17.1.0-beta.1`.

## Publishing a new version

GitHub Actions publishes from a **tag**. It also builds and tests every push to `main` and the `v*/dev` branches,
and every pull request into them (`.github/workflows/ci.yml`).

The version comes only from the tag: the csproj's `<Version>` is a `0.0.0-dev` placeholder, so there's nothing to
bump. Tag the commit you want to release, on the branch for its Umbraco major (see [Branches](#branches)), and push
the tag. The workflow refuses a tag whose major doesn't match that branch's Umbraco version.

```powershell
git tag v<version>
git push origin v<version>
```

The `Release` workflow (`.github/workflows/release.yml`) checks the tag is a version, builds and tests the solution,
packs the package with the tag's version, pushes it and its symbols to [nuget.org](https://www.nuget.org), and
creates a GitHub release with notes generated from the commits since the last one. A tag with a suffix publishes a
prerelease.

If a push fails partway, rerun the workflow: it skips a package nuget.org already has.

Published versions are **permanent**. nuget.org never deletes a version: a mistake can only be **unlisted** (hidden
from search, but still installable by its exact version), and fixed by publishing the next version.

**A new version takes a while to become installable.** nuget.org checks every package before listing it, which
usually takes a few minutes and sometimes up to an hour. Until it's done, `dotnet add package` reports that the
version doesn't exist. The package's page on nuget.org says when it's ready.

**The Umbraco Marketplace** lists the package because of its `umbraco-marketplace` tag. It finds new packages on
nuget.org once a day (04:00 UTC) and refreshes known ones every two hours. Extra listing details (category, author,
links) come from `umbraco-marketplace.json` on `main`. Check how the Marketplace reads the package at
<https://marketplace.umbraco.com/validate>.

### Setting up publishing (once per repository)

The workflow logs in to nuget.org with
[Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing): GitHub vouches for the
workflow run, and nuget.org gives it an API key that lasts an hour. There's no stored key to expire or leak.

1. On nuget.org, an admin of Yoyo's nuget.org organisation adds a policy under **Trusted Publishing**, owned by the
   organisation: repository owner `yoyodesign`, repository `Umbraco.Community.Postmark`, workflow file
   `release.yml`, environment `nuget`. The policy lapses if its creator leaves the organisation.
2. In GitHub, add a `nuget` environment (**Settings > Environments**) with a secret `NUGET_USER`: the nuget.org
   profile name (not email) of a member of that organisation. Limit the environment to `v*` tags under
   **Deployment branches and tags**, so nothing else can publish.

To publish by hand instead, with an API key of your own:

```powershell
dotnet pack src/Umbraco.Community.Postmark -c Release -p:Version=<version>
dotnet nuget push artifacts/package/release/Umbraco.Community.Postmark.<version>.nupkg --source https://api.nuget.org/v3/index.json --api-key <key>
```

## License

[MIT](LICENSE)
