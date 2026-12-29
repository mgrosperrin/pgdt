# PGDT user documentation

PGDT is in early development: no version is released yet. The pages below are added as each feature lands.

- **[Getting started](getting-started.md)**: create a project, build it, and see what the package has
- **[Concepts](concepts.md)**: model, elements, diagnostics
- **Guides**: tasks such as importing a database, publishing from CI, or sharing a package
  - [Writing definition scripts](guides/writing-definition-scripts.md)
  - [Extensions and catalogs](guides/extensions-and-catalogs.md)
  - [Connect to a database](guides/connecting.md)
  - [Compare two structures](guides/comparing.md)
  - [Deploy to a database](guides/deploying.md)
  - [What PGDT checks in functions](guides/function-bodies.md)
  - [Rename an object](guides/renaming.md)
  - [Share a package](guides/packages-and-references.md)
  - [A shell and its plugins](guides/shell-and-plugins.md)
  - [Build problems](guides/build-problems.md)
- **Reference**
  - [Command line](reference/cli.md)
  - [Publish profile](reference/publish-profile.md)
  - [Project file](reference/project-file.md)
  - [Refactorlog](reference/refactorlog.md)
  - [Package format](reference/package-format.md)
  - [Output formats](reference/output-formats.md)
- **Database objects**: supported syntax for each object, how changes are applied, what can lose data
  - [Schemas and extensions](objects/schemas-extensions.md)
  - [Sequences](objects/sequences.md)
  - [Types and domains](objects/types.md)
  - [Tables](objects/tables.md)
  - [Partitions and inheritance](objects/partitioning.md)
  - [Constraints](objects/constraints.md)
  - [Indexes](objects/indexes.md)
  - [Views and materialized views](objects/views.md)
  - [Functions and procedures](objects/routines.md)
  - [Triggers](objects/triggers.md)
  - [Owners, privileges and policies](objects/security.md)
- **[Diagnostics](diagnostics/index.md)**: one page per `PGDT####` code
- **IDEs**: Visual Studio and VS Code
- **[Limitations](limitations.md)**: what PGDT does not handle
