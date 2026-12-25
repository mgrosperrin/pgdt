using System.Collections.Concurrent;
using System.Runtime.ExceptionServices;

namespace PGDT.Parsing;

/// <summary>
/// Runs all the calls of libpg_query on a few threads that stay until the process ends.
/// </summary>
/// <remarks>
/// The library takes a key of the system for each thread that uses it, and gives none back when the thread ends. A
/// process has 1,024 of them on Linux: after as many threads, other libraries fail, such as the one that .NET uses for
/// cryptography. These threads also have the large stack that <see cref="DeepRecursion"/> describes.
/// </remarks>
internal static class NativeThreads
{
    private static readonly BlockingCollection<Action> Work = Start();

    [ThreadStatic]
    private static bool _isOne;

    /// <summary>Runs something on one of the threads, and waits for it. Exceptions come back as they are.</summary>
    public static T Run<T>(Func<T> function)
    {
        // From inside another call: to wait for a thread there could last for ever.
        if (_isOne)
        {
            return function();
        }

        T? result = default;
        ExceptionDispatchInfo? failure = null;
        using var isDone = new ManualResetEventSlim();
        Work.Add(() =>
        {
            try
            {
                result = function();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }

            isDone.Set();
        });
        isDone.Wait();
        failure?.Throw();
        return result!;
    }

    private static BlockingCollection<Action> Start()
    {
        var work = new BlockingCollection<Action>();
        for (var number = 0; number < Math.Clamp(Environment.ProcessorCount, 2, 64); number++)
        {
            var thread = new Thread(
                () =>
                {
                    _isOne = true;
                    foreach (var action in work.GetConsumingEnumerable())
                    {
                        action();
                    }
                },
                DeepRecursion.StackSize)
            { IsBackground = true, Name = nameof(NativeThreads) };
            thread.Start();
        }

        return work;
    }
}
