using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Expressions;
using PGDT.Elements.Routines;
using PGDT.Elements.Sequences;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>What a query can use, in each phase that reads one.</summary>
internal static class QuerySources
{
    private static readonly ConditionalWeakTable<Model, QuerySource> Models = [];

    /// <summary>For the resolution of a view, or of anything that has a query.</summary>
    /// <param name="context">Looks names up.</param>
    /// <param name="searchPath">Where names without a schema are, when it is not where the project says.</param>
    public static QuerySource Of(ResolutionContext context, ImmutableArray<string>? searchPath = null) => Create(
        context.Services.Get<ICatalog>(), (scope, name) => FindWithRows(scope, inside => context.Symbols.Find(inside, name).Select(context.Symbols.Find).FirstOrDefault(found => found is not null)), context.Options,
        name => context.Symbols.Find(RoutineDefinition.Scope, name).Select(context.Symbols.Find).OfType<Element>(), searchPath);

    /// <summary>For the columns of a view, before anything is resolved.</summary>
    public static QuerySource Of(ExpansionContext context)
    {
        // The target can be a name of the search path, and these are complete.
        return Create(context.Services.Get<ICatalog>(), (scope, name) => FindWithRows(scope, inside => context.Find(new(inside, name))), context.Options, name => context.FindAll(RoutineDefinition.Scope, name));
    }

    /// <summary>The rows of a table have a type with its name.</summary>
    private static Element? FindWithRows(string scope, Func<string, Element?> find) =>
        find(scope) ?? (scope == TypeNames.Scope && find(TableKind.RelationScope) is { } table && ViewDefinition.RowKinds.Contains(table.Id.Kind) ? table : null);

    /// <summary>For the queries of a Model, whose names are complete.</summary>
    public static QuerySource Of(Model model) => Models.GetValue(model, Create);

    private static QuerySource Create(Model model)
    {
        var routines = model.Elements.Where(element => RoutineDefinition.IsRoutine(element.Id.Kind)).ToLookup(element => element.Id.Name);
        return Create(CatalogPacks.PostgreSql(PostgresSqlParser.GrammarVersion), Find, new(), name => routines[name]);

        Element? Find(string scope, QualifiedName name) => scope switch
        {
            TableKind.RelationScope => RelationKinds.Select(kind => model.Find(new ElementId(kind, name))).FirstOrDefault(found => found is not null),
            TypeNames.Scope => TypeNames.Find(model, name) ?? ViewDefinition.RowKinds.Select(kind => model.Find(new ElementId(kind, name))).FirstOrDefault(found => found is not null),
            RangeTypeKind.ConstructorScope => TypeNames.Find(model, name) is { Id.Kind: RangeTypeKind.KindId } range ? range : null,
            _ => null,
        };
    }

    /// <summary>
    /// Finds the names of types, which can be the rows of a table: <c>(jsonb_populate_record(NULL::t, x)).*</c> has the
    /// columns of the table.
    /// </summary>
    public static ImmutableArray<QualifiedName> FindTypes(PgSqlParser.SelectStmt query) =>
        [.. query.Walk().Select(visit => visit.Node).OfType<PgSqlParser.TypeName>().Where(type => type.Names is not [{ String.Sval: CatalogPack.SystemSchema }, ..])
            .Select(type => new QualifiedName([.. type.Names.Select(part => part.String.Sval)])).Distinct().Order()];

    /// <summary>Finds the names after <c>FROM</c>, and nothing else.</summary>
    public static ImmutableArray<QualifiedName> FindRelations(PgSqlParser.SelectStmt query)
    {
        var names = new HashSet<QualifiedName>();
        QueryAnalysis.Of(query, new(UnknownCatalog.Instance, [], name =>
        {
            names.Add(name);
            return new([], IsComplete: false);
        }, _ => []));
        return [.. names.Order()];
    }

    private static ImmutableArray<string> RelationKinds { get; } = [.. ViewDefinition.RowKinds, SequenceKind.KindId];

    private static QuerySource Create(
        ICatalog catalog, Func<string, QualifiedName, Element?> find, ProjectOptions options, Func<QualifiedName, IEnumerable<Element>> findRoutines, ImmutableArray<string>? searchPath = null)
    {
        // The other elements of the project always use its own path.
        var path = searchPath ?? options.SearchPath;
        var project = new ProjectCatalog(catalog, find, options.SearchPath, findRoutines: findRoutines);
        var types = new CallTypes(project, options.SearchPath, _ => null);
        var complete = new ConcurrentDictionary<string, string?>(StringComparer.Ordinal);
        return new(project, path, FindRelation, AttributesOf);

        CatalogAnswer<QueryRelation> FindRelation(QualifiedName name)
        {
            var isComplete = true;
            foreach (var candidate in ProjectOptions.GetCandidates(name, path))
            {
                if (find(TableKind.RelationScope, candidate) is { } element && RelationKinds.Contains(element.Id.Kind))
                {
                    return new([new(element.Id.Name, element.Id, OutputOf(element))], IsComplete: true);
                }

                var known = catalog.FindRelations(candidate);
                isComplete &= known.IsComplete;
                if (known.Items is [var relation, ..])
                {
                    return new([new(relation.Name, null, new([.. relation.Columns.Select(column => new QueryColumn(column.Name, Display(column.Type)))], relation.Kind != CatalogRelationKind.Index))], IsComplete: true);
                }
            }

            return new([], isComplete);
        }

        ImmutableArray<QueryColumn> AttributesOf(QualifiedName type)
        {
            if (type.Parts is not [not CatalogPack.SystemSchema, _])
            {
                return [];
            }

            return find(TypeNames.Scope, type) switch
            {
                { Id.Kind: CompositeTypeKind.KindId } composite => [.. composite.Children.Where(child => child.Id.Kind == AttributeKind.KindId).OrderBy(child => child.Get(AttributeKind.Position))
                    .Select(child => new QueryColumn(child.Id.Name.Name, Complete(child.Get(AttributeKind.Type))))],
                { } table when ViewDefinition.RowKinds.Contains(table.Id.Kind) => OutputOf(table).Columns,
                _ => [],
            };
        }

        QueryOutput OutputOf(Element element) => element.Id.Kind == SequenceKind.KindId
            ? new([new("last_value", "bigint"), new("log_cnt", "bigint"), new("is_called", "boolean")], IsComplete: true)
            : new([.. element.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position)).Select(child => new QueryColumn(child.Id.Name.Name, Complete(child.Get(ColumnKind.Type))))],
                !element.Get(ViewDefinition.HasUnknownColumns));

        string? Complete(string? type) => type is null ? null : complete.GetOrAdd(type, written =>
        {
            if (TypeNames.Parse(written) is not { } parsed)
            {
                return null;
            }

            if (types.Resolve(parsed) is not { } found)
            {
                // A Model does not have the types of extensions, but it has their complete names.
                return parsed.Names.Count > 1 ? SqlTree.NameOf(parsed) : null;
            }

            // The name with its schema, and the length as it is.
            var isArray = parsed.ArrayBounds.Count > 0;
            var element = isArray ? types.ElementOf(found) ?? found : found;
            parsed.Names.Clear();
            parsed.Names.AddRange(element.Parts.Select(part => new PgSqlParser.Node { String = new() { Sval = part } }));
            return SqlTree.NameOf(parsed);
        });

        string Display(QualifiedName type) => type.Name.StartsWith('_') && types.ElementOf(type) is { } element ? SqlTypeNames.ToDisplay(element) + "[]" : SqlTypeNames.ToDisplay(type);
    }
}
