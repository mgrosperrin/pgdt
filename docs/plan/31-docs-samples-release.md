# 31: Docs, samples and release

Depends on: 01, then progressively (best finished after 21, 24, 26–30, 20) · Unblocks: public release · Size: L

## Goal

Make PGDT adoptable and releasable: a coherent public documentation set, samples, and a release pipeline that publishes every artifact from one tag. Publishing needs the owner's accounts (section 10 of the overview); this step prepares everything and runs in dry-run mode until the owner enables it.

## Read first

`docs/plan/00-overview.md` (sections 8 and 10), `docs/user/index.md` and everything under `docs/user/`, `docs/agents/build-and-run.md`.

## Requirements

**Documentation.** Turn the pages written step by step into one navigable set: a rewritten `docs/user/index.md`, a 15-minute `getting-started.md` tutorial that goes from `dotnet new` to a published change, `concepts.md`, `limitations.md` consolidated and honest (supported syntax, what is Unverifiable, PL/pgSQL analysis limits, PostgreSQL 19 grammar note, unsupported families with their Diagnostic codes), a diagnostics index generated from the registry, a migration guide for teams starting from an existing database (import, then iterate), a FAQ, and a short architecture overview for contributors. Choose a documentation host (GitHub Pages with a static site generator is the default; decide with a one-paragraph justification) and publish from CI. Check every internal link and code sample in CI (samples compile and run). The documentation is English only (decision U8). Finalize `docs/agents/localization.md` so the later localization phase can start from it: for each surface, the English source, its native translation mechanism and the work left to do.

**Samples** under `samples/`: a small single-schema project, a multi-schema project with references and a refactorlog, a project using an extension pack, a shell-and-plugins set (a shell, two plugins and a composition project that merges them, restored from a local NuGet feed, step 20), and a sample CI setup for each of Azure Pipelines and GitHub Actions. Each builds in CI.

**Release pipeline** (`.github/workflows/release.yml`, triggered by a version tag, with a dry-run mode that stops before publishing): versioning with a git-based tool (Nerdbank.GitVersioning or MinVer; pick one and record why), reproducible builds, then: NuGet packages (`PGDT.Sdk`, `PGDT.Tool`, `PGDT.Templates`, and any library the owner wants public) pushed with trusted publishing or an API key; self-contained CLI builds attached to a GitHub Release with checksums; the VS Code extension per platform to the VS Code Marketplace and Open VSX; the VSIX to the Visual Studio Marketplace; the Azure DevOps extension with `tfx`; GitHub Actions tag move and the mirror procedure of step 30. Add an SBOM (CycloneDX), build provenance attestations, and, if the owner provides certificates, signing of packages and the VSIX. Release notes generated from `CHANGELOG.md`.

**Repository hygiene**: `LICENSE` check, `THIRD-PARTY-NOTICES.md` audited against actual dependencies by a CI check, `SECURITY.md` with a disclosure process, issue forms, labels matching `docs/agents/triage-labels.md`, roadmap section in the README.

## Acceptance

A dry-run release from a test tag builds and validates every artifact (package contents, VSIX manifests, checksums, SBOM) without publishing; the documentation site builds with no broken links; samples build in CI on Windows and Linux; the notices check fails when a dependency lacks an entry (demonstrated).

## Documentation

This step *is* documentation: finalize `docs/user/` and `docs/agents/release.md` (how to cut a release, which secrets are needed and where, how to roll back, owner-only actions as a checklist), and `README.md` (installation of each component).

## Hand-off

Produces: the documentation set, samples, the release pipeline in dry-run state. The owner enables publishing by adding secrets and flipping the documented switch.
