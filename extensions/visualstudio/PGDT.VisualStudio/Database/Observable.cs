using System.ComponentModel;

namespace PGDT.VisualStudio.Database;

/// <summary>Something that a window shows. It says when it changed, and the window reads everything again.</summary>
internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void Changed() => PropertyChanged?.Invoke(this, new(null));
}

/// <summary>Does one long thing at a time, shows what it says, and can stop it.</summary>
internal abstract class Worker : Observable, IDisposable
{
    private CancellationTokenSource? _running;

    /// <summary>What goes on, or nothing.</summary>
    public string? Busy { get; private set; }

    public bool IsBusy => Busy is not null;

    /// <summary>What went wrong the last time.</summary>
    public string? Error { get; protected set; }

    public bool HasError => Error is not null;

    public void Cancel() => _running?.Cancel();

    public void Dispose() => Cancel();

    protected void Say(string text)
    {
        Busy = text;
        Changed();
    }

    /// <summary>Does something, unless something else goes on.</summary>
    /// <returns>Whether it was done until its end.</returns>
    protected async Task<bool> WorkAsync(string label, Func<IProgress<string>, CancellationToken, Task> action)
    {
        if (IsBusy)
        {
            return false;
        }

        using var running = _running = new();
        Error = null;
        Say(label);
        try
        {
            await action(new Progress<string>(line =>
            {
                // A line can come after the end.
                if (_running == running)
                {
                    Say(line);
                }
            }), running.Token);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        // Visual Studio has errors of its own, such as a file that it cannot save: a person has to see them all.
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            Error = exception.Message;
            return false;
        }
        finally
        {
            (_running, Busy) = (null, null);
            Changed();
        }
    }
}
