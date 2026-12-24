// Writes the templates of dotnet new from the catalog (docs/agents/sdk-and-package.md).
// Usage: PGDT.Templates <catalog folder> <output folder> <version of the SDK>
using PGDT.Templates;

DotNetNewGenerator.Write(TemplateCatalog.Read(args[0]), args[1], sdkVersion: args[2]);
