# Package, references and SDK

## The package

`src/PGDT.Package` reads and writes `.pgpac` files. The public description is `docs/user/reference/package-format.md`, with JSON schemas in `docs/schemas/`; `PackageTests` validates a package that has every member against them. **When you add a member to the JSON of the Model or of the Package, add it to the schema**: the test fails if the package of the test has it. Add it there too (`PackageTests.Everything`).

- `PackageWriter.Write` gives the same bytes for the same content: sorted entries, the date 1980-01-01, the platform byte erased. Compressed bytes depend on the version of .NET and on the processor, so compare `hashes` across machines, not files.
- `PackageReader` reads the manifest first, and refuses a greater `formatVersion` before it looks at the rest. Everything that is wrong in the bytes becomes an `InvalidPackageException` with a Message. Unknown members are ignored.
- Change `PackageManifest.CurrentFormatVersion` only when an older reader would be wrong (rule C6).
- Paths never leave the package: `..` becomes `_parent`.
- NJsonSchema, used by the tests, ignores `const`: write `"enum": [1]`.

## References

`ReferenceLoader` turns the references of the build manifest into `ReferencedExtension` and `ReferencedPackage`. `ReferencedPackages` gives their elements to the compiler.

- Only the elements that a package defines itself are visible, not those that it takes from others (ADR 0011). A project that merges a package must therefore reference what this package needs (PGDT3012).
- During a compilation, every part of a referenced element has a `Provider`. The Assembler takes it as it is; no resolver, validator or implicit source runs on it, because its own project did that with its own search path. Its dependencies come from its Model.
- `External`: the `Provider` stays, so `Element.IsDeployed` is false. Nothing can define, complete or extend the element (PGDT3008, PGDT3010).
- `Merge`: the `Provider` is removed from the result. A script can comment on the element or add a child, such as a trigger. The resolvers run on the new child, **but not on a property that a statement adds to an existing part**. If a kind reads a statement that adds a reference to an object, such as `ALTER SEQUENCE ... OWNED BY`, resolve it in the binder or extend `ResolvedElements`.
- The pre- and post-deployment scripts of a merged package are not merged: their order with those of the project would be a guess.
- An extension that a referenced package needs is loaded when PGDT has its pack; otherwise PGDT3015 says that names are not all checked.
