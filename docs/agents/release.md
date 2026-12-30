# Release

`.github/workflows/release.yml` makes every artifact of a tag `v*`. It publishes only when the variable `PGDT_PUBLISH` of the repository is `true`. Run by hand, it never publishes: this is the dry run.

| Artifact | Where it goes |
|---|---|
| `nuget/` `PGDT.Sdk`, `PGDT.Templates`, `PGDT.Tool` | nuget.org |
| `programs/` `pgdt` and the language server, for 7 platforms | GitHub release |
| `vscode/` one `.vsix` for each platform | Visual Studio Code Marketplace, Open VSX, GitHub release |
| `visual-studio/` the `.vsix` of Visual Studio, for x64 and arm64. Another job makes it, because it needs Windows | GitHub release, and the Visual Studio Marketplace [by hand](#publish-the-extension-of-visual-studio) |
| `azure-pipelines/` | Azure DevOps Marketplace, GitHub release |
| `sbom/` CycloneDX, and `SHA256SUMS` of the files of the GitHub release | GitHub release. Every file has an attestation of provenance |
| The folder `actions/` of the commit | The tag of the major version, which moves forward: `v1` after 1.0.0. The documentation names `v1`, so the first final release is 1.0.0 |

## Try it here

```
(cd extensions/vscode && npm ci) && (cd integrations/azure-pipelines && npm ci)
eng/release.sh linux-x64
```

Without a platform, it makes them all. `eng/check-release.mjs` opens each artifact: versions, licenses, notices, programs that must be there, and files that must not.

## Go or no go

Before 1.0, and before each release that changes the compiler, the comparison or the planner:

- [ ] **CI**, **CI integrations**, **VS Code extension**, **Visual Studio extension** and **CodeQL** are green on `main`.
- [ ] **Corpus**, run by hand on `main`, is green: [no false difference on a real database](../user/compatibility.md), no failure of the fuzz tests.
- [ ] **Distribution**, run by hand, is green on every platform.
- [ ] `dotnet list PGDT.slnx package --vulnerable --include-transitive` finds nothing (each build checks it too), nor does `npm audit --omit=dev` in the four folders that have a `package-lock.json`. That is not enough: a bundle has a copy of libraries that npm sees as development ones. Compare the other alerts of `npm audit` with `dist/licenses.txt` of the actions and of the tasks. In the actions, `@actions/artifact` brings `archiver`, `glob` and `minimatch` 9, which have an alert about patterns: the actions upload one file and give no pattern, so nothing can reach it. Update them when `@actions/artifact` does. The rest is in tools that only read files of this repository.
- [ ] No open issue says that a deployment lost data or made something wrong.
- [ ] `docs/user/limitations.md` says all that is known not to work.
- [ ] For the first release, no page says that PGDT is not published: `git grep -niE 'published yet|Marketplace yet|to try PGDT before' -- '*.md'` finds the sentences to change, and the steps to install next to them.
- [ ] Someone deployed to a copy of a real database, read the script first, and agreed with it.
- [ ] The [list of the owner](#what-only-the-owner-can-do) is done.

The owner decides.

## Cut a release

1. On a branch: `node eng/set-version.mjs 1.2.0`, then `(cd actions && npm ci && npm run bundle)`.
2. In `CHANGELOG.md`, rename `[Unreleased]` to `[1.2.0] - <date>`, and add an empty `[Unreleased]` above. This text becomes the notes of the release.
3. Merge the pull request when CI is green. For a big release, run **Release** by hand on `main` and try its artifacts, with the manual lists of [VS Code](vscode-manual-test.md) and [Visual Studio](visual-studio-manual-test.md).
4. When the CI of `main` is green: `git tag v1.2.0 && git push origin v1.2.0`. The workflow refuses another commit. Someone approves the environment `release`.
5. Check: `dotnet tool install --global PGDT.Tool` on a clean machine, then [Getting started](../user/getting-started.md).
6. [Publish the extension of Visual Studio](#publish-the-extension-of-visual-studio).
7. On a branch: `node eng/set-version.mjs 1.3.0-dev`.

A version such as `1.2.0-rc.1` goes to nuget.org and to a GitHub prerelease. The marketplaces have no such versions, and `v1` does not move. The workflow still checks that the marketplaces accept it, so a prerelease is the rehearsal of a final version.

## Publish the extension of Visual Studio

By hand: the program that does it (`VsixPublisher.exe`) only takes a token, and the Marketplace retires the global ones. Only for a final version. It takes five minutes.

1. On the page of the [GitHub release](https://github.com/mgrosperrin/pgdt/releases), under **Assets**, download `pgdt-visual-studio.vsix`.
2. Open the [page of the publisher](https://marketplace.visualstudio.com/manage/publishers/mgrosperrin) and sign in.
3. The first time: **New extension**, **Visual Studio**. Then: the menu **...** of **PostgreSQL Data Tools (PGDT)**, **Edit**.
4. Drop the file where the page asks it, then **Continue**. The page reads the name, the version and the description in the file.
5. The first time, write what the page asks: the internal name `pgdt`, the overview (the text of [this page](../../extensions/visualstudio/README.md)), the type **Tools**, the categories **Coding** and **Data**, the tags `postgresql`, `sql`, `database`, the price **Free**, and the source code `https://github.com/mgrosperrin/pgdt`.
6. **Save & Upload**. The Marketplace checks the file for a few minutes. When the state is **Unpublished**, open the menu **...** and choose **Make Public**.
7. Check: in Visual Studio, **Extensions**, **Manage Extensions**, look for `PGDT`, and install it.

## When something is wrong

- **A step of the publication failed.** Correct the cause and run the failed job again: what is already published is skipped. The GitHub release stays a draft until the end. A missing secret, publisher or Trusted Publishing policy stops the job before it publishes anything.
- **A bad version is published.** Nobody can replace it. Publish a corrected one, then unlist the bad one: **Unlist** on nuget.org (the package stays for those who have it), and on the [page of the publisher](https://marketplace.visualstudio.com/manage/publishers/), **More Actions**, **Reports**, **Manage**, **Delete this version**. Move `v1` back with `git tag --force v1 v1.1.0 && git push --force origin v1`.
- **It leaks a secret.** Revoke the secret first.

## What only the owner can do

- [x] nuget.org: an account, and a [trusted publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing) policy for this repository, the workflow `release.yml` and the environment `release`. There is no key to keep. Ask for the prefix `PGDT.`.
- [x] Visual Studio Marketplace, for VS Code and Azure DevOps: the publisher `mgrosperrin`, its name in `extensions/vscode/package.json` and in `integrations/azure-pipelines/vss-extension.json`, and a [Trusted Publishing](https://code.visualstudio.com/api/working-with-extensions/publishing-extension) policy of this publisher for this repository, the workflow `release.yml` and the environment `release`. There is no token to keep: Azure DevOps retires the tokens that the Marketplace accepts on 27 January 2027.
- [x] Open VSX: an account that signed the publisher agreement, and a token in the secret `OVSX_PAT`. The workflow makes the namespace, with the name of the publisher. Open VSX has trusted publishing too, but only for an extension that is already there: after the first release, it can replace the token.
- [ ] GitHub: the environment `release`, with people who approve and only tags `v*`; the secret above in this environment; the variables `NUGET_USER` and, last, `PGDT_PUBLISH`.
- [x] GitHub: private vulnerability reporting, in **Settings**, **Advanced Security**. `SECURITY.md` needs it. Secret scanning and push protection are in the same page.
- [x] GitHub Pages: in **Settings**, **Pages**, the source **GitHub Actions**, then the variable `PGDT_PAGES` with the value `true`.
- [ ] Optional: a repository for the [GitHub Marketplace](ci-integrations.md), and certificates to sign packages.
