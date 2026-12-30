using System.Text;
using PGDT.Cli;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    Cancel();
};
var input = !Console.IsInputRedirected ? Console.In
    : Environment.GetEnvironmentVariable(StandardInput.CancelVariable) == "1" ? new StandardInput(Console.OpenStandardInput(), Cancel)
    : StandardInput.Open(Console.OpenStandardInput());
var tool = new CommandLineTool(
    Console.Out, Console.Error, input, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable, !Console.IsErrorRedirected);
return (int)tool.Run(args, cancellation.Token);

void Cancel()
{
    try
    {
        cancellation.Cancel();
    }
    catch (ObjectDisposedException)
    {
        // The command is over.
    }
}
