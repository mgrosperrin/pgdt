using System.Collections.Concurrent;
using System.Text;

namespace PGDT.Cli;

/// <summary>
/// The standard input of a program that another one started. Windows has no signal to stop a program without a window, so an
/// editor sets <see cref="CancelVariable"/>, writes the passwords and keeps the input open: its end stops the command.
/// </summary>
internal sealed class StandardInput : TextReader
{
    /// <summary>The environment variable, with the value 1.</summary>
    public const string CancelVariable = "PGDT_CANCEL_WITH_INPUT";

    private readonly BlockingCollection<string> _lines = [];

    /// <summary>Starts to read.</summary>
    /// <param name="input">The bytes.</param>
    /// <param name="ended">Called after the last one.</param>
    public StandardInput(Stream input, Action ended)
    {
        // A thread and not a task: nothing can stop this read, and the program can end before it.
        new Thread(() =>
        {
            using var reader = Open(input);
            while (reader.ReadLine() is { } line)
            {
                _lines.Add(line);
            }

            _lines.CompleteAdding();
            ended();
        })
        { IsBackground = true }.Start();
    }

    /// <summary>In UTF-8 on all systems: the console of Windows has another encoding, which would change a password.</summary>
    public static StreamReader Open(Stream input) => new(input, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

    /// <inheritdoc />
    public override string? ReadLine() => _lines.TryTake(out var line, Timeout.Infinite) ? line : null;
}
