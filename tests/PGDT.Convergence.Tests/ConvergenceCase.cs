using System.Globalization;
using System.Runtime.CompilerServices;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>A folder of <c>Cases</c>: the scripts of a small project.</summary>
/// <remarks>A name that ends with <c>-pg17</c> is a case for PostgreSQL 17 and later.</remarks>
public sealed record ConvergenceCase(string Name, IReadOnlyList<KeyValuePair<string, SourceText>> Files)
{
    private int MinimumVersion =>
        Name.LastIndexOf("-pg", StringComparison.Ordinal) is >= 0 and var index && int.TryParse(Name.AsSpan(index + 3), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : 0;

    /// <summary>The properties that the scripts leave to the database, from <c>unmanaged.txt</c>.</summary>
    public IReadOnlyList<string> Unmanaged { get; init; } = [];

    /// <summary>Every case with every selected version, for a theory.</summary>
    public static IEnumerable<TheoryDataRow<string, int>> All() =>
        from directory in Directory.GetDirectories(CasesDirectory()).Order(StringComparer.Ordinal)
        let name = Path.GetFileName(directory)
        from version in PostgresVersions.Selected
        where version >= new ConvergenceCase(name, []).MinimumVersion
        select new TheoryDataRow<string, int>(name, version);

    /// <summary>Reads a case.</summary>
    public static ConvergenceCase Read(string name)
    {
        var directory = Path.Combine(CasesDirectory(), name);
        return new(name,
        [
            .. Directory.GetFiles(directory, "*.sql", SearchOption.AllDirectories)
                .Select(path => KeyValuePair.Create(Path.GetRelativePath(directory, path).Replace('\\', '/'), SourceText.From(File.ReadAllText(path))))
                .OrderBy(file => file.Key, StringComparer.Ordinal),
        ])
        {
            Unmanaged = Path.Combine(directory, "unmanaged.txt") is var list && File.Exists(list) ? [.. File.ReadAllLines(list).Order(StringComparer.Ordinal)] : [],
        };
    }

    private static string CasesDirectory([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Cases");
}
