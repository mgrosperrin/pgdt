using PGDT.LanguageServer;
using PGDT.Package;

// The protocol has the standard output: nothing else can write there.
#pragma warning disable RS0030 // This is the output layer: no text for people goes to a console, and none can after this.
var (input, output) = (Console.OpenStandardInput(), Console.OpenStandardOutput());
Console.SetOut(Console.Error);
#pragma warning restore RS0030
if (args is ["--version"])
{
    using var writer = new StreamWriter(output);
    writer.WriteLine(PackageWriter.ToolVersion);
    return 0;
}

using var log = ServerLog.Create(args is ["--log-file", var path, ..] ? path : null);
using var evaluator = new MSBuildEvaluator();
await using var workspace = new Workspace(evaluator, log.Write);
await using var session = new Session(workspace, input, output, log);
return await session.RunAsync().ConfigureAwait(false) ? 0 : 1;
