# Package format

A build produces a **package**: one file with the extension `.pgpac`. It carries the structure that your scripts describe, so that a deployment needs nothing else. This page describes format version 1, for people who read packages with their own tools.

A package is a zip file:

| Entry | Holds | Schema |
|---|---|---|
| `manifest.json` | Name, version, PostgreSQL version, and the hash of every other entry | [package-manifest](../../schemas/package-manifest.schema.json) |
| `model.json` | The model: every object, its properties and what it needs | [model](../../schemas/model.schema.json) |
| `references.json` | The extensions and the packages that the project references. `nuGetId`: the NuGet package that contained it. `requiredBy`: another reference needs it, and the project does not reference it itself | [package-references](../../schemas/package-references.schema.json) |
| `refactorlog.json` | The [renamed objects](refactorlog.md) of the project, from all its files | |
| `scripts/` | The definition scripts, as they are in the project | |
| `predeploy/`, `postdeploy/` | The scripts to run before and after a deployment. Their order is in `manifest.json` | |

All JSON is in UTF-8 with line feeds. Scripts keep their own bytes. A script outside the folder of the project has its place under `_parent/` instead of `../`.

**A package contains your scripts.** Whoever has the package can read them, comments included.

## The model

`model.json` has `elements` and `dependencies`. An element has an `id` such as `schema:app`, and only the properties that do not have their default value. In a property, `{"$sql": "..."}` is an SQL text and `{"$ref": "..."}` is the id of another element.

An element with a `provider` belongs to a package that the project references. A deployment of this package does not create it, but the elements that depend on it need it. An element with `impliedBy` is created with another one, as an extension that `CASCADE` installs.

The properties of each kind of element are not part of the promise below: they grow with PGDT.

## Reproducible

The same project built twice with the same version of PGDT gives the same bytes. No date, user or folder is in the file.

Between Windows and Linux, or after an update of .NET, the compression can give other bytes for the same content. To compare two packages, compare their `hashes`. Scripts count as they are on the disk: a file that Git writes with other line endings has another hash.

## Versions of the format

`formatVersion` is in `manifest.json`. PGDT refuses a package with a greater version than the one it knows, and asks for an update ([PGDT3011](../diagnostics/PGDT3011.md)). A later version of PGDT can add members and entries without a new format version: ignore what you do not know.
