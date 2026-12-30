# Release

`.github/workflows/release.yml` makes every artifact of a tag `v*`. It publishes only when the variable `PGDT_PUBLISH` of the repository is `true`. Run by hand, it never publishes: this is the dry run.

| Artifact | Where it goes |
|---|---|
| `nuget/` `PGDT.Sdk`, `PGDT.Templates`, `PGDT.Tool` | nuget.org |
| `programs/` `pgdt` and the language server, for 7 platforms | GitHub release |
| `vscode/` one `.vsix` for each platform | Visual Studio Code Marketplace, Open VSX, GitHub release |
| `azure-pipelines/` | Azure DevOps Marketplace, GitHub release |
| `sbom/` CycloneDX, and `SHA256SUMS` of the files of the GitHub release | GitHub release. Every file has an attestation of provenance |
| The folder `actions/` of the commit | The tag of the major version, which moves forward: `v1` after 1.0.0. The documentation names `v1`, so the first final release is 1.0.0 |

The Visual Studio extension is not there yet: steps 26 to 28 of the plan.

## Try it here

```
(cd extensions/vscode && npm ci) && (cd integrations/azure-pipelines && npm ci)
eng/release.sh linux-x64
```

Without a platform, it makes them all. `eng/check-release.mjs` opens each artifact: versions, licenses, notices, programs that must be there, and files that must not.

## Cut a release

1. On a branch: `node eng/set-version.mjs 1.2.0`, then `(cd actions && npm ci && npm run bundle)`.
2. In `CHANGELOG.md`, rename `[Unreleased]` to `[1.2.0] - <date>`, and add an empty `[Unreleased]` above. This text becomes the notes of the release.
3. Merge the pull request when CI is green. For a big release, run **Release** by hand on `main` and try its artifact, with the [manual list of VS Code](vscode-manual-test.md).
4. When the CI of `main` is green: `git tag v1.2.0 && git push origin v1.2.0`. The workflow refuses another commit. Someone approves the environment `release`.
5. Check: `dotnet tool install --global PGDT.Tool` on a clean machine, then [Getting started](../user/getting-started.md).
6. On a branch: `node eng/set-version.mjs 1.3.0-dev`.

A version such as `1.2.0-rc.1` goes to nuget.org and to a GitHub prerelease. The marketplaces have no such versions, and `v1` does not move.

## When something is wrong

- **A step of the publication failed.** Correct the cause and run the failed job again: what is already published is skipped. The GitHub release stays a draft until the end. A missing secret or publisher stops the job before it publishes anything.
- **A bad version is published.** Nobody can replace it. Publish a corrected one, then unlist the bad one: **Unlist** on nuget.org (the package stays for those who have it), and `vsce unpublish publisher.pgdt@1.2.0`. Move `v1` back with `git tag --force v1 v1.1.0 && git push --force origin v1`.
- **It leaks a secret.** Revoke the secret first.

## What only the owner can do

- [ ] nuget.org: an account, and a [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) policy for this repository, the workflow `release.yml` and the environment `release`. There is no key to keep. Ask for the prefix `PGDT.`.
- [ ] Visual Studio Code Marketplace: a publisher, its name in `extensions/vscode/package.json`, and a token in the secret `VSCE_PAT`.
- [ ] Open VSX: a namespace with the same name, and a token in `OVSX_PAT`.
- [ ] Azure DevOps Marketplace: a publisher, its name in `integrations/azure-pipelines/vss-extension.json`, and a token in `AZURE_DEVOPS_EXT_PAT`.
- [ ] GitHub: the environment `release`, with people who approve and only tags `v*`; the secrets above in this environment; the variables `NUGET_USER` and, last, `PGDT_PUBLISH`.
- [ ] GitHub: private vulnerability reporting, in **Settings**, **Advanced Security**. `SECURITY.md` needs it. Secret scanning and push protection are in the same page.
- [ ] GitHub Pages: in **Settings**, **Pages**, the source **GitHub Actions**, then the variable `PGDT_PAGES` with the value `true`.
- [ ] Optional: a repository for the [GitHub Marketplace](ci-integrations.md), and certificates to sign packages.

`release.sh` does not see a placeholder publisher as an error, because a dry run must work before. The marketplaces refuse it.
