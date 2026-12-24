using System.Collections.Immutable;
using PGDT.Core.Diagnostics;

namespace PGDT.Core.Options;

/// <summary>What a Database project says about itself, beyond its scripts.</summary>
public sealed record ProjectOptions
{
    /// <summary>The oldest supported PostgreSQL major version (ADR 0005).</summary>
    public const int MinimumPostgresVersion = 15;

    /// <summary>The newest supported PostgreSQL major version (ADR 0005).</summary>
    public const int MaximumPostgresVersion = 19;

    /// <summary>The PostgreSQL major version of the databases the project is for.</summary>
    public int PostgresVersion
    {
        get;
        init => field = value is >= MinimumPostgresVersion and <= MaximumPostgresVersion
            ? value
            : throw new ArgumentOutOfRangeException(nameof(value), value, "Not a supported PostgreSQL version.");
    } = 18;

    /// <summary>The schema of an object that a script creates without naming a schema.</summary>
    public string DefaultSchema { get; init; } = "public";

    /// <summary>
    /// Where a name without a schema is looked for, in order, after <c>pg_catalog</c>. The default schema alone unless
    /// the project says otherwise.
    /// </summary>
    public ImmutableArray<string> SearchPath
    {
        get => field.IsDefaultOrEmpty ? [DefaultSchema] : field;
        init;
    }

    /// <summary>Changes to the severity of Diagnostics.</summary>
    public DiagnosticOptions Diagnostics { get; init; } = DiagnosticOptions.Default;
}
