# 26: Visual Studio project system

Depends on: 01 (spike), 06, 20 (Part B) · Unblocks: 27, 28 · Size: XL

## Goal

Make Visual Studio 2026 create, open and manage `.pgproj` projects (ADR 0002). Start with a spike because this is the riskiest part of the plan; the spike half may run as early as wave 2 using a stub SDK.

## Read first

`docs/plan/00-overview.md`, ADR 0002, `docs/agents/sdk-and-package.md`, `docs/agents/extension-points.md`.

## Part A: the spike (deliver an ADR before Part B)

Answer with a working prototype, not documentation reading:

1. **Project type.** Can a VSIX register the `.pgproj` extension with a project type backed by the Common Project System (CPS), so that Solution Explorer, the Add New Item dialog, Build, Rebuild, Clean, project properties and file operations work with the SDK-style project of step 06? Record the registration mechanism (project type GUID, project factory, capabilities) and the minimum code.
2. **Extension model.** Choose between the in-process VSSDK model (needed for the project system) and the out-of-process `VisualStudio.Extensibility` model for UI and language features, or a mix. State what each supports for project types, templates, language clients, tool windows and options pages in VS 2026. Verify the SDK-style VSIX project support reported for Visual Studio 18.5 and later.
3. **Automation.** Evaluate `Microsoft.VisualStudio.Extensibility.Testing` (integration tests that launch VS in the experimental instance) for headless-capable verification on the owner's machine and CI; record what can and cannot be automated.
4. **Fallback.** If a dedicated project type is unworkable, demonstrate the `.csproj` fallback of ADR 0002 working with the same SDK, and propose the superseding ADR.
5. **NuGet.** Does the project type offer Visual Studio's NuGet package manager and a References node (through project capabilities such as `PackageReferences`) for the `PackageReference` items of step 20? Record what works as is and what needs custom UI.

Write the ADR (accepted, or proposing the fallback) with the evidence.

## Part B: implementation

- VSIX project (SDK-style), targeting Visual Studio 2026 (version range 18.x) on x64 and arm64, installable per user.
- Project type registration for `.pgproj`; project capabilities that give Solution Explorer folders and `.sql` files, drag and drop, rename and delete on disk; the PGDT icon set.
- **Project templates and item templates** generated from the template catalog of step 06 into `.vstemplate` packages (single source of truth), grouped by kind in the Add New Item dialog; `dotnet new` templates stay available.
- **Project properties page** (target PostgreSQL version, default schema, search path, diagnostic controls) backed by the SDK's properties, and the `RoleReference` / `ExtensionReference` / reference items editable from Solution Explorer where practical.
- **References**: a References node in Solution Explorer for package, project and Package-file references, showing mode, with Add Reference (NuGet package manager where the spike allows it).
- **Build**: Build, Rebuild and Clean use the SDK targets; MSBuild diagnostics (`PGDT####`) fill the Error List with working double-click navigation; incremental behaviour matches the command line.
- **Localizable text** (ADR 0010; English is the only shipped language): menu and command text (`.vsct`), the package's display strings (`VSPackage.resx`), the properties page and every dialog take their strings from resources, never from inline literals in XAML or code; the item and project templates carry their names and descriptions through the resource references that `.vstemplate` supports, generated from the catalog's English text.
- Document the experimental-instance workflow for developers, and the `msbuild.exe` path VS uses to run the SDK (the compiler runs out of process per ADR 0007).

Out: language features (27), compare and publish UI (28).

## Acceptance

Part A's ADR exists and was reviewed by the owner before Part B started. Part B: integration tests (if feasible per the spike) or the manual checklist `docs/agents/visual-studio-manual-test.md` for creating, opening, building, adding items, renaming, and reopening a solution with two projects and a reference; the owner runs the checklist on VS 2026 and records the result in the PR.

## Documentation

`docs/user/ide/visual-studio.md` (install, create, build, project properties), `docs/agents/visual-studio-extension.md` (architecture, experimental instance, templates, tests), the Visual Studio section of `docs/agents/localization.md`, the ADR, update `AGENTS.md`.

## Hand-off

Produces: the VSIX skeleton, the project system, templates, build integration, the integration-test approach. Steps 27 and 28 add to the same VSIX.
