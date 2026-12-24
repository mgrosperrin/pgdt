using System.Text;
using PGDT.Cli;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, pressed) =>
{
    pressed.Cancel = true;
    cancellation.Cancel();
};
var tool = new CommandLineTool(
    Console.Out, Console.Error, Directory.GetCurrentDirectory(), Environment.GetEnvironmentVariable(CommandLineTool.LanguageVariable));
return (int)tool.Run(args, cancellation.Token);
