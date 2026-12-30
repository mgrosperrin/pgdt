using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Database;
using PGDT.Deployment;
using PGDT.Elements;
using PGDT.Elements.Security;
using PGDT.Elements.Triggers;
using PGDT.Elements.Types;
using PGDT.Parsing;

namespace PGDT.Convergence.Tests;

/// <summary>What a comparison found, where it should have found nothing.</summary>
/// <param name="Differences">Each one is false: both sides come from the same scripts.</param>
/// <param name="Unverifiable">The number of properties that nobody can compare.</param>
/// <param name="Diagnostics">What the reader and the comparison say.</param>
/// <param name="Unmanaged">
/// The properties that the scripts do not say, and that the database has. No comparison looks at them, so a compiler that
/// loses one of them would look right.
/// </param>
public sealed record ConvergenceResult(
    ImmutableArray<string> Differences, int Unverifiable, ImmutableArray<Diagnostic> Diagnostics, ImmutableArray<string> Unmanaged);

/// <summary>
/// Compiles a project, runs its statements on a server, reads the database and compares it with the project. This proves
/// that the compiler and the reader give the same Model, which every comparison relies on.
/// </summary>
public static class ConvergenceHarness
{
    /// <summary>Compiles the scripts of a case. An error in them is a mistake of the case.</summary>
    public static CompilationResult Compile(ConvergenceCase convergenceCase, int version)
    {
        var result = Create(convergenceCase, version).GetResult(TestContext.Current.CancellationToken);
        ProductAssemblies.Render(result.Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info)).Should().BeEmpty();
        return result;
    }

    /// <summary>The project of a case.</summary>
    public static ProjectCompilation Create(ConvergenceCase convergenceCase, int version)
    {
        ArgumentNullException.ThrowIfNull(convergenceCase);
        var extensions = CatalogPacks.Extensions(version).Where(name => name != CatalogPacks.DefaultExtension).Select(name => ReferencedExtension.BuiltIn(version, name)!);
        return ProjectCompilation.Create(ElementKinds.All, new ProjectOptions { PostgresVersion = version, Roles = [.. PostgresFixture.Roles, "postgres"] }, extensions)
            .WithAddedFiles(convergenceCase.Files);
    }

    /// <summary>
    /// The statements of a project, as written, in the order of its elements. Those that only complete elements, such as
    /// <c>COMMENT</c>, come last, in the order of the files.
    /// </summary>
    public static IEnumerable<string> Statements(ConvergenceCase convergenceCase, CompilationResult project)
    {
        ArgumentNullException.ThrowIfNull(convergenceCase);
        ArgumentNullException.ThrowIfNull(project);
        var ranks = project.CreationOrder.Order.Select((id, rank) => (id, rank)).ToDictionary(item => item.id, item => item.rank);

        // An index has its own statement, and goes with its table. A trigger also needs its function, and a policy can need anything.
        var elements = project.Model.Elements.Where(element => element.IsDeployed)
            .SelectMany(element => element.SelfAndDescendants().Select(part => (part.Origin, Element: element, IsLast: part.Id.Kind is TriggerKind.KindId or PolicyKind.KindId))).Where(item => item.Origin is not null).ToLookup(item => item.Origin!.Path);
        return convergenceCase.Files
            .SelectMany(file => PostgresSqlParser.Instance.ParseScript(file.Value).Statements.Select(statement =>
                (
                statement.Text,

                // The sequence of a serial column comes from the statement of its table.
                Found: elements[file.Key].Where(item => statement.Span.Contains(item.Origin!.Span)).OrderBy(item => ranks[item.Element.Id]).LastOrDefault())))

            // The database already has public.
            .Where(statement => statement.Found.Element is not { Id: var id } || !ElementKinds.All.Get(id.Kind).IsInNewDatabase(id))
            .OrderBy(statement => statement.Found.Element is null ? 2 : statement.Found.IsLast ? 1 : 0)
            .ThenBy(statement => statement.Found.Element is null ? 0 : ranks[statement.Found.Element.Id])
            .Select(statement => statement.Text);
    }

    /// <summary>Publishes a project, as <c>pgdt publish</c> does, and gives the script that ran.</summary>
    /// <remarks>Everything that only the database has is dropped, and enumerations are replaced. The version of each extension is the default one.</remarks>
    public static async Task<string> PublishAsync(Model project, PostgresDatabase database, Func<OptionSet, OptionSet>? configure = null, Refactorlog? refactorlog = null, string? accepted = null, Func<ModelComparison, DifferenceSelection>? select = null)
    {
        ArgumentNullException.ThrowIfNull(database);
        var token = TestContext.Current.CancellationToken;
        var options = OptionSet.Default.With(DeploymentOptions.DropObjectsNotInSource, true).With(DeploymentOptions.BlockOnPossibleDataLoss, false).With(EnumKind.ReplaceEnums, true);
        options = configure?.Invoke(options) ?? options;
        var problems = new DiagnosticBag();
        await using var target = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(target!, ElementKinds.All, DatabaseReadOptions.All, problems, token);
        await using var connection = await target!.OpenAsync(problems, token);
        var comparison = ModelComparer.Compare(ElementKinds.All, project, snapshot!.Model, options, refactorlog);
        if (select?.Invoke(comparison) is { } selection)
        {
            var selected = selection.Apply(ElementKinds.All, comparison, database.MajorVersion);
            selected.Diagnostics.Should().NotContain(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            comparison = selected.Comparison;
        }

        var content = new ScriptContent("1.0.0", new("project", database.MajorVersion), new(target.Description, database.MajorVersion));
        var deployment = await PreparedDeployment.CreateAsync(
            ElementKinds.All, comparison, content, ProductAssemblies.Messages, connection, isPublish: true, token);
        problems.AddRange(deployment.Diagnostics.Where(diagnostic => diagnostic.Descriptor != DeploymentPlan.PossibleDataLoss && diagnostic.Code != accepted));
        deployment.Script.Should().NotBeNull(ProductAssemblies.Render(problems.ToImmutable()));

        // Nothing in a script can rely on the search path.
        await using (var command = new Npgsql.NpgsqlCommand("SET search_path = ''", connection))
        {
            await command.ExecuteNonQueryAsync(token);
        }

        await DeploymentExecutor.RunAsync(target, connection!, deployment.Script!, options, isTrial: false, _ => { }, problems, token);
        ProductAssemblies.Render(problems.ToImmutable()).Should().BeEmpty("{0}", deployment.Script);
        return deployment.Script!.ToString();
    }

    /// <summary>What <c>pgdt extract</c> puts in a Package, once it is written and read again.</summary>
    public static async Task<Model> ReadAsync(PostgresDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, TestContext.Current.CancellationToken);
        ProductAssemblies.Render(problems.ToImmutable()).Should().BeEmpty();
        return ModelJson.Deserialize(ModelJson.Serialize(snapshot!.Model));
    }

    /// <summary>Compares a project and a database in both directions.</summary>
    public static async Task<ConvergenceResult> CompareAsync(Model project, PostgresDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        var problems = new DiagnosticBag();
        await using var connection = DatabaseConnection.Create(database.ConnectionString, null, _ => null, problems);
        var snapshot = await DatabaseReader.ReadAsync(connection!, ElementKinds.All, DatabaseReadOptions.All, problems, TestContext.Current.CancellationToken);
        snapshot.Should().NotBeNull(ProductAssemblies.Render(problems.ToImmutable()));

        // The other direction says what someone changed in a database.
        var publish = ModelComparer.Compare(ElementKinds.All, project, snapshot!.Model);
        var extract = ModelComparer.Compare(ElementKinds.All, snapshot.Model, project, isSourceDatabase: true);
        problems.AddRange(publish.Diagnostics);
        problems.AddRange(extract.Diagnostics);
        return new(
            [.. Describe("project to database", publish), .. Describe("database to project", extract)],
            publish.Unverifiable.Length + extract.Unverifiable.Length,
            problems.ToImmutable(),
            [.. project.Elements.SelectMany(element => element.SelfAndDescendants()).SelectMany(element => Unmanaged(element, snapshot.Model.Find(element.Id))).Order(StringComparer.Ordinal)]);

        static IEnumerable<string> Unmanaged(Element project, Element? found) => ElementKinds.All.PartsOf(project.Id.Kind).SelectMany(part => part.Properties)

            // Every object has an owner, which is who deploys when nobody says otherwise.
            .Where(property => property != OwnerFacet.Owner || found?.Get(OwnerFacet.Owner) != "postgres")
            .Where(property => property.Absence == PropertyAbsence.Unmanaged && !project.Values.ContainsKey(property.Name) && found?.Values.ContainsKey(property.Name) == true)
            .Select(property => $"{project.Id} {property.Name}");

        static IEnumerable<string> Describe(string direction, ModelComparison comparison) =>
            comparison.Differences.SelectMany(Flatten).Select(difference =>
                $"{direction}: {ProductAssemblies.Render(difference.Description)} {string.Join("; ", difference.Difference.Properties.Select(item => $"{item.Property}: {item.Source} | {item.Target}"))}".TrimEnd());

        static IEnumerable<ReportedDifference> Flatten(ReportedDifference difference) => difference.Children.SelectMany(Flatten).Prepend(difference);
    }
}
