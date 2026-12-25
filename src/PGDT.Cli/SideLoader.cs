using System.Collections.Immutable;
using System.Globalization;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Database;
using PGDT.Elements;
using PGDT.Package;

namespace PGDT.Cli;

/// <summary>A side of a comparison.</summary>
internal sealed record LoadedSide(Model Model, ComparisonSide Side) : IAsyncDisposable
{
    /// <summary>The database, or <see langword="null"/> for a Package.</summary>
    public DatabaseConnection? Database { get; init; }

    /// <summary>The scripts to run before a deployment.</summary>
    public ImmutableArray<PackageFile> PreDeploymentScripts { get; init; } = [];

    /// <summary>The names that the elements had.</summary>
    public Refactorlog Refactorlog { get; init; } = Refactorlog.Empty;

    /// <summary>The scripts to run after a deployment.</summary>
    public ImmutableArray<PackageFile> PostDeploymentScripts { get; init; } = [];

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Database is not null)
        {
            await Database.DisposeAsync();
        }
    }
}

/// <summary>Reads a side of a comparison: a Package, a project that it builds first, or a database.</summary>
internal sealed class SideLoader(
    string currentDirectory, Func<string, string?> environment, CultureInfo culture, TextWriter error, DiagnosticBag problems, bool usesTokens, CancellationToken cancellationToken)
{
    /// <summary>PGDT0016: a side that is nothing PGDT knows.</summary>
    public static readonly DiagnosticDescriptor UnusableSide = new("PGDT0016", DiagnosticSeverity.Error);

    /// <summary>Where it reports what is wrong.</summary>
    public DiagnosticBag Problems => problems;

    /// <summary>Whether a project does not build.</summary>
    public bool HasProjectErrors { get; private set; }

    /// <summary>Whether a text is a connection string, which nothing must show: it can have a password.</summary>
    public bool IsDatabase(string side) =>
        (side.Contains('=', StringComparison.Ordinal) || side.Contains("://", StringComparison.Ordinal)) && !File.Exists(Path.GetFullPath(side, currentDirectory));

    /// <summary>Reads a side.</summary>
    /// <returns><see langword="null"/> after a Diagnostic.</returns>
    public async Task<LoadedSide?> LoadAsync(string side, string? password)
    {
        if (IsDatabase(side))
        {
            return await LoadDatabaseAsync(side, password);
        }

        var path = Path.GetFullPath(side, currentDirectory);
        var problem = CliMessages.SideMissing();
        if (File.Exists(path) && path.EndsWith(".pgproj", StringComparison.OrdinalIgnoreCase))
        {
            (path, problem) = await BuildAsync(path);
        }

        if (File.Exists(path))
        {
            try
            {
                using var package = PackageReader.Open(new MemoryStream(await File.ReadAllBytesAsync(path, cancellationToken)));
                return new(package.ReadModel(), new(package.Manifest.Name, package.Manifest.PostgresVersion, Version: package.Manifest.Version) { References = package.ReadReferences() })
                {
                    PreDeploymentScripts = package.ReadPreDeploymentScripts(),
                    PostDeploymentScripts = package.ReadPostDeploymentScripts(),
                    Refactorlog = package.ReadRefactorlog(problems),
                };
            }
            catch (InvalidPackageException exception)
            {
                problem = exception.Reason;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problem = CliMessages.SideUnreadable();
            }
        }

        problems.Add(new(UnusableSide, null, CliMessages.PGDT0016(side, problem)));
        return null;
    }

    /// <summary>Reads a database.</summary>
    /// <returns><see langword="null"/> after a Diagnostic, which never has the connection string.</returns>
    public async Task<LoadedSide?> LoadDatabaseAsync(string connectionString, string? password)
    {
        var database = DatabaseConnection.Create(connectionString, password, environment, problems, usesTokens);
        if (database is null)
        {
            return null;
        }

        LoadedSide? side = null;
        try
        {
            side = await DatabaseReader.ReadAsync(database, ElementKinds.All, DatabaseReadOptions.All, problems, cancellationToken) is { } snapshot
                ? new(snapshot.Model, new(database.Description, snapshot.PostgresVersion, ServerVersion: snapshot.ServerVersion)) { Database = database }
                : null;
            return side;
        }
        finally
        {
            if (side is null)
            {
                await database.DisposeAsync();
            }
        }
    }

    /// <summary>Builds a project.</summary>
    /// <returns>The path of the Package, or an empty one and the reason.</returns>
    private async Task<(string Path, Message Problem)> BuildAsync(string project)
    {
        var (outcome, path) = await new ProjectBuilder(environment, culture, error, cancellationToken).RunAsync(project, "Build", "TargetPath");
        HasProjectErrors = outcome == BuildOutcome.ProjectErrors;
        return (path, outcome == BuildOutcome.NoDotNet ? CliMessages.SideNoDotnet() : CliMessages.SideProject());
    }
}
