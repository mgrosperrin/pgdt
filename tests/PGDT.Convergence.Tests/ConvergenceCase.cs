using System.Globalization;
using System.Runtime.CompilerServices;
using PGDT.Text;

namespace PGDT.Convergence.Tests;

/// <summary>A folder of <c>Cases</c>, or the folder <c>before</c> or <c>after</c> of one of <c>Mutations</c>: the scripts of a small project.</summary>
/// <remarks>A name that ends with <c>-pg17</c> is a case for PostgreSQL 17 and later.</remarks>
public sealed record ConvergenceCase(string Name, IReadOnlyList<KeyValuePair<string, SourceText>> Files)
{
    private int MinimumVersion =>
        Name.LastIndexOf("-pg", StringComparison.Ordinal) is >= 0 and var index && int.TryParse(Name.AsSpan(index + 3), NumberStyles.None, CultureInfo.InvariantCulture, out var version)
            ? version
            : 0;

    /// <summary>The lines of <c>unmanaged.txt</c>.</summary>
    private IReadOnlyList<string> Unmanaged { get; init; } = [];

    /// <summary>The properties that the scripts leave to the database. A line that starts with <c>18+ </c> is for PostgreSQL 18 and later.</summary>
    public IEnumerable<string> UnmanagedIn(int version) => Unmanaged
        .Select(line => line.IndexOf("+ ", StringComparison.Ordinal) is > 0 and var index && int.TryParse(line.AsSpan(0, index), NumberStyles.None, CultureInfo.InvariantCulture, out var minimum)
            ? version >= minimum ? line[(index + 2)..] : null
            : line)
        .OfType<string>().Order(StringComparer.Ordinal);

    /// <summary>Every case with every selected version, for a theory.</summary>
    public static IEnumerable<TheoryDataRow<string, int>> All() => AllIn("Cases");

    /// <summary>Every mutation with every selected version, for a theory.</summary>
    public static IEnumerable<TheoryDataRow<string, int>> AllMutations() => AllIn("Mutations");

    private static IEnumerable<TheoryDataRow<string, int>> AllIn(string folder) =>
        from directory in Directory.GetDirectories(PathOf(folder)).Order(StringComparer.Ordinal)
        let name = Path.GetFileName(directory)
        from version in PostgresVersions.Selected
        where version >= new ConvergenceCase(name, []).MinimumVersion
        select new TheoryDataRow<string, int>(name, version);

    /// <summary>Reads a case.</summary>
    public static ConvergenceCase Read(string name) => Read(name, Path.Combine(PathOf("Cases"), name));

    /// <summary>Reads a mutation: the project as it was deployed, and as it is now.</summary>
    public static (ConvergenceCase Before, ConvergenceCase After) ReadMutation(string name)
    {
        var directory = Path.Combine(PathOf("Mutations"), name);
        return (Read(name, Path.Combine(directory, "before")), Read(name, Path.Combine(directory, "after")));
    }

    private static ConvergenceCase Read(string name, string directory)
    {
        return new(name,
        [
            .. Directory.GetFiles(directory, "*.sql", SearchOption.AllDirectories)
                .Select(path => KeyValuePair.Create(Path.GetRelativePath(directory, path).Replace('\\', '/'), SourceText.From(File.ReadAllText(path))))
                .OrderBy(file => file.Key, StringComparer.Ordinal),
        ])
        {
            Unmanaged = Path.Combine(directory, "unmanaged.txt") is var list && File.Exists(list) ? File.ReadAllLines(list) : [],
        };
    }

    private static string PathOf(string folder, [CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, folder);
}
