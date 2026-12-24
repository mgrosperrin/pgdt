# 22: Language server core

Depends on: 06, 10, 20 · Unblocks: 23, 24, 27 · Size: XL

## Goal

One language server, in C#, shared by Visual Studio and VS Code, that keeps a live Model of each open Database project and serves diagnostics and navigation. This step is the core (diagnostics, symbols, definitions, references, hover); step 23 adds completion, rename and code actions.

## Read first

`docs/plan/00-overview.md`, `docs/agents/compiler.md` (the incremental `ProjectCompilation` API is the engine), `docs/agents/sdk-and-package.md`, `docs/agents/extension-points.md`.

## Requirements

**Technology and ADR.** Choose the LSP stack (candidates: `StreamJsonRpc` with `Microsoft.VisualStudio.LanguageServer.Protocol` types; an OmniSharp-based server library) by weighing both IDE clients' needs, maintenance and trimming, and record the choice in a new ADR. The server is a self-contained build per runtime identifier (win-x64, win-arm64, linux-x64, linux-arm64, linux-musl-x64, osx-x64, osx-arm64), stdio transport, no .NET runtime required on the user's machine.

**Project discovery.** For each workspace folder, find `.pgproj` files. Evaluate a project's items and properties through MSBuild itself (`dotnet msbuild -getItem:... -getProperty:...`, cached and invalidated on `.pgproj`, `*.props`, `*.targets` and `global.json` changes) so conditions and imports behave exactly as in a build. Support several projects in one workspace and References between them.

**Document model.** Open documents override disk content (full and incremental sync). Each change goes through `ProjectCompilation.WithChangedFile` with debouncing and cancellation of stale work. Files not belonging to a project are ignored by this server. Definition scripts excluded from the project get no diagnostics.

**Features.** `publishDiagnostics` with code, severity and a `codeDescription` link to `docs/user/diagnostics/PGDT####.md`; document symbols (an outline of the elements in the file); workspace symbols (search any element by name and kind); go to definition (to the element's origin, across files and projects; for built-ins, a hover-style description instead; for elements of a referenced Package, its script opened read-only); find references (from the dependency edges' spans); hover (kind, signature, columns, comment, owning project; for built-ins their signature from the catalog pack); folding ranges for statements and dollar-quoted bodies.

**Custom protocol** (documented, versioned): `pgdt/projects` (list), `pgdt/projectModel` (elements grouped by schema and kind, plus the project's References with their mode, for the IDE project explorer; resolved references, including those restored from NuGet packages, come from the design-time target of step 20), `pgdt/buildStatus`, `pgdt/elementScript` (create-script of an element). Notifications for project reloads.

**Language** (ADR 0010, decision P11). Text the server produces (diagnostic messages, hover text, symbol details, project explorer labels) is rendered for the culture the client sends as `locale` in `initialize` and falls back to English. The incremental `Compilation` caches Messages, never rendered text, so one project can serve two sessions in different languages and a language change needs no recompile. Custom protocol responses carry stable ids (kinds, states) next to the rendered label.

**Robustness and speed.** Startup in under 1 s for an empty workspace; on a synthetic project of 2,000 files and 10,000 elements, initial load under 10 s, and typing in one file yields updated diagnostics within 300 ms (state the measured numbers and the hardware). Crash isolation: an exception in one request does not end the server; logs go to a file and to the client's output channel, never containing secrets.

Out: completion, rename, code actions, formatting (23), any UI.

## Acceptance

An in-memory LSP client harness drives scenario tests for every feature, multi-project workspaces, two sessions in different languages (English and the pseudo-locale) on one project, edits that fix and break references, files added and removed on disk, and cancellation. The performance targets are enforced by a benchmark test with a tolerance. A conformance run with a second client (for example a scripted VS Code-style session) passes.

## Documentation

`docs/agents/language-server.md` (architecture, how a feature is added, the custom protocol), `docs/user/ide/` shared page on editor features (written for users, valid for both IDEs), the new ADR, update `architecture.md` and `AGENTS.md`.

## Hand-off

Produces: the server, its distribution builds, the custom protocol. Steps 24 and 27 are its clients.
