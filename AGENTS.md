## Agent skills

### Issue tracker

Issues are tracked in GitHub Issues (mgrosperrin/pgdt) via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

Default vocabulary: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one `GLOSSARY.md` + `docs/adr/` at the repo root. See `docs/agents/domain.md`.

### Git history

Never run `git merge`, and never make a merge commit. When a branch is behind `main` or in conflict with it: squash the commits of the branch into one, rebase it on `origin/main`, and push it with `--force-with-lease`.

### Language and user-facing text

Everything people write is English: code, comments, docs, commits, issues. Before adding or changing any text a tool shows to a user (Diagnostic wording, command output, IDE or CI labels), read `docs/adr/0010-user-facing-text-is-localizable.md`: such text is a localizable Message, never a hard-coded sentence.

### Implementation plan

Read `docs/plan/00-overview.md` before starting any numbered step `docs/plan/NN-*.md`; it holds the decisions, architecture and rules every step follows.

### Working on the code

- `docs/agents/conventions.md`: rules C1 to C13 for every change, and what the build does not catch. Read it before writing code or opening a pull request.
- `docs/agents/build-and-run.md`: toolchain, commands, CI workflows and their gotchas. Read it before building, or when a build or CI run fails.
- `docs/agents/testing.md`: test layers, the PostgreSQL fixture and snapshots. Read it before writing or changing a test.
- `docs/agents/architecture.md`: the map of projects. Read it to find where code belongs.
- `docs/agents/parsing.md`: SQL parsing, offsets, PL/pgSQL, deparse and their traps. Read it before using a parse tree or a source position.
- `docs/agents/compiler.md`: phases from scripts to Model, what keeps them incremental, statement rules, the build manifest and exit codes. Read it before changing `PGDT.Compilation` or `PGDT.Cli`, or writing a binder or a resolver.
- `docs/agents/sdk-and-package.md`: the Package format, references between projects, the MSBuild SDK and the templates. Read it before changing `PGDT.Package`, `PGDT.Sdk`, `PGDT.Build` or `templates/`.
- `docs/agents/cli.md`: the contract of the command line, how to add a command, partial deployment. Read it before changing `PGDT.Cli`, and before writing something that runs `pgdt`.
- `docs/agents/element-kinds/`: decisions of each family of element kinds. Read the page of a family before changing it.
- `docs/agents/catalog-packs.md`: what PGDT knows of PostgreSQL and of extensions, how to look a name up, how to generate the packs. Read it before using `ICatalog`.
- `docs/agents/database-reader.md`: how a live database becomes a Model, and how to write the queries of a kind. Read it before changing `PGDT.Database` or writing an `ICatalogReader`.
- `docs/agents/comparison.md`: how two Models are compared, normalizers, Unverifiable, and how to add convergence cases. Read it before changing `PGDT.Comparison`, or adding a property or an element kind.
- `docs/agents/deployment.md`: the planner, what an operation says, scripts, preflight checks and the executor. Read it before changing `PGDT.Deployment` or writing an `IElementPlanner`.
- `docs/agents/vscode-extension.md`: the VS Code extension, its tests in a real VS Code and its packages. Read it before changing `extensions/vscode`.
- `docs/agents/visual-studio-extension.md`: the Visual Studio extension, its project system, the experimental instance and its tests. Read it before changing `extensions/visualstudio` or `src/PGDT.Sdk/Sdk/VisualStudio`.
- `docs/agents/language-server.md`: the language server, how to add a feature, and the protocol that the extensions use. Read it before changing `PGDT.LanguageServer` or an extension that talks to it.
- `docs/agents/extension-points.md`: how to add an element kind, a Diagnostic, an option or a Message.
- `docs/agents/import.md`: how scripts are written from a Model, and how an update changes a project. Read it before changing `PGDT.Import`, and when an import test fails for a new element kind.
- `docs/agents/ci-integrations.md`: the GitHub Actions (`actions/`) and the Azure Pipelines tasks (`integrations/`), how to test and bundle them. Read it before changing them, or a part of the command line that they use.
- `docs/agents/release.md`: versions, what a release publishes and how to cut one. Read it before changing a version or `eng/release.sh`.
- `docs/agents/localization.md`: how to write text that users see, and the pseudo-locale. Read it before adding a Message.
