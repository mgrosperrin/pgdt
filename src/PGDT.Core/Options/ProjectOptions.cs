using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;

namespace PGDT.Core.Options;

/// <summary>What a Database project says about itself, beyond its scripts.</summary>
public sealed record ProjectOptions
{
    /// <summary>The oldest supported PostgreSQL major version (ADR 0005).</summary>
    public const int MinimumPostgresVersion = 15;

    /// <summary>The newest supported PostgreSQL major version (ADR 0005).</summary>
    public const int MaximumPostgresVersion = 19;

    /// <summary>The schema of the objects of PostgreSQL itself, always searched.</summary>
    internal const string SystemSchema = "pg_catalog";

    /// <summary>The PostgreSQL major version of the databases the project is for.</summary>
    public int PostgresVersion
    {
        get;
        init => field = value is >= MinimumPostgresVersion and <= MaximumPostgresVersion
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a supported PostgreSQL version.");
    } = 18;

    /// <summary>
    /// Where a name without a schema is looked for, in order, after <c>pg_catalog</c>; <c>public</c> unless the project
    /// says otherwise.
    /// </summary>
    public ImmutableArray<string> SearchPath
    {
        get;
        init => field = value.Any(schema => schema != SystemSchema)
            ? value
            : throw new ArgumentException("The search path needs a schema where objects can be created.", nameof(value));
    } = ["public"];

    /// <summary>
    /// The schema of an object that a script creates without naming a schema: the first of the search path, as in
    /// PostgreSQL.
    /// </summary>
    public string DefaultSchema => SearchPath.First(schema => schema != SystemSchema);

    /// <summary>
    /// The complete names that a name in a script can mean, in the order in which PostgreSQL tries them: with
    /// <c>pg_catalog</c> first unless the search path has it elsewhere, then with each schema of the path. The name
    /// alone comes last, for the objects that are not in a schema.
    /// </summary>
    public ImmutableArray<QualifiedName> GetCandidates(QualifiedName name) => GetCandidates(name, SearchPath);

    /// <summary>The same with another search path, such as the one that a function has for its body.</summary>
    /// <param name="name">The name as written.</param>
    /// <param name="searchPath">The schemas, or none.</param>
    public static ImmutableArray<QualifiedName> GetCandidates(QualifiedName name, ImmutableArray<string> searchPath)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Parts.Length > 1 ? [name]
            :
            [
                .. (searchPath.Contains(SystemSchema) ? searchPath : searchPath.Insert(0, SystemSchema))
                    .Select(schema => new QualifiedName(schema, name.Name)),
                name,
            ];
    }

    /// <summary>
    /// Whether to look for the tables, the columns and the functions in the bodies in PL/pgSQL. What does not exist is a warning.
    /// </summary>
    public bool CheckPlpgsqlBodies { get; init; } = true;

    /// <summary>The roles that the project expects in the databases, besides those of PostgreSQL itself (ADR 0004).</summary>
    public ImmutableHashSet<string> Roles { get; init; } = ImmutableHashSet.Create<string>(StringComparer.Ordinal);

    /// <summary>Changes to the severity of Diagnostics.</summary>
    public DiagnosticOptions Diagnostics { get; init; } = DiagnosticOptions.Default;
}
