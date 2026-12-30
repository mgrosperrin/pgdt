// Writes the templates of an IDE from the catalog (docs/agents/sdk-and-package.md).
// Usage: PGDT.Templates <catalog folder> <output folder> <version of the SDK>
//        PGDT.Templates <catalog folder> <output folder> <version of the SDK> <VSPackage.resx> <package GUID> <wizard assembly> <wizard class>
using PGDT.Templates;

var templates = TemplateCatalog.Read(args[0]);
if (args.Length == 3)
{
    DotNetNewGenerator.Write(templates, args[1], sdkVersion: args[2]);
}
else
{
    VisualStudioGenerator.Write(templates, args[1], sdkVersion: args[2], resources: args[3], package: args[4], wizard: args[5], wizardClass: args[6]);
}
