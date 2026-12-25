# PostgreSQL Data Tools

PGDT lets a team describe a PostgreSQL database declaratively as a project of SQL scripts, validate it at build time, package it, compare it with live databases, and deploy the differences. It is inspired by SQL Server Data Tools.

## Language

### Project and build

**Database project**:
A `.pgproj` file together with the definition scripts it includes; the source of truth for the desired structure of one database.
_Avoid_: SQL project, sqlproj, schema project

**Definition script**:
A `.sql` file in a database project that declares elements with `CREATE` statements, as if building an empty database, plus the few supplementary statements (`COMMENT`, `GRANT`, owner) that a `CREATE` cannot express.
_Avoid_: build file, migration, source script

**Element**:
One database object (or one part of one, such as a column) in a Model, identified by its kind, its name and, for routines, its argument types. It is data only: properties, child Elements and a comment.
_Avoid_: object, entity, node

**Element kind**:
A category of Element (schema, table, column, function…): it declares the properties of its Elements, and knows how they are read from scripts and from a live database, compared, and scripted.
_Avoid_: object type, element type

**Model**:
The complete, immutable description of a database structure: a set of Elements and the dependencies between them. It does not depend on how the definition scripts are organised.
_Avoid_: DOM, tree, metadata

**Package**:
A `.pgpac` file produced by building a Database project; it carries the desired Model, the definition scripts, the pre/post-deployment scripts and the refactorlog. It can be distributed inside a NuGet package, which is a different thing and is always called a NuGet package.
_Avoid_: dacpac, artifact, bundle, package (alone, for the NuGet package)

**Pre-deployment script** / **Post-deployment script**:
A hand-written script run before / after the generated changes during a publish.
_Avoid_: seed script, before/after script

**Reference**:
A declared dependency of a Database project on elements it does not define itself: another project, a Package (a file or one inside a NuGet package), or an extension. The referenced elements live in the same database as the project's own.
_Avoid_: import, dependency

**Provided element**:
An element of the Target that belongs to a Package the project references. It is never created, altered or dropped by the project's deployment, and it must exist before the project is deployed.
_Avoid_: external element, dependency object

**Catalog pack**:
A versioned data file describing the built-in objects of one PostgreSQL major version, or of one extension, so that references to them can be validated without a database.
_Avoid_: stub, system dump

**Diagnostic**:
A finding reported while building, comparing or deploying, with a stable `PGDT` code, a severity, a Message, and, when it applies, a location in a definition script.
_Avoid_: error list entry, lint

**Refactorlog**:
A project file recording renames and moves of elements so that a comparison treats them as renames instead of a drop and a create.
_Avoid_: rename map, migration history

### Comparison and deployment

**Source** / **Target**:
In a comparison, the Source is the side holding the desired state (normally a Package) and the Target is the side to be brought in line with it (normally a live database).
_Avoid_: left/right, old/new

**Difference**:
One Create, Drop, Alter or Rename that would bring the Target in line with the Source.
_Avoid_: delta, change

**Deployment plan**:
The ordered set of operations that applies all selected Differences, with their risks.
_Avoid_: migration plan

**Deployment script**:
The SQL text generated from a Deployment plan.
_Avoid_: migration script, patch

**Publish**:
Applying a Deployment plan to a live Target database.
_Avoid_: deploy (as a verb for the whole product), migrate

**Publish profile**:
A `.publish.json` file holding the options and variables of a Publish.
_Avoid_: settings file, config

**Data loss**:
An operation that can destroy stored data, such as dropping a column or narrowing its type; blocked by default.
_Avoid_: destructive change

**Convergence**:
The property that after a Deployment script is applied, comparing again yields no Differences.
_Avoid_: idempotence (reserved for re-running the same script)

**Unverifiable**:
A part of a Model whose equality with its live counterpart cannot be established by comparing the Package with the database catalog; reported, never silently treated as equal or as different.
_Avoid_: ignored, unsupported

### Text shown to people

**User-facing text**:
Any text a PGDT tool presents to a person: Diagnostic wording, command output and help, reports, IDE and CI task labels. It is written in English and is localizable. SQL, codes, option and command names, JSON keys and generated files are not user-facing text.
_Avoid_: string, label, resource

**Message**:
One unit of User-facing text, identified by a stable ID and filled with named values; its wording is chosen only when it is shown, in the viewer's language.
_Avoid_: error text, sentence

### PostgreSQL terms used with a fixed meaning

**Schema**:
A PostgreSQL namespace inside a database. Never used for the structure of a whole database; that is the Model.

**Role reference**:
A role named by a definition script (owner, grantee, policy target). Roles belong to the cluster and are never created or altered by PGDT. The project declares it with a `RoleReference` item.
_Avoid_: user, login

**Privilege**:
What a role can do with an object (`SELECT`, `EXECUTE`), given by `GRANT`. In a Model, the property only has what a new object does not have by itself.
_Avoid_: right, permission, grant (that is the statement)

**Policy**:
A `CREATE POLICY` of a table: which rows a role sees and writes when row level security is enabled.
_Avoid_: rule, filter

**Partitioned table** / **Partition**:
A table with `PARTITION BY`, which has no rows itself, and a table that has some of them (`PARTITION OF`). A partition can be a partitioned table too.
_Avoid_: parent table, child table (these are for `INHERITS`)
