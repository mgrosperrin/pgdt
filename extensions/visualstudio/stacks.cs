// Dependabot does not read this version: change it by hand when Visual Studio has a runtime that it does not know.
#:package Microsoft.Diagnostics.Runtime@4.2.751201
// Usage: dotnet run stacks.cs -- <process id>
// What the threads of a program of .NET do: the main one, and those with code of ours.
using Microsoft.Diagnostics.Runtime;

using var target = DataTarget.AttachToProcess(int.Parse(args[0]), suspend: true);
using var runtime = target.ClrVersions[0].CreateRuntime();
var isMain = true;
foreach (var thread in runtime.Threads.Where(thread => thread.IsAlive))
{
    var frames = thread.EnumerateStackTrace(includeContext: false, maxFrames: 200).Select(frame => frame.Method?.Signature ?? frame.FrameName).Where(frame => !string.IsNullOrEmpty(frame)).ToList();
    if (frames.Count > 0 && (isMain || frames.Any(frame => frame!.Contains("PGDT"))))
    {
        Console.WriteLine($"Thread {thread.ManagedThreadId}");
        frames.ForEach(frame => Console.WriteLine("   " + frame));
    }

    isMain = false;
}
