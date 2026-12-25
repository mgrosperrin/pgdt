using System.Collections.Immutable;
using System.Security;
using System.Text;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.Elements.Extensions;
using PGDT.Elements.Security;
using PGDT.Elements.Views;

namespace PGDT.Import;

/// <summary>What an imported project is like.</summary>
/// <param name="Name">The name of the project.</param>
/// <param name="PostgresVersion">The PostgreSQL major version of the database.</param>
/// <param name="SdkVersion">The version of PGDT that builds it.</param>
public sealed record ImportOptions(string Name, int PostgresVersion, string SdkVersion)
{
    /// <summary>Where the scripts go.</summary>
    public ImportLayout Layout { get; init; }

    /// <summary>The properties to leave out, such as the owner of the objects.</summary>
    public ImmutableArray<ElementProperty> Ignored { get; init; } = [];

    /// <summary>The path of the catalog pack of each extension that PGDT does not know.</summary>
    public ImmutableSortedDictionary<string, string> Packs { get; init; } = ImmutableSortedDictionary<string, string>.Empty;
}

/// <summary>A project made from a database.</summary>
/// <param name="ProjectFile">The path of the project file.</param>
/// <param name="ProjectText">Its text.</param>
/// <param name="Scripts">The scripts, by path from the folder of the project.</param>
/// <param name="Roles">The roles that the scripts name.</param>
/// <param name="Extensions">The extensions of the database.</param>
public sealed record ImportedProject(
    string ProjectFile, string ProjectText, ImmutableSortedDictionary<string, string> Scripts, ImmutableSortedSet<string> Roles, ImmutableSortedSet<string> Extensions);

/// <summary>Writes a project from the Model of a database.</summary>
public static class ProjectWriter
{
    // What people read first comes first.
    private static readonly string[] FirstKinds = ["schema", "extension", "table", "view", "materialized-view"];

    /// <summary>Writes the scripts. The same Model always gives the same text.</summary>
    public static ImportedProject Write(Model model, ImportOptions options)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(options);
        var context = CreateContext(model, options.PostgresVersion);
        var paths = new ScriptPaths(options.Layout);
        var roles = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        var scripts = new Dictionary<string, StringBuilder>();
        foreach (var element in Sort(model.Elements.Where(IsWritten)))
        {
            var text = ScriptOf(Without(element, options.Ignored), context, roles);
            if (text.Length > 0)
            {
                var path = paths.PathOf(HomeOf(model, element.Id));
                if (!scripts.TryGetValue(path, out var script))
                {
                    scripts.Add(path, script = new());
                }

                script.Append(script.Length > 0 ? "\n" : "").Append(text);
            }
        }

        var extensions = model.Elements.Where(element => IsWritten(element) && element.Id.Kind == ExtensionKind.KindId).Select(element => element.Id.Name.Name).ToImmutableSortedSet(StringComparer.Ordinal);
        return new($"{options.Name}.pgproj", ProjectText(options, extensions, roles), scripts.ToImmutableSortedDictionary(item => item.Key, item => item.Value.ToString(), StringComparer.Ordinal), roles.ToImmutable(), extensions);
    }

    /// <summary>In the order of people, and not the one of a deployment.</summary>
    internal static IEnumerable<Element> Sort(IEnumerable<Element> elements) =>
        elements.OrderBy(element => Array.IndexOf(FirstKinds, element.Id.Kind) is >= 0 and var rank ? rank : FirstKinds.Length).ThenBy(element => element.Id);

    /// <summary>The statements that define one element in a project.</summary>
    public static string ScriptOf(Model model, Element element, int postgresVersion) => ScriptOf(element, CreateContext(model, postgresVersion), ImmutableSortedSet.CreateBuilder<string>());

    /// <summary>The same for many elements of one Model.</summary>
    public static Func<Element, string> ScriptsOf(Model model, int postgresVersion)
    {
        var context = CreateContext(model, postgresVersion);
        return element => ScriptOf(element, context, ImmutableSortedSet.CreateBuilder<string>());
    }

    /// <summary>The element whose script has an element too: the table of an index, the column of a sequence.</summary>
    public static ElementId HomeOf(Model model, ElementId id)
    {
        ArgumentNullException.ThrowIfNull(model);
        var home = id;
        for (var steps = 0; steps < 10; steps++)
        {
            var owners = model.Dependencies.DependenciesOf(home).Where(dependency => dependency.Kind == DependencyKind.Automatic)
                .Select(dependency => model.TopLevelOf(dependency.DependsOn)).Where(owner => !owner.Equals(home) && owner.Kind != ExtensionKind.KindId && model.Find(owner) is { } element && IsWritten(element)).Distinct().Order().ToArray();
            if (owners.Length != 1)
            {
                break;
            }

            home = owners[0];
        }

        return home;
    }

    /// <summary>The element without some properties, for all that is in it.</summary>
    internal static Element Without(Element element, ImmutableArray<ElementProperty> ignored) =>
        ignored.IsEmpty ? element : ignored.Aggregate(element.ToBuilder(), (builder, property) => builder.RemoveEverywhere(property)).Build();

    private static bool IsWritten(Element element) => element.Provider is null && element.IsDeployed && !IsAsInNewDatabase(element);

    /// <summary>What every database has, and nobody changed: a project does not have to say it.</summary>
    private static bool IsAsInNewDatabase(Element element) => ElementKinds.All.Get(element.Id.Kind) is var kind && kind.IsInNewDatabase(element.Id) && kind.IsAsCreated(element)
        && element.Get(OwnerFacet.Owner) is null or "pg_database_owner"
        && element.Get(PrivilegeFacet.Privileges).IsEmpty;

    internal static PlanningContext CreateContext(Model model, int postgresVersion) =>
        new(ElementKinds.All, new ComparisonContext(model, TargetRenames.None(Model.Empty)), postgresVersion) { IsDefinition = true };

    private static string ScriptOf(Element element, PlanningContext context, ImmutableSortedSet<string>.Builder roles)
    {
        var statements = StatementsOf(element, context).ToList();
        roles.UnionWith(statements.SelectMany(statement => statement.Operation.Roles));
        return string.Join('\n', statements.Select(statement => statement.Sql + ";\n"));
    }

    /// <summary>The statements that define an element in a project, without their semicolons.</summary>
    internal static IEnumerable<(Operation Operation, string Sql)> StatementsOf(Element element, PlanningContext context)
    {
        var hasQuery = element.Id.Kind is ViewKind.KindId or MaterializedViewKind.KindId;
        return context.Plan(new(DifferenceKind.Create, element, null, [], [])).OrderBy(operation => operation.Phase)
            .Select(operation => (operation, ReadableSql.Write(operation.Sql.TrimEnd(), hasQuery && operation.Kind == OperationKind.Create)));
    }

    private static string ProjectText(ImportOptions options, ImmutableSortedSet<string> extensions, IEnumerable<string> roles)
    {
        var text = new StringBuilder($"<Project Sdk=\"PGDT.Sdk/{options.SdkVersion}\">\n\n  <PropertyGroup>\n    <PostgresVersion>{options.PostgresVersion}</PostgresVersion>\n  </PropertyGroup>\n\n");
        AddItems(extensions.Select(name => $"<ExtensionReference Include=\"{Escape(name)}\"{(options.Packs.TryGetValue(name, out var pack) ? $" Pack=\"{Escape(pack)}\"" : "")} />"));
        AddItems(roles.Select(name => $"<RoleReference Include=\"{Escape(name)}\" />"));
        return text.Append("</Project>\n").ToString();

        void AddItems(IEnumerable<string> items)
        {
            var lines = string.Concat(items.Select(item => $"    {item}\n"));
            text.Append(lines.Length > 0 ? $"  <ItemGroup>\n{lines}  </ItemGroup>\n\n" : "");
        }

        static string Escape(string value) => SecurityElement.Escape(string.Concat(value.Select(character => char.IsControl(character) || character is '%' or '$' or '@' or '\'' or '(' or ')' or ';' or '?' or '*' ? $"%{(int)character:X2}" : character.ToString())));
    }
}
