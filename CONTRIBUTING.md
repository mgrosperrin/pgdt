# Contributing to PGDT

## Before you start

- Look for an existing [issue](https://github.com/mgrosperrin/pgdt/issues), or open one before a large change.
- Read the [glossary](GLOSSARY.md): code, docs and discussions use its terms.
- Read the [conventions](docs/agents/conventions.md). They apply to people and to coding agents alike.

## Language

Code, comments, documentation, commit messages, issues and pull requests are in English. Text that PGDT shows to its users is also written in English, and must be localizable: it goes in the message catalog, never in a hard-coded sentence (rule C13 and [ADR 0010](docs/adr/0010-user-facing-text-is-localizable.md)).

## Build and test

You need the .NET 11 SDK, and Docker for integration tests. [Build and run](docs/agents/build-and-run.md) has the commands and [testing](docs/agents/testing.md) explains how to write tests.

## Pull requests

- Use [Conventional Commits](https://www.conventionalcommits.org/) (`feat:`, `fix:`, `docs:`...).
- Fill in the pull request template. A change without its documentation is incomplete.
- CI must pass on Windows and Linux, and on PostgreSQL 15 to 19.

By contributing, you agree that your contribution is licensed under the [MIT license](LICENSE) and that you follow the [code of conduct](CODE_OF_CONDUCT.md).
