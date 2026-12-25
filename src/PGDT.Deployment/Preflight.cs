using System.Collections.Immutable;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using PGDT.Comparison;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Package;

namespace PGDT.Deployment;

/// <summary>What a preflight check can see.</summary>
/// <param name="Kinds">The element kinds of both sides.</param>
/// <param name="Plan">What would run.</param>
/// <param name="Connection">An open connection to the Target, or <see langword="null"/> when it is not a database.</param>
/// <param name="HasPreDeploymentScripts">Whether scripts of the project run before the plan, and can change the data.</param>
public sealed record PreflightContext(ElementKindRegistry Kinds, DeploymentPlan Plan, NpgsqlConnection? Connection, bool HasPreDeploymentScripts = false)
{
    /// <summary>What the Package of the Source needs.</summary>
    public ImmutableArray<PackageReference> References { get; init; } = [];
}

/// <summary>
/// Looks for what would make a deployment fail or do harm, before anything is written or runs. An error stops the
/// deployment.
/// </summary>
public interface IPreflightCheck
{
    /// <summary>What it checks, for the report.</summary>
    Message Description { get; }

    /// <summary>Whether it only runs just before a publish, because it reads the data of users.</summary>
    bool ReadsData => false;

    /// <summary>Reports what is wrong.</summary>
    Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken);
}

/// <summary>A check that ran.</summary>
/// <param name="Description">What it checks.</param>
/// <param name="Diagnostics">What it found.</param>
public sealed record PreflightResult(Message Description, ImmutableArray<Diagnostic> Diagnostics);

/// <summary>The preflight checks.</summary>
public static class Preflight
{
    /// <summary>The checks of every deployment.</summary>
    public static ImmutableArray<IPreflightCheck> Checks { get; } = [new ReferencesCheck(), new DropGuardCheck(), new SharedObjectsCheck(), new RolesCheck(), new DataLossCheck()];

    /// <summary>Runs checks.</summary>
    /// <param name="checks">Normally <see cref="Checks"/>.</param>
    /// <param name="context">What they see.</param>
    /// <param name="isPublish">Whether the plan is about to run.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public static async Task<ImmutableArray<PreflightResult>> RunAsync(
        IEnumerable<IPreflightCheck> checks, PreflightContext context, bool isPublish, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(checks);
        var results = ImmutableArray.CreateBuilder<PreflightResult>();
        foreach (var check in checks.Where(check => isPublish || !check.ReadsData))
        {
            var diagnostics = new DiagnosticBag();
            await check.CheckAsync(context, diagnostics, cancellationToken);
            results.Add(new(check.Description, diagnostics.ToImmutable()));
        }

        return results.ToImmutable();
    }
}

/// <summary>
/// The database has what the project uses of the Packages that it references, and does not deploy (ADR 0011). Nothing in
/// the database says which version of a Package it has (ADR 0003), so this looks at the elements.
/// </summary>
public sealed class ReferencesCheck : IPreflightCheck
{
    /// <summary>PGDT4016: the Target does not have what a referenced Package provides.</summary>
    public static readonly DiagnosticDescriptor MissingElements = new("PGDT4016", DiagnosticSeverity.Error);

    /// <summary>PGDT4017: the Target has something else than what a referenced Package says.</summary>
    public static readonly DiagnosticDescriptor OtherElement = new("PGDT4017", DiagnosticSeverity.Warning);

    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightReferences();

    /// <inheritdoc />
    public Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);

        // A Package only knows what it uses itself, so it cannot tell what is missing.
        if (context.Connection is null)
        {
            return Task.CompletedTask;
        }

        // Not from the comparison: options can leave out the schemas of others.
        var (source, target) = (context.Plan.Comparison.Context.Source, context.Plan.Comparison.Context.Target);
        var direct = source.Dependencies.Dependencies
            .Where(dependency => ProviderOf(dependency.Dependent) is null && ProviderOf(dependency.DependsOn) is not null)
            .Select(dependency => dependency.DependsOn).ToHashSet();
        var used = WithParts(direct).Order().GroupBy(id => source.TopLevelOf(id)).ToLookup(element => ProviderOf(element.Key)!);
        var comparer = new ElementComparer(context.Kinds, context.Plan.Comparison.Context);
        foreach (var package in used)
        {
            var name = NameOf(package.Key, context.References);
            var missing = new List<ElementId>();
            foreach (var element in package)
            {
                if (target.Find(element.Key) is not { } current)
                {
                    // Without it, what uses it is not the same either, and says so.
                    missing.AddRange(element.Any(direct.Contains) ? [element.Key] : Array.Empty<ElementId>());
                    continue;
                }

                missing.AddRange(element.Where(id => direct.Contains(id) && target.Find(id) is null));
                var isWhole = context.Kinds.Get(element.Key.Kind).IsUsedAsWhole;
                foreach (var difference in Flatten(comparer.Compare(source.Find(element.Key), current)).Where(difference => isWhole || element.Contains(difference.Id)))
                {
                    if (isWhole && difference.Kind != DifferenceKind.Alter)
                    {
                        diagnostics.Add(new(OtherElement, null, DeploymentMessages.PGDT4017(element.Key, name,
                            difference.Kind == DifferenceKind.Create ? DeploymentMessages.ReferencePartMissing(difference.Id) : DeploymentMessages.ReferencePartAdded(difference.Id))));
                    }

                    if (difference.Kind != DifferenceKind.Alter)
                    {
                        continue;
                    }

                    foreach (var property in difference.Properties.Where(property => !property.IsUnverifiable && property.Property != ElementProperty.Comment))
                    {
                        diagnostics.Add(new(OtherElement, null, DeploymentMessages.PGDT4017(difference.Id, name, ComparisonReport.Describe(property))));
                    }
                }
            }

            if (missing.Count > 0)
            {
                diagnostics.Add(new(MissingElements, null, DeploymentMessages.PGDT4016(name, string.Join(", ", missing.Order().Select(id => id.ToDisplay())))));
            }
        }

        return Task.CompletedTask;

        // The values of a type depend on everything that it is made of.
        HashSet<ElementId> WithParts(HashSet<ElementId> ids)
        {
            var all = new HashSet<ElementId>(ids);
            var next = new Queue<ElementId>(ids);
            while (next.TryDequeue(out var id))
            {
                var top = source.TopLevelOf(id);
                if (!context.Kinds.Get(top.Kind).IsUsedAsWhole)
                {
                    continue;
                }

                foreach (var part in source.Find(top)!.Children.Select(child => child.Id).Prepend(top).SelectMany(source.Dependencies.DependenciesOf).Select(dependency => dependency.DependsOn))
                {
                    if (ProviderOf(part) is not null && all.Add(part))
                    {
                        next.Enqueue(part);
                    }
                }
            }

            return all;
        }

        string? ProviderOf(ElementId id) => source.Find(source.TopLevelOf(id))?.Provider?.Name;

        static IEnumerable<Difference> Flatten(Difference? difference) => difference is null ? [] : difference.Children.SelectMany(Flatten).Prepend(difference);
    }

    /// <summary>A Package, with what its users call it.</summary>
    internal static Message NameOf(string package, ImmutableArray<PackageReference> references)
    {
        var reference = references.FirstOrDefault(reference => reference.Kind == PackageReferenceKind.Package && reference.Name == package) ?? new(PackageReferenceKind.Package, package, "");
        return reference.NuGetId is { } id && !id.Equals(package, StringComparison.OrdinalIgnoreCase)
            ? DeploymentMessages.ReferenceNuget(package, reference.Version ?? "", id)
            : DeploymentMessages.ReferencePackage(package, reference.Version ?? "");
    }
}

/// <summary>
/// A project that shares its database does not drop what it does not know, unless it says which schemas are its own
/// (ADR 0011): the rest can belong to other projects. A project that merges what it references owns all of it.
/// </summary>
public sealed class DropGuardCheck : IPreflightCheck
{
    /// <summary>PGDT4018: a project with references would drop everything that it does not know.</summary>
    public static readonly DiagnosticDescriptor NoSchemas = new("PGDT4018", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightDropGuard();

    /// <inheritdoc />
    public Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var options = context.Plan.Comparison.Context.Options;
        var packages = context.References.Where(reference => reference is { Kind: PackageReferenceKind.Package, Mode: PackageReferenceMode.External, RequiredBy: null }).Select(reference => reference.Name).ToList();
        if (packages.Count > 0 && options.Get(DeploymentOptions.DropObjectsNotInSource) && options.Get(ComparisonOptions.IncludeSchemas).IsEmpty)
        {
            string[] schemas = [.. context.Plan.Comparison.Context.Source.Elements
                .Where(element => element.Provider is null && context.Kinds.FindRenamer(element.Id.Kind)?.IsNamespace == true).Select(element => element.Id.Name.Name)];
            diagnostics.Add(new(NoSchemas, null, DeploymentMessages.PGDT4018(string.Join(", ", packages),
                schemas.Length == 0 ? DeploymentMessages.DropGuardNoSchema() : DeploymentMessages.DropGuardSchemas(string.Join(",", schemas)))));
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// A project does not change what every project of the database uses, such as the schema of an extension, while the
/// database has objects that it does not know (ADR 0011). A project that drops what it does not know owns everything.
/// </summary>
public sealed class SharedObjectsCheck : IPreflightCheck
{
    /// <summary>PGDT4019: a change that can break other projects.</summary>
    public static readonly DiagnosticDescriptor ConcernsOthers = new("PGDT4019", DiagnosticSeverity.Error);

    private const int MaximumNames = 5;

    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightSharedObjects();

    /// <inheritdoc />
    public Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var (source, target, options) = (context.Plan.Comparison.Context.Source, context.Plan.Comparison.Context.Target, context.Plan.Comparison.Context.Options);
        var shared = context.Plan.Operations.Where(operation => operation.ConcernsWholeDatabase).ToList();
        if (shared.Count == 0 || (options.Get(DeploymentOptions.DropObjectsNotInSource) && options.Get(ComparisonOptions.IncludeSchemas).IsEmpty))
        {
            return Task.CompletedTask;
        }

        // What the deployment drops anyway does not count.
        var dropped = context.Plan.Operations.Where(operation => operation.Kind == OperationKind.Drop).Select(operation => operation.Element).ToHashSet();
        ImmutableArray<ElementId> unknown = [.. target.Elements.Where(element => !dropped.Contains(element.Id) && element is { Provider: null, ImpliedBy: null } && source.Find(element.Id) is null && !context.Kinds.Get(element.Id.Kind).IsInNewDatabase(element.Id))
            .Select(element => element.Id).Order()];
        if (!unknown.IsEmpty)
        {
            var names = string.Join(", ", unknown.Take(MaximumNames).Select(id => id.ToDisplay()).Concat(unknown.Length > MaximumNames ? ["…"] : Array.Empty<string>()));
            diagnostics.AddRange(shared.Select(operation => new Diagnostic(ConcernsOthers, null, DeploymentMessages.PGDT4019(operation.Description, names))));
        }

        return Task.CompletedTask;
    }
}

/// <summary>The roles that the plan names exist (ADR 0004).</summary>
public sealed class RolesCheck : IPreflightCheck
{
    /// <summary>PGDT4009: a role that does not exist.</summary>
    public static readonly DiagnosticDescriptor MissingRole = new("PGDT4009", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightRoles();

    /// <inheritdoc />
    public async Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        string[] roles = [.. context.Plan.Operations.SelectMany(operation => operation.Roles).Distinct().Order(StringComparer.Ordinal)];
        if (roles.Length == 0 || context.Connection is null)
        {
            return;
        }

        await using var command = new NpgsqlCommand("SELECT rolname::pg_catalog.text FROM pg_catalog.pg_roles WHERE rolname = ANY ($1)", context.Connection);
        command.Parameters.Add(new NpgsqlParameter<string[]> { TypedValue = roles, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text });
        var found = new HashSet<string>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            found.Add(reader.GetString(0));
        }

        diagnostics.AddRange(roles.Where(role => !found.Contains(role)).Select(role => new Diagnostic(MissingRole, null, DeploymentMessages.PGDT4009(role))));
    }
}

/// <summary>No operation destroys data that is there, unless the user accepts it.</summary>
public sealed class DataLossCheck : IPreflightCheck
{
    /// <inheritdoc />
    public Message Description => DeploymentMessages.PreflightDataLoss();

    /// <inheritdoc />
    public bool ReadsData => true;

    /// <inheritdoc />
    public async Task CheckAsync(PreflightContext context, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(diagnostics);
        if (!context.Plan.Comparison.Context.Options.Get(DeploymentOptions.BlockOnPossibleDataLoss))
        {
            return;
        }

        // A pre-deployment script can save the data: the deployment looks once it has run.
        var operations = context.Plan.Operations.Where(operation => operation.DataLoss is not null && (operation.DataLossCondition is null || !context.HasPreDeploymentScripts)).ToList();
        await using var renames = context.Connection is null || context.Plan.Renames.IsEmpty || operations.TrueForAll(operation => operation.DataLossCondition is null) ? null
            : await context.Connection.BeginTransactionAsync(cancellationToken);
        if (renames is not null && !await TryRenamesAsync(context.Plan, renames, diagnostics, cancellationToken))
        {
            return;
        }

        foreach (var operation in operations)
        {
            if (operation.DataLossCondition is null || context.Connection is null || await IsTrueAsync(operation, context.Connection, cancellationToken))
            {
                diagnostics.Add(new(DeploymentPlan.DataLoss, null, DeploymentMessages.PGDT4002(operation.Description, operation.DataLoss!, DeploymentMessages.ResultNothing())));
            }
        }
    }

    /// <summary>The conditions use the new names, so everything must have them for a moment.</summary>
    /// <returns><see langword="false"/> after a Diagnostic: the deployment would fail there too.</returns>
    private static async Task<bool> TryRenamesAsync(DeploymentPlan plan, NpgsqlTransaction transaction, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        if (plan.Comparison.Context.Options.Get(DeploymentOptions.LockTimeout) is > 0 and var wait)
        {
            await ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"SET LOCAL lock_timeout = '{wait}s'"));
        }

        foreach (var operation in plan.Renames)
        {
            try
            {
                await ExecuteAsync(operation.Sql);
            }
            catch (PostgresException exception)
            {
                diagnostics.Add(new(DeploymentExecutor.StepFailed, null, DeploymentMessages.PGDT4010(operation.Description, exception.MessageText, DeploymentMessages.ResultNothing())));
                return false;
            }
        }

        return true;

        async Task ExecuteAsync(string sql)
        {
            await using var command = new NpgsqlCommand(sql, transaction.Connection, transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task<bool> IsTrueAsync(Operation operation, NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand($"SELECT {operation.DataLossCondition}", connection);
        return await command.ExecuteScalarAsync(cancellationToken) is not false;
    }
}
