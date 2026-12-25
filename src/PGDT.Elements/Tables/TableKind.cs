using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Sequences;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>A table. Its columns are children, with everything that is about one column.</summary>
public sealed class TableKind : IStatementBinder, ITemplateExpander, IImplicitElementSource, ICatalogReader, IElementPlanner, IElementRenamer, IComparisonGuard
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "table";

    /// <summary>The set of names that tables, views, sequences and indexes share.</summary>
    public const string RelationScope = "relation";

    /// <summary>PGDT0018: what a database says about a table, and PGDT cannot write yet.</summary>
    public static readonly DiagnosticDescriptor UnreadClauses = new("PGDT0018", DiagnosticSeverity.Warning);

    /// <summary>PGDT1025: two columns with the same name.</summary>
    public static readonly DiagnosticDescriptor RepeatedColumn = new("PGDT1025", DiagnosticSeverity.Error);

    /// <summary>The clauses <c>LIKE</c>, until the tables that they copy are known.</summary>
    internal static readonly ElementProperty<ImmutableArray<string>> Templates =
        ElementProperty.TextList("templates", TableMessages.TableDisplayName(), PropertyComparison.NotCompared);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TableMessages.TableDisplayName();

    /// <inheritdoc />
    public string NameScope => RelationScope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Templates];

    /// <inheritdoc />
    public string DocumentationPage => "objects/tables.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectTable)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(TableKind), "tables.sql", (row, context) =>
        {
            var table = context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)));
            table.Comment = row.IsDBNull(4) ? null : row.GetString(4);
            if (row.GetFieldValue<string[]>(5) is { Length: > 0 } clauses)
            {
                context.Diagnostics.Add(new(UnreadClauses, null, TableMessages.PGDT0018(table.Id, string.Join(", ", clauses))));
            }
        }),
    ];

    /// <summary>A table is also the type of its rows.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [new(TypeNames.Scope, element.Id.Name) { IsReference = true }];
    }

    /// <summary>The id of a table.</summary>
    public static ElementId IdOf(QualifiedName name) => new(KindId, name);

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(NameScope, new([.. comment.Object.List.Items.Select(item => item.String.Sval)])) { Kind = KindId }, statement.GetNameSpanAfter("TABLE"))
                .Comment = comment.Comment;
            return;
        }

        var create = (CreateStmt)statement.Statement;
        CheckClauses(create, statement, context);
        var table = context.Define(
            IdOf(context.QualifyNew(create.Relation.Schemaname, create.Relation.Relname)), statement.GetNameSpan(create.Relation.Location) ?? statement.Span);
        var constraints = new ConstraintBinder(table, statement, context);
        var notNull = new List<Constraint>();
        var templates = new List<TableTemplate>();
        var position = 0;
        foreach (var node in create.TableElts)
        {
            if (node.ColumnDef is { } column)
            {
                if (table.HasChild(ColumnKind.IdOf(table.Id.Name, column.Colname)))
                {
                    context.Diagnostics.Add(new(RepeatedColumn, context.Locate(statement.GetTokenSpan(column.Location) ?? statement.Span), TableMessages.PGDT1025(table.Id, column.Colname)));
                    continue;
                }

                ColumnKind.Bind(table, column, ++position, statement, context);
                constraints.BindColumn(column.Colname, column.Constraints.Select(item => item.Constraint));
            }
            else if (node.TableLikeClause is { } like)
            {
                var name = like.Relation.Schemaname.Length == 0 ? new QualifiedName(like.Relation.Relname) : new(like.Relation.Schemaname, like.Relation.Relname);
                templates.Add(new(++position, (TableTemplate.Part)like.Options, name));
            }
            else if (node.Constraint is { } constraint)
            {
                switch (constraint.Contype)
                {
                    case ConstrType.ConstrNotnull:
                        notNull.Add(constraint);
                        break;
                    default:
                        constraints.Bind(constraint);
                        break;
                }
            }
        }

        table.Set(Templates, [.. templates.Select(template => template.ToString())]);
        foreach (var constraint in notNull)
        {
            ColumnKind.BindNotNull(table, constraint, statement, context);
        }

        foreach (var item in table.Children.Where(child => child.Get(ColumnKind.NotNullName) is not null).OrderBy(child => child.Get(ColumnKind.Position)))
        {
            var name = item.Get(ColumnKind.NotNullName)!;
            if (table.HasChild(ConstraintKind.IdOf(table.Id.Name, name)) || table.Children.Any(other => other.Get(ColumnKind.NotNullName) == name && other.Get(ColumnKind.Position) < item.Get(ColumnKind.Position)))
            {
                context.Diagnostics.Add(new(ConstraintBinder.RepeatedName, item.Origin, ConstraintMessages.PGDT1027(table.Id, name)));
            }
        }

        if (constraints.UnnamedCount > 0)
        {
            context.Diagnostics.Add(new(ConstraintBinder.Unnamed, table.Origin, ConstraintMessages.PGDT1033(table.Id, constraints.UnnamedCount)));
        }
    }

    /// <summary>The tables that <c>LIKE</c> copies.</summary>
    public ImmutableArray<ElementTarget> GetTemplates(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return [.. element.Get(Templates).Select(text => TableTemplate.Parse(text).Target)];
    }

    /// <summary>Copies them.</summary>
    public void Expand(ElementBuilder element, ExpansionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);

        // From the last one, so that the positions of the others stay right.
        foreach (var template in element.Get(Templates).Select(TableTemplate.Parse).Reverse())
        {
            template.Expand(element, context);
        }

        element.Set(Templates, []);
    }

    /// <summary>The sequences of the <c>serial</c> columns.</summary>
    public IEnumerable<ElementBuilder> GetImplicitElements(Element element, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var taken = new HashSet<QualifiedName>();
        foreach (var column in element.Children.Where(child => child.Get(ColumnKind.SerialType) is not null).OrderBy(child => child.Get(ColumnKind.Position)))
        {
            var name = GeneratedName.Find(element.Id.Name.Name, column.Id.Name.Name, "seq",
                candidate => element.Id.Name.Qualifier!.Append(candidate) is var full && (context.IsUsed(RelationScope, full) || !taken.Add(full)));
            yield return SequenceKind.Set(
                new(new(SequenceKind.KindId, element.Id.Name.Qualifier!.Append(name))) { ImpliedBy = column.Id, Origin = column.Origin },
                SequenceOptions.Default(column.Get(ColumnKind.SerialType)!)).Set(SequenceKind.OwnedBy, column.Id);
        }
    }

    /// <summary>The order of the columns counts where an expression writes a row.</summary>
    public IEnumerable<ComparisonProblem> Check(Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return RowOrder.Check(source, target, ColumnKind.KindId, ColumnKind.Position, context);
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", TableMessages.PlanRenameTable(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", TableMessages.PlanMoveTable(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        switch (difference.Kind)
        {
            case DifferenceKind.Drop:
                yield return new(id, OperationKind.Drop, $"DROP TABLE {id.Name.ToSql()}", TableMessages.PlanDropTable(id))
                {
                    DataLoss = TableMessages.RiskRows(id),
                    DataLossCondition = $"EXISTS (SELECT FROM {difference.Target!.Id.Name.ToSql()})",
                    DataLossTables = [difference.Target.Id.Name],
                };
                yield break;
            case DifferenceKind.Create:
                var columns = difference.Source!.Children.Where(child => child.Id.Kind == ColumnKind.KindId)
                    .OrderBy(column => column.Get(ColumnKind.Position)).Select(ColumnKind.Definition);
                var constraints = difference.Source.Children.Where(child => child.Id.Kind == ConstraintKind.KindId && child.Get(ConstraintKind.Type) != ConstraintKind.ForeignKey)
                    .OrderBy(constraint => constraint.Get(ConstraintKind.Type) switch { ConstraintKind.PrimaryKey => 0, ConstraintKind.Unique => 1, ConstraintKind.Exclusion => 2, _ => 3 }).Select(ConstraintKind.Definition);
                yield return new(id, OperationKind.Create, $"CREATE TABLE {id.Name.ToSql()} ({string.Join(',', columns.Concat(constraints).Select(line => $"\n    {line}"))}\n)", TableMessages.PlanCreateTable(id));
                break;
        }

        if (difference.Kind == DifferenceKind.Create ? difference.Source!.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON TABLE {id.Name.ToSql()} IS {SqlLiteral.Quote(difference.Source!.Comment)}", TableMessages.PlanCommentTable(id));
        }
    }

    private static void CheckClauses(CreateStmt create, ParsedStatement statement, BindingContext context)
    {
        UnsupportedClause.CheckPersistence(create.Relation, statement, context);
        foreach (var (isUsed, clause) in new[]
        {
            (create.Partbound is not null, "PARTITION OF"),
            (create.InhRelations.Count > 0 && create.Partbound is null, "INHERITS"),
            (create.Partspec is not null, "PARTITION BY"),
            (create.OfTypename is not null, "OF"),
            (create.Options.Count > 0, "WITH"),
            (create.Tablespacename.Length > 0, "TABLESPACE"),
            (create.AccessMethod.Length > 0, "USING"),
        })
        {
            if (isUsed)
            {
                UnsupportedClause.Report(clause, create.Relation.Location, statement, context);
            }
        }
    }
}
