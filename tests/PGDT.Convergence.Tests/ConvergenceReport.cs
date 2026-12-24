using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

[assembly: AssemblyFixture(typeof(PGDT.Convergence.Tests.ConvergenceReport))]

namespace PGDT.Convergence.Tests;

/// <summary>Writes <c>artifacts/convergence-report.md</c> after the tests, failed cases included.</summary>
public sealed class ConvergenceReport : IDisposable
{
    private readonly ConcurrentDictionary<(string Case, int Version), ConvergenceResult?> _results = new();

    /// <summary>A case starts. Until it has a result, it is one that did not finish.</summary>
    public void Start(string name, int version) => _results[(name, version)] = null;

    /// <summary>A case has a result.</summary>
    public void Add(string name, int version, ConvergenceResult result) => _results[(name, version)] = result;

    /// <summary>The report.</summary>
    public override string ToString()
    {
        var text = new StringBuilder("| Case | PostgreSQL | False differences | Unverifiable |\n|---|---|---|---|\n");
        foreach (var ((name, version), result) in _results.OrderBy(item => item.Key.Case, StringComparer.Ordinal).ThenBy(item => item.Key.Version))
        {
            text.Append(CultureInfo.InvariantCulture, $"| {name} | {version} | {result?.Differences.Length.ToString(CultureInfo.InvariantCulture) ?? "did not finish"} | {result?.Unverifiable} |\n");
        }

        return text.ToString();
    }

    /// <inheritdoc />
    public void Dispose()
    {
        // A run of the unit tests alone must not erase the report.
        if (!_results.IsEmpty)
        {
            var directory = Directory.CreateDirectory(Path.Combine(RepositoryRoot(), "artifacts"));
            File.WriteAllText(Path.Combine(directory.FullName, "convergence-report.md"), $"# Convergence\n\n{this}");
        }
    }

    private static string RepositoryRoot([CallerFilePath] string path = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", ".."));
}
