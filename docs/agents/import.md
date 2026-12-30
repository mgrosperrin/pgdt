# Import and update

`src/PGDT.Import` writes scripts. `pgdt import` and `pgdt update-project` are in `PGDT.Cli`, as every command ([cli.md](cli.md)).

## Scripts come from the planner

There is no second generator of SQL. A script is the plan of a Create, with `PlanningContext.IsDefinition` set. A project accepts less than a server ([compiler.md](compiler.md)), so a kind must then put in `CREATE` what a deployment does later with `ALTER`: foreign keys, the owner of a sequence, what a partition says about its columns. `IElementPlanner.IsDefinedWithParent` says that the statement of the parent already has a child.

**A new kind**: `ImportTests` and `UpdateTests` take every case and every mutation of the convergence corpus. When one fails with PGDT1015, the planner of the kind must look at `IsDefinition`. A kind does nothing else, except a folder name in `ImportLayout`.

- `ReadableSql` removes the quotes that a name does not need and lays out queries. It works on tokens, and never changes what a statement means.
- `ProjectWriter.HomeOf` chooses the script of an element: the one of what it goes away with (dependencies of the kind `Automatic`).
- What every database has and nobody changed is left out: `plpgsql`, and `public` with its owner and comment.
- `import` compiles and compares what it wrote. Nothing may be lost without a Diagnostic.

## Updating a project

`ProjectUpdater` gets a project and the Model that it must have. It is `selection.Apply(...).Comparison.Context.Source`: the project with the chosen Differences.

1. **Merge.** Each Alter takes the properties that differ, and only them. The rest stays as the project says it, so that its statements stay equal.
2. **Compare statements.** A *unit* is an element with its own statement. The plans of the element before and after give the statements of each unit. When the definition is the same text, the one in the file does not change, whatever its layout. The others (comments, owners, rights) are replaced together.
3. **Edit.** `CompilationResult.OtherStatements` and `Element.Origin` say which statement is about what. A statement about several elements is removed when one of them needs it, and written again for the others. A `serial` column is spelled out with its sequence when its table is written again.
4. **Again, up to five times.** A partition or a view can differ only once what it comes from is right. A statement with an error is written again from the wanted Model.

The result is in memory until it compiles: there is nothing to restore. What still differs is in `ProjectUpdate.Left`.
