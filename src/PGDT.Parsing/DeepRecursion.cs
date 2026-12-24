using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;

namespace PGDT.Parsing;

/// <summary>
/// Runs what calls itself once per level of a parse tree. The parser accepts about 2,000 levels on Linux, fewer on Windows, and a thread of .NET
/// has a stack of 1.5 MB: too little, above all on Windows. A stack that overflows ends the process.
/// </summary>
public static class DeepRecursion
{
    /// <summary>A tree with fewer nodes, or a text with fewer characters, cannot be deep.</summary>
    internal const int SafeNodes = 64, SafeLength = 128;

    // Only what is used takes memory. A level takes up to 8 KB in the code that reads the trees of libpg_query.
    private const int Size = 64 * 1024 * 1024;

    /// <summary>Whether a method that calls itself has enough stack for one more level. If not, it continues with <see cref="Run"/>.</summary>
    public static bool HasRoom => RuntimeHelpers.TryEnsureSufficientExecutionStack();

    /// <summary>Runs something on a thread with a large stack, and waits for it. Exceptions come back as they are.</summary>
    public static T Run<T>(Func<T> function)
    {
        ArgumentNullException.ThrowIfNull(function);
        T? result = default;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    result = function();
                }
                catch (Exception exception)
                {
                    failure = ExceptionDispatchInfo.Capture(exception);
                }
            },
            Size)
        { IsBackground = true, Name = nameof(DeepRecursion) };
        thread.Start();
        thread.Join();
        failure?.Throw();
        return result!;
    }
}
