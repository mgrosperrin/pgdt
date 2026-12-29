using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;
using QuerySource = PGDT.Elements.Queries.QuerySource;

namespace PGDT.Elements.Routines;

/// <summary>
/// The tables, columns and functions in the body of a function in PL/pgSQL. PostgreSQL only looks for them during a call, so
/// what is wrong is a warning, and what is not certain is nothing.
/// </summary>
internal sealed class PlpgsqlBody
{
    private const string Record = "record";

    // What the functions of triggers have (pl_comp.c).
    private static readonly ImmutableArray<QueryColumn> TriggerVariables =
    [
        new("tg_name", "name"), new("tg_when", "text"), new("tg_level", "text"), new("tg_op", "text"), new("tg_relid", "oid"), new("tg_relname", "name"),
        new("tg_table_name", "name"), new("tg_table_schema", "name"), new("tg_nargs", "integer"), new("tg_argv", "text[]"), new("tg_event", "text"), new("tg_tag", "text"),
    ];

    private readonly ElementBuilder _routine;
    private readonly ResolutionContext _context;
    private readonly ImmutableArray<string> _path;
    private readonly PlpgsqlQueries _body;
    private readonly string _text;
    private readonly QuerySource _source;
    private readonly HashSet<string> _created = new(StringComparer.Ordinal);
    private readonly HashSet<string> _literals = new(StringComparer.OrdinalIgnoreCase);

    private PlpgsqlBody(ElementBuilder routine, ResolutionContext context, ImmutableArray<string> path, PlpgsqlQueries body, string text)
    {
        _routine = routine;
        _context = context;
        _path = path;
        _body = body;
        _text = text;
        foreach (var node in body.Queries.SelectMany(query => query.Statement.Statement.Walk().Select(visit => visit.Node).Prepend(query.Statement.Statement)))
        {
            // A table that the body makes, changes or removes is not the one of the project.
            switch (node)
            {
                case CreateStmt { Relation: { } table }:
                    _created.Add(table.Relname);
                    break;
                case CreateTableAsStmt { Into.Rel: { } table }:
                    _created.Add(table.Relname);
                    break;
                case SelectStmt { IntoClause.Rel: { } table }:
                    _created.Add(table.Relname);
                    break;
                case AlterTableStmt { Relation: { } table }:
                    _created.Add(table.Relname);
                    break;
                case ViewStmt { View: { } view }:
                    _created.Add(view.Relname);
                    break;
                case RenameStmt rename:
                    _created.Add(rename.Newname);
                    break;
                case A_Const { Sval.Sval: { } literal }:
                    _literals.Add(literal);
                    break;
                default:
                    break;
            }
        }

        var source = QuerySources.Of(context, path);
        var isTrigger = routine.Get(RoutineDefinition.Returns) == "trigger";
        _source = source with
        {
            FindRelation = name => IsMadeByBody(name) ? new([], IsComplete: false)

                // REFERENCING gives names to the rows, and only the trigger tells them.
                : source.FindRelation(name) is var answer && isTrigger && name.Parts.Length == 1 && !answer.IsFound ? new([], IsComplete: false) : answer,
        };
    }

    /// <summary>Reports what does not exist, and records what the function uses.</summary>
    /// <param name="routine">The function.</param>
    /// <param name="result">Its body.</param>
    /// <param name="context">The project.</param>
    /// <param name="path">Where the names without a schema are.</param>
    /// <param name="isCertain">Whether the caller cannot change it.</param>
    public static void Resolve(ElementBuilder routine, PlpgsqlParseResult result, ResolutionContext context, ImmutableArray<string> path, bool isCertain)
    {
        if (PlpgsqlQueries.Read(result) is { } body)
        {
            new PlpgsqlBody(routine, context, path, body, result.Content).Resolve(isCertain);
        }
    }

    private void Resolve(bool isCertain)
    {
        var element = _routine.Build();

        // A body can choose itself where its names are, and nobody knows which statements come after.
        var isChecked = isCertain && _context.Options.CheckPlpgsqlBodies && !_text.Contains("search_path", StringComparison.OrdinalIgnoreCase);
        var parameters = GetVariables(element);

        // The columns of a record are those of its queries, which can use other records.
        var rows = _body.Variables.Where(variable => variable.Value == Record).Select(variable => (variable.Key, Output: OutputOf(_body.SourcesOf(variable.Key), parameters)))
            .Where(row => row.Output is not null).ToImmutableDictionary(row => row.Key, row => row.Output!, StringComparer.Ordinal);
        parameters = parameters with { Rows = parameters.Rows.SetItems(rows) };

        // The names that each statement can see, unless the body says which one it wants.
        ImmutableHashSet<string> always = _body.ChoosesNames ? []
            : [.. RoutineDefinition.ArgumentsOf(element).Select(argument => argument.Name).OfType<string>(), .. _body.OuterVariables, "found"];
        var position = BodyPosition.Parse(element.Get(RoutineDefinition.BodyPosition));
        var source = SourceText.From(_text);
        var dependencies = new List<Dependency>();
        var problems = new HashSet<(DiagnosticDescriptor, Core.Messages.Message, SourceLocation?)>();
        var rowColumns = ImmutableArray.CreateBuilder<string>();
        foreach (var query in _body.Queries)
        {
            var statement = query.Statement.Statement;
            if (!QueryAnalysis.CanRead(statement))
            {
                continue;
            }

            var found = new ResolutionContext(_context.Symbols, _context.Options, _context.Parent, _context.Services);
            var analysis = QueryAnalysis.Of(statement, _source, parameters);
            QueryResolver.AddDependencies(analysis, _routine.Id, _routine.Origin, found);
            AddRowColumns(query, statement, analysis);
            new ExpressionResolver(_routine, table: null, found, query: analysis, body: new(_path, Locate)).Resolve(statement);
            dependencies.AddRange(found.Dependencies);
            if (!isChecked || query.IsTolerated)
            {
                continue;
            }

            foreach (var (name, location) in FindConflicts(statement, analysis, always.Except(query.HiddenVariables), parameters))
            {
                Report(QueryProblems.ColumnOrVariable, QueryMessages.PGDT2071(name), Locate(location));
            }

            foreach (var (descriptor, message, location) in analysis.Problems.Where(problem => !IsVariable(statement, problem.Location)))
            {
                Report(descriptor, message, Locate(location));
            }

            foreach (var diagnostic in found.Diagnostics.ToImmutable())
            {
                Report(diagnostic.Descriptor, diagnostic.Message, diagnostic.Location);
            }

            SourceLocation? Locate(int location) =>
                (query.Statement.GetNameSpan(location) ?? query.Statement.GetTokenSpan(location)) is { } span && query.ToBody(span) is { } place ? InScript(place) : null;
        }

        foreach (var (variable, column, span) in isChecked ? _body.WrittenColumns : [])
        {
            if (variable is QueryAnalysis.NewRow or QueryAnalysis.OldRow)
            {
                AddRowColumn(variable, column, span);
            }
            else if (ColumnsOf(variable, parameters) is { IsEmpty: false } columns && !columns.Contains(column))
            {
                Report(QueryProblems.UnknownColumn, QueryMessages.PGDT2036(new QualifiedName(variable, column).ToString()), InScript(span));
            }
        }

        foreach (var dependency in dependencies.Where(dependency => !dependency.DependsOn.Equals(_routine.Id)))
        {
            _context.AddDependency(dependency.Dependent, dependency.DependsOn, DependencyKind.Soft, dependency.IsBreakable, dependency.Location);
        }

        _routine.Set(RoutineDefinition.RowColumns, rowColumns.ToImmutable());

        void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message, SourceLocation? location)
        {
            if (problems.Add((descriptor, message, location)))
            {
                _context.Diagnostics.Add(new(descriptor, location ?? _routine.Origin, message) { Severity = DiagnosticSeverity.Warning });
            }
        }

        SourceLocation? InScript(TextSpan span) => position is not null && _routine.Origin is { } origin && span.End <= source.Length ? position.Locate(source, span, origin) : null;

        // Only a trigger tells what NEW and OLD have.
        void AddRowColumns(EmbeddedQuery query, IMessage statement, QueryAnalysis analysis)
        {
            if (!isChecked || query.IsTolerated)
            {
                return;
            }

            // Also (NEW).a.
            var columns = statement.Walk().Select(visit => visit.Node).SelectMany(node => node switch
            {
                ColumnRef { Fields: [{ String.Sval: { } row }, { String.Sval: { } part }] } column when !analysis.Uses.ContainsKey(column) => [(Row: row, Part: part, column.Location)],
                A_Indirection { Arg.ColumnRef: { Fields: [{ String.Sval: { } row }] } column, Indirection: [{ String.Sval: { } part }, ..] } => [(row, part, column.Location)],
                _ => Array.Empty<(string Row, string Part, int Location)>(),
            });
            foreach (var column in columns.Where(column => column.Row is QueryAnalysis.NewRow or QueryAnalysis.OldRow))
            {
                if (query.Statement.GetNameSpan(column.Location) is { } span && query.ToBody(span) is { } where)
                {
                    AddRowColumn(column.Row, column.Part, where);
                }
            }
        }

        void AddRowColumn(string row, string column, TextSpan place)
        {
            if (!_body.IsOpaque(row) && string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{place.Start}:{place.Length}:{new QualifiedName(row, column)}") is var text && !rowColumns.Contains(text))
            {
                rowColumns.Add(text);
            }
        }
    }

    /// <summary>The names that are at the same time a column and a variable.</summary>
    private IEnumerable<(string Name, int Location)> FindConflicts(IMessage statement, QueryAnalysis analysis, ImmutableHashSet<string> variables, QueryParameters parameters)
    {
        var nodes = statement.Walk().Select(visit => visit.Node).Prepend(statement).ToList();

        // ORDER BY and DISTINCT ON look at the names of the result first.
        var results = nodes.OfType<SelectStmt>().SelectMany(select => select.SortClause.Select(sort => sort.SortBy?.Node?.ColumnRef).Concat(select.DistinctClause.Select(node => node.ColumnRef))
            .Where(column => column?.Fields is [{ String.Sval: { } name }] && select.TargetList.Any(target => (target.ResTarget?.Name is { Length: > 0 } alias ? alias : target.ResTarget?.Val?.ColumnRef?.Fields[^1].String?.Sval) == name))).ToHashSet();
        foreach (var column in nodes.OfType<ColumnRef>().Where(column => analysis.Uses.TryGetValue(column, out var use) && use.Item.Number > 0 && !results.Contains(column)))
        {
            if (column.Fields is [{ String.Sval: { } name }] && variables.Contains(name))
            {
                yield return (name, column.Location);
            }
            else if (column.Fields is [{ String.Sval: { } row }, { String.Sval: { } part }] && variables.Contains(row) && ColumnsOf(row, parameters).Contains(part))
            {
                yield return (new QualifiedName(row, part).ToString(), column.Location);
            }
        }

        // The columns after ON CONFLICT are expressions too.
        foreach (var conflict in nodes.OfType<InferClause>())
        {
            foreach (var element in conflict.IndexElems.Select(node => node.IndexElem).Where(element => element?.Name is { Length: > 0 } name && variables.Contains(name)))
            {
                yield return (element.Name, conflict.Location);
            }
        }
    }

    /// <summary>The columns of a variable, or nothing when they are not known.</summary>
    private ImmutableArray<string> ColumnsOf(string variable, QueryParameters parameters) =>
        parameters.Rows.TryGetValue(variable, out var output) ? output.IsComplete ? [.. output.Columns.Select(column => column.Name)] : []
        : parameters.Columns.FirstOrDefault(column => column.Name == variable)?.Type is { } type && type != Record && TypeNames.NameOf(type).Name is { } name ? [.. _source.AttributesOf(name).Select(column => column.Name)]
        : [];

    /// <summary>A name before a dot can be a table for the query and a variable for PL/pgSQL, which then looks at both.</summary>
    private bool IsVariable(IMessage statement, int location) =>
        statement.Walk().Select(visit => visit.Node).OfType<ColumnRef>().FirstOrDefault(column => column.Location == location) is { Fields: [{ String.Sval: { } first }, _, ..] }
        && (_body.Variables.ContainsKey(first) || _body.Labels.Contains(first))
        && statement.Walk().Select(visit => visit.Node).OfType<RangeVar>().Any(table => (table.Alias?.Aliasname ?? table.Relname) == first);

    /// <summary>Whether a table can exist only during the call: PGDT cannot tell what it has.</summary>
    private bool IsMadeByBody(QualifiedName name) =>
        _created.Contains(name.Name) || name.Parts[0].StartsWith("pg_temp", StringComparison.Ordinal)
        || (_literals.Any(literal => literal.Contains(name.Name, StringComparison.OrdinalIgnoreCase)) && _literals.Any(literal => literal.Contains("table", StringComparison.OrdinalIgnoreCase)));

    private QueryOutput? OutputOf(ImmutableArray<EmbeddedQuery> queries, QueryParameters parameters)
    {
        ImmutableArray<QueryOutput> outputs = [.. queries.Select(query => QueryAnalysis.CanRead(query.Statement.Statement) ? QueryAnalysis.Of(query.Statement.Statement, _source, parameters).Output : QueryOutput.Unknown)];

        // A row with one row in it can give its columns.
        return outputs.IsEmpty || outputs.Any(output => !output.IsComplete || output.Columns is [{ Type: null }]) ? null
            : new([.. outputs.SelectMany(output => output.Columns).GroupBy(column => column.Name, StringComparer.Ordinal)
                .Select(columns => columns.Select(column => column.Type).Distinct().ToList() is [var type] ? new QueryColumn(columns.Key, type) : new QueryColumn(columns.Key, null))], IsComplete: true);
    }

    private QueryParameters GetVariables(Element element)
    {
        var parameters = RoutineQueries.ParametersOf(element);
        var known = new Dictionary<string, string?>(StringComparer.Ordinal);
        var rows = ImmutableDictionary.CreateBuilder<string, QueryOutput>(StringComparer.Ordinal);
        foreach (var argument in RoutineDefinition.ArgumentsOf(element).Where(argument => !argument.IsInput && argument.Name is not null))
        {
            known[argument.Name!] = argument.Type;
        }

        if (element.Get(RoutineDefinition.Returns) is "trigger" or "event_trigger")
        {
            foreach (var variable in TriggerVariables)
            {
                known[variable.Name] = variable.Type;
            }
        }

        foreach (var (name, written) in _body.Variables)
        {
            known[name] = known.ContainsKey(name) || parameters.Columns.Any(parameter => parameter.Name == name) ? null : TypeOf(name, written);
        }

        foreach (var (name, target) in _body.Aliases)
        {
            known[name] = target[0] == '$' && int.TryParse(target.AsSpan(1), out var number) && number >= 1 && number <= parameters.Columns.Length ? parameters.Columns[number - 1].Type : Find(target);
        }

        // A variable hides the parameter that has its name.
        var columns = parameters.Columns.Select(parameter => known.ContainsKey(parameter.Name) ? parameter with { Name = "" } : parameter);
        return parameters with { Columns = [.. columns, .. known.Select(variable => new QueryColumn(variable.Key, variable.Value))], Count = parameters.Columns.Length, Labels = [.. _body.Labels], Rows = rows.ToImmutable() };

        string? Find(string name) => known.TryGetValue(name, out var type) ? type : parameters.Columns.FirstOrDefault(parameter => parameter.Name == name)?.Type;

        string? TypeOf(string variable, string? written)
        {
            if (written is null || written.Equals(Record, StringComparison.OrdinalIgnoreCase))
            {
                return written is null ? null : Record;
            }

            if (DeclaredTypes.ReadReference(written) is var (name, isRow))
            {
                var relation = isRow ? name : name?.Qualifier;
                if (relation is null)
                {
                    return name is null ? null : Find(name.Name);
                }

                if (_source.FindRelation(relation).Items is not [var table, ..])
                {
                    return null;
                }

                if (isRow)
                {
                    rows[variable] = table.Output;
                    return Record;
                }

                return table.Output.Columns.FirstOrDefault(column => column.Name == name!.Name)?.Type;
            }

            return SqlTree.ParseNode($"NULL::{written}") is TypeCast cast
                && QueryAnalysis.Of(new SelectStmt { TargetList = { new Node { ResTarget = new() { Val = new() { TypeCast = cast } } } } }, _source).Output.Columns is [{ Type: { } type }] ? type : null;
        }
    }
}
