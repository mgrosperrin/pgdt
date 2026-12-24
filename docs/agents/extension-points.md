# Extension points

How to add an element kind, a Diagnostic, an option or a Message. All four are found by scanning assemblies: there is no list to edit, so parallel slices do not touch the same file.

Working examples of everything below: the toy kinds in `tests/PGDT.TestKit/ToyKinds` (a table with columns, foreign keys and an implicit sequence; a routine with overloads) and `tests/PGDT.Core.Tests/ElementKindTests.cs`.

## Add an element kind

1. **Create a class** that implements `IElementKind`, without state, with a constructor without parameters. Its `Id` is stable: Packages store it. Set `ParentKind` for a part of another element (a column of a table).
2. **Declare the properties** as `public static readonly` fields, and return them in `Properties`:

   ```csharp
   public static readonly ElementProperty<bool> IsNotNull =
       ElementProperty.Flag("isNotNull", TableMessages.TablePropertyNotNull());
   ```

   Choose the comparison (`Exact`, `IgnoreCase`, `UnorderedSet`, `Expression`, `NotCompared`), and `PropertyAbsence.Unmanaged` when a project that says nothing accepts whatever the Target has, as for an owner.
3. **Implement the capabilities it needs**, in the order in which they run:

   | Interface | Does |
   |---|---|
   | `IStatementBinder` | Turns a statement into elements (`Define`, `DefineChild`), or completes an element that another statement creates (`Supplement`) |
   | `IImplicitElementSource` | Gives the elements PostgreSQL creates along with this one |
   | `IReferenceResolver` | Finds what the names mean, sets reference properties and adds dependencies |
   | `IElementValidator` | Checks the other rules |
   | `ICatalogReader` | Reads the same elements from a live database, with one `CatalogQuery` per range of versions if needed |
   | `IPropertyComparer` | Compares some properties in its own way; return `null` for the others |
   | `IElementPlanner` | Turns a `Difference` into `Operation`s: SQL, description, phase, Data loss, locks |
   | `IItemTemplateSource` | Offers files to start from |

4. **Write its messages** in a `<Family>Messages.resx` next to the class: display name, one entry per property, descriptions of operations ([localization.md](localization.md)).
5. **Write its page** in `docs/user` and return it in `DocumentationPage`. A test fails when it is missing.

Rules that are easy to miss:

- **Binding sees one statement.** Other files may not be read yet. A name without a schema that refers to something else stays as written until `IReferenceResolver`; a name that the statement *creates* goes through `context.QualifyNew`.
- **A parent handles its children** when it binds, resolves and validates. When it plans, it calls `context.Plan(child)` for the children it does not write inside its own statement.
- **An element that cannot change in place** gives a `Drop` and a `Create` operation, with a `Reason`. The planner takes care of what depends on it.
- **Cycles.** Mark a dependency `isBreakable` only if the kind really creates the dependent first and completes it later, as a foreign key in the phase `Late`.
- **Signatures** must be written in one canonical way, by the binder and by the catalog reader: ids are compared as text.
- **Names are stored without quotes**, as the server stores them. Write them in SQL with `QualifiedName.ToSql()` or `SqlIdentifier.Quote`, and nothing else.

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

`OptionRegistry` finds it. Its name serves the Publish profile (`lockTimeout`) and the command line (`--lock-timeout`), so it is stable. Read it with `options.Get(LockTimeout)`. Settings of the project itself (`ProjectOptions`) are plain properties.

## Add a Message

See [localization.md](localization.md).
