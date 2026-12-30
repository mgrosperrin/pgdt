# Architecture

What exists today. The target layout and the reasons behind it are in `docs/plan/00-overview.md` (sections 4 and 5). Each step adds its projects here when they land.

| Path | Holds |
|---|---|
| `src/PGDT.Text` | Source text, spans, lines, UTF-8 offsets; no dependency |
| `src/PGDT.Parsing` | `ISqlParser` over libpg_query: statements, tokens, splitter, PL/pgSQL, deparse ([parsing.md](parsing.md)) |
| `src/PGDT.Core` | Model, names, dependency graph, Diagnostics, messages, options, element-kind contract (below) |
| `src/PGDT.Catalogs` | What exists in PostgreSQL and its extensions: Catalog packs and `ICatalog` ([catalog-packs.md](catalog-packs.md)) |
| `src/PGDT.Compilation` | Scripts to Model: `ProjectCompilation`, its incremental phases, the build manifest ([compiler.md](compiler.md)) |
| `src/PGDT.Package` | Reads and writes Packages, `.pgpac` ([sdk-and-package.md](sdk-and-package.md)) |
| `src/PGDT.Sdk`, `src/PGDT.Build` | The MSBuild SDK of `.pgproj` files, and its tasks ([sdk-and-package.md](sdk-and-package.md#the-sdk)) |
| `src/PGDT.Templates` | The template catalog, and the templates of `dotnet new` made from it ([sdk-and-package.md](sdk-and-package.md#templates)) |
| `src/PGDT.Database` | Connects to PostgreSQL and reads a database into a Model ([database-reader.md](database-reader.md)) |
| `src/PGDT.Comparison` | Compares two Models, and writes the result ([comparison.md](comparison.md)) |
| `src/PGDT.Deployment` | Plans, writes, checks and runs a deployment ([deployment.md](deployment.md)) |
| `src/PGDT.Refactoring` | Changes a name in the scripts of a project ([compiler.md](compiler.md#the-edit-engine)) |
| `src/PGDT.Elements` | The element kinds, one folder per family ([element-kinds/](element-kinds/)) |
| `src/PGDT.Cli` | The program `pgdt`, the only one that writes to the console |
| `src/PGDT.Import` | Writes the scripts of a project from a Model, and changes them ([import.md](import.md)) |
| `src/PGDT.LanguageServer` | The language server of Visual Studio and VS Code ([language-server.md](language-server.md)) |
| `extensions/vscode` | The VS Code extension, a client of this server ([vscode-extension.md](vscode-extension.md)) |
| `extensions/visualstudio` | The Visual Studio extension: project system, templates, a client of this server, and windows that run `pgdt` ([visual-studio-extension.md](visual-studio-extension.md)) |
| `src/PGDT.Messages.Generator` | Source generator: one method per entry of the `*Messages.resx` catalogs ([localization.md](localization.md)) |
| `tests/PGDT.TestKit` | PostgreSQL fixture, version selection, snapshots, test categories, toy element kinds ([testing.md](testing.md)) |
| `tests/PGDT.Convergence.Tests` | Projects that must give the same Model once they are in a database ([comparison.md](comparison.md#convergence)) |
| `tests/Shared` | Source files compiled into every test project |
| `tests/PGDT.Benchmarks` | Benchmarks, run by hand |
| `tools/PGDT.CatalogGen` | Writes the Catalog packs, run by hand |
| `actions`, `integrations` | What runs `pgdt` in a CI system, in TypeScript ([ci-integrations.md](ci-integrations.md)) |
| `eng/` | Build scripts and the banned-API lists |

## PGDT.Core

| Namespace | Holds |
|---|---|
| `Modeling` | `Model`, `Element`, `ElementId`, `ElementProperty`, `DependencyGraph`, and their JSON form |
| `Diagnostics` | `Diagnostic`, its descriptors, severities and formatters |
| `Messages` | `Message` and the catalog that words it ([localization.md](localization.md)) |
| `Options` | Project options, and the definitions of comparison and deployment options |
| `Kinds` | The contract of element kinds ([extension-points.md](extension-points.md)) |

**The Model** is immutable and has no code of its own per kind: an `Element` is an id, described properties, children and a comment ([ADR 0012](../adr/0012-elements-are-property-bags.md)). It does not depend on the order of files or statements. Two Models are equal when they describe the same structure; where it was written does not count. A `ModelBuilder` makes a Model or a changed copy.

**Element kinds** know PostgreSQL; everything around them is generic. A **facet** adds the same properties to several kinds, such as an owner. The phases call them in this order:

```mermaid
flowchart LR
  S[Definition scripts] --> B[bind] --> A[assemble: targets, signatures, generated names] --> I[implicit elements] --> R[resolve] --> V[validate] --> M1[Source Model]
  D[(Live database)] --> C[read the catalog] --> M2[Target Model]
  M1 --> X[compare]
  M2 --> X
  X --> P[plan] --> O[Operations]
```

`PGDT.Compilation` runs the first line, `PGDT.Database` the second one, `PGDT.Comparison` compares and `PGDT.Deployment` plans.

**Dependencies** are edges from an element to one it needs. `DependencyGraph.Order` gives a creation order that depends only on the graph. In a cycle, the order breaks as few dependencies as it can: soft ones (a table in a PL/pgSQL body) rather than breakable ones (foreign keys). A cycle of other dependencies is reported with its members. Dependencies may point to an element that the Model does not have, such as a built-in type.
