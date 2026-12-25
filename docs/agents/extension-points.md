# Extension points

How to add an element kind, a Diagnostic, an option or a Message. All four are found by scanning assemblies: there is no list to edit, so parallel slices do not touch the same file.

Working examples: `SchemaKind` and `ExtensionKind` in `src/PGDT.Elements`, and for what they do not use, the toy kinds in `tests/PGDT.TestKit/ToyKinds` and `tests/PGDT.Core.Tests/ElementKindTests.cs`.

## Add an element kind

1. **Create a class** that implements `IElementKind`, without state, with a constructor without parameters.
   - `Id` is stable: Packages store it.
   - `NameScope` is the set of names it shares with other kinds. Tables, views, indexes and sequences share one, because PostgreSQL refuses a view with the name of a table.
   - `GetOtherNames` gives the names that an element takes besides its own, such as the one of the index of a primary key. Give `IsExclusive: false` for a name that only the generated names avoid, and `IsOwnName` when statements use this name for the element itself, as `COMMENT ON INDEX app.i` does for the index `app.t.i`. `IsReference` is for a name that means the element in another set of names: a table is also a type.
   - `ParentKinds` lists what can contain it: a table for a column, a table or a view for a trigger.
2. **Declare the properties** as `public static readonly` fields, and return them in `Properties`:

   ```csharp
   public static readonly ElementProperty<bool> IsNotNull =
       ElementProperty.Flag("isNotNull", TableMessages.TablePropertyNotNull());
   ```

   Choose the comparison (`Exact`, `IgnoreCase`, `UnorderedSet`, `TypeName`, `Expression`, `NotCompared`; see [comparison.md](comparison.md#compare-a-property)), and `PropertyAbsence.Unmanaged` when a project that says nothing accepts whatever the Target has, as for an owner.
3. **Implement the capabilities it needs**, in the order in which they run:

   | Interface | Does |
   |---|---|
   | `IStatementBinder` | Turns a statement into elements, or into additions to an element that another statement creates |
   | `ISignatureResolver` | For ids with a signature: writes its types in the one canonical way (`ResolveSignature`), and with new names after a rename (`RenameInSignature`) |
   | `INameGenerator` | Names an element that the script does not name, as PostgreSQL would |
   | `ITemplateExpander` | Makes parts of an element from others: `CREATE TABLE a (LIKE b)`, the columns of a view. `MustExpand` says that it needs this without naming any other |
   | `IImplicitElementSource` | Gives the elements PostgreSQL creates along with this one |
   | `IReferenceResolver` | Finds what the names mean, sets reference properties and adds dependencies |
   | `IElementValidator` | Checks the other rules |
   | `ICatalogReader` | Reads the same elements from a live database ([database-reader.md](database-reader.md)) |
   | `IPropertyComparer` | Compares some properties in its own way; return `null` for the others |
   | `IRiskAssessor` | Says what can go wrong with a `Difference`, for reports |
   | `IComparisonGuard` | Reports what is wrong between two elements although no `Difference` shows it |
   | `IElementPlanner` | Turns a `Difference` into `Operation`s: SQL, description, phase, Data loss, locks ([deployment.md](deployment.md#what-an-operation-says)) |

4. **Write its messages** in a `<Family>Messages.resx` next to the class: display name, one entry per property, descriptions of operations ([localization.md](localization.md)).
5. **Write its page** in `docs/user/objects` and return it in `DocumentationPage`. A test fails when it is missing. Decisions that the next agent needs go to `docs/agents/element-kinds/`.
6. **Add convergence cases** in `tests/PGDT.Convergence.Tests`: `Cases` for what exists, `Mutations` for each change ([comparison.md](comparison.md#convergence)). Add a snapshot of its scripts to `ElementKindScriptTests`.
7. **Add a template** to `src/PGDT.Templates/templates` ([sdk-and-package.md](sdk-and-package.md#templates)).

### Bind a statement

A binder sees one statement, and other files may not be read yet. So it never decides what a name refers to.

| The statement | Call |
|---|---|
| Creates a top-level element: `CREATE TABLE t` | `Define(id, span)`, with `QualifyNew` for the schema |
| Creates a part of that element: its columns | `DefineChild(parent, id, span)` |
| Creates a part of an element from another statement: `CREATE TRIGGER tr ON t` | `DefineChild(target, kind, name, span)` |
| Completes an element from another statement: `COMMENT ON`, `GRANT`, `OWNER TO` | `Supplement(target, span)`. Set only what the statement says: a default value or an empty comment counts as said, and conflicts with another statement that says something else |

A target is a name in a `NameScope`, as written: `t` can be a table or a view, in any schema of the search path. It is resolved when all statements are read, and one that means nothing is an error. Set its `Kind` when the statement only accepts one kind, as `COMMENT ON TABLE` does. An element without a name gets a provisional one that is unique in the statement, and `IsNameGenerated`.

`ALTER TABLE` has one `StatementShape` for each command, so that several kinds and facets can each read theirs. A shape that nobody reads is reported. [compiler.md](compiler.md) tells which statements no kind may read.

### Rules that are easy to miss

- **Resolving, validating and planning reach children by themselves.** Do not walk through them: a kind does not know all kinds of children it can have.
- **A child says how it is planned with its parent**: `IsCreatedWithParent` for a column, `IsDroppedWithParent` returning `false` for a foreign key. `PlanCreatedWithParent` gives what the statement of the parent cannot say, such as the comment of a column.
- **An element that cannot change in place** gives a `Drop` and a `Create` operation, with a `Reason`. Its children and facets are then created again without your help. What depends on it is the work of the [planner](deployment.md#the-planner).
- **An element that holds data and cannot change in place**, such as a type, implements `MustReplace` and `SetAside` instead: the [planner](deployment.md#the-planner) puts the new version next to the old one.
- **Read what to create from `difference.Source`, never from the Model.** It also has the current value of each unmanaged property that the project does not specify, so that nothing is lost when the element is created again.
- **Renames come first.** Implement `IElementRenamer` with the SQL of the rename and of the move, and `INameRewriter` when a property has names inside a text, with `ReadTexts` when PostgreSQL keeps this text as it is ([ADR 0016](../adr/0016-renames-come-first-and-one-at-a-time.md)). In a plan, every other name is already the new one, in all phases but `First`. `RenameTests` in the convergence tests needs a line for each kind.
- **Cycles.** Mark a dependency `isBreakable` only if the kind really creates the dependent first and completes it later: a foreign key in the phase `References`, or a sequence `OWNED BY` a column whose default uses it.
- **An owner and privileges** need a line in `SecuredKind`, and the catalog of the kind in `owners.sql` and `privileges.sql`: see [security.md](element-kinds/security.md).
- **Something that is not an object**, such as default privileges, implements `IsObject`, `HasSeveralDefinitions`, `CountsAlone` and `AffectsNewElements`.
- **What every new database has**, such as `public`, is told by `IsInNewDatabase`. A project that does not mention it does not drop it. `IsAsCreated` tells whether it is still as PostgreSQL makes it: override it when the kind gets a property that a person can change on such an element.
- **`SchemaOf`** gives the schema that `--include-schemas` filters on. The default is right for a top-level element with a qualified name.
- **Signatures** must be the same text from the binder (after `ISignatureResolver`) and from the catalog reader: ids are compared as text.
- **The Target has the names of the Source** when values are compared, inside expressions and types too. Do not look for the old ones.
- **Names are stored without quotes**, as the server stores them. Write them in SQL with `QualifiedName.ToSql()` or `SqlIdentifier.Quote`, and nothing else.
- **The schema of a top-level element is checked for you**: the facet `SchemaMembership` applies to every kind without a parent. A statement with a list of options calls `StatementOptions`, which reports an option written twice.
- **A resolver sees other elements only through its context**, and does not use their `Origin`: [compiler.md](compiler.md#what-makes-it-incremental).
- **What a context lacks** may be a service: `context.Services.Get<T>()`. Add one there rather than a parameter to the contract.

## Add properties to other kinds

An `IElementFacet` adds properties to all the kinds it chooses: an owner, privileges, row-level security. It implements the same capabilities as a kind (`IStatementBinder`, `ICatalogReader`, `IPropertyComparer`, `IElementPlanner`...), for its own properties only. The kinds do not change. `ToyOwnerFacet` is an example.

## Add a Diagnostic

1. Pick the next free code in the range of its category ([conventions.md](conventions.md)).
2. Declare it: `public static readonly DiagnosticDescriptor NameTooLong = new("PGDT2001", DiagnosticSeverity.Error);`
3. Add its message to the nearest `*Messages.resx`, with **the code as ID**.
4. Write `docs/user/diagnostics/PGDT2001.md` (copy an existing page) and add it to `index.md`.
5. Report it: `diagnostics.Add(new(NameTooLong, location, CoreMessages.PGDT2001(name, ...)))`.

Tests fail when the code is used twice, or when its message or its page is missing.

## Add an option

Declare it as a `public static readonly` field, in the project that uses it:

```csharp
public static readonly OptionDefinition<int> LockTimeout =
    OptionDefinition.Number("lockTimeout", OptionScope.Deployment, DeployMessages.OptionLockTimeout(), defaultValue: 30);
```

`OptionRegistry` finds it. Its name serves the Publish profile (`lockTimeout`) and the command line (`--lock-timeout`), so it is stable. Read it with `options.Get(LockTimeout)`. An option of scope `Comparison` that ignores properties is `OptionDefinition.Ignore(...)`: nothing else is needed. Then add it to `docs/schemas/publish-profile.schema.json` and to `docs/user/reference/publish-profile.md`: a test fails until both have it. Settings of the project itself (`ProjectOptions`) are plain properties.

## Add a preflight check

See [deployment.md](deployment.md#preflight-checks).

## Add a Message

See [localization.md](localization.md).
