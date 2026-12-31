using System.Diagnostics;

namespace PGDT.VisualStudio.IntegrationTests;

/// <summary>Solution Explorer and the Error List follow what happens a moment later.</summary>
internal static class Wait
{
    public static T For<T>(Func<T?> read, string what, TimeSpan? timeout = null)
        where T : class
    {
        var time = Stopwatch.StartNew();
        Exception? last = null;
        while (time.Elapsed < (timeout ?? TimeSpan.FromSeconds(20)))
        {
            try
            {
                if (read() is { } value)
                {
                    return value;
                }

                last = null;
            }
            catch (Exception e) when (e is System.Runtime.InteropServices.COMException or ArgumentException or InvalidCastException or InvalidOperationException or NullReferenceException or System.Windows.Automation.ElementNotAvailableException)
            {
                // The object went away while it was read.
                last = e;
            }

            // Unlike a sleep, it lets the other threads of a test use the objects of this one.
            Thread.CurrentThread.Join(200);
        }

        throw new TimeoutException("It did not happen: " + what, last);
    }

    public static void Until(Func<bool> condition, string what, TimeSpan? timeout = null) => For(() => condition() ? "" : null, what, timeout);
}
