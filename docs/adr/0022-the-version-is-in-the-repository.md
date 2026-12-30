# 0022: The version is in the repository, not in the history

Status: accepted

## Context

The plan proposed a tool that computes the version from the tags of Git, such as MinVer or Nerdbank.GitVersioning. Most of what PGDT publishes is made by a build, where this works. The GitHub Actions are not: `uses: mgrosperrin/pgdt/actions/build@v1` runs the files of the commit that has the tag. Their bundle says which version of `pgdt` to install, so the version must be in the commit before the tag exists. The samples and the tutorial name a version of the SDK for the same reason.

## Decision

`eng/set-version.mjs <version>` writes the version in every file that has one. A commit has it, and the tag `v<version>` comes after. `eng/release.sh` refuses a tag that is not the version of the files, and a test checks that they agree.

## Consequences

- A version is a pull request that someone reviews, with the change log.
- A build of `main` between two releases has the version of the next one with `-dev`: it is not unique, and nobody publishes it.
- A file with a version that the script does not know is a mistake that only a reader finds: add it to the list of the script.
