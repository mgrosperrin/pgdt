using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Constraints;

/// <summary>Reads the constraints of <c>CREATE TABLE</c>, those of a column and those of the table.</summary>
internal sealed class ConstraintBinder(ElementBuilder table, ParsedStatement statement, BindingContext context)
{
    /// <summary>PGDT1027: two constraints of a table with the same name.</summary>
    public static readonly DiagnosticDescriptor RepeatedName = new("PGDT1027", DiagnosticSeverity.Error);

    /// <summary>PGDT1028: two primary keys.</summary>
    public static readonly DiagnosticDescriptor SecondPrimaryKey = new("PGDT1028", DiagnosticSeverity.Error);

    /// <summary>PGDT1029: a column twice in a key.</summary>
    public static readonly DiagnosticDescriptor RepeatedKeyColumn = new("PGDT1029", DiagnosticSeverity.Error);

    /// <summary>PGDT1030: a clause such as <c>DEFERRABLE</c> at a place where it means nothing.</summary>
    public static readonly DiagnosticDescriptor MisplacedClause = new("PGDT1030", DiagnosticSeverity.Error);

    /// <summary>PGDT1031: two keys on the same columns, of which PostgreSQL keeps only one.</summary>
    public static readonly DiagnosticDescriptor RedundantKey = new("PGDT1031", DiagnosticSeverity.Error);

    /// <summary>PGDT1032: <c>ON DELETE SET NULL</c> for a column that is not in the foreign key.</summary>
    public static readonly DiagnosticDescriptor WrongDeleteColumn = new("PGDT1032", DiagnosticSeverity.Error);

    /// <summary>PGDT1033: constraints that PostgreSQL names.</summary>
    public static readonly DiagnosticDescriptor Unnamed = new("PGDT1033", DiagnosticSeverity.Info);

    /// <summary>How many constraints have no name so far.</summary>
    public int UnnamedCount { get; private set; }

    /// <summary>Whether a constraint of a column is one of this kind, or says more about the one before.</summary>
    public static bool Handles(ConstrType type) => type is ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrCheck or ConstrType.ConstrForeign or ConstrType.ConstrExclusion
        or ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrNotDeferrable or ConstrType.ConstrAttrDeferred or ConstrType.ConstrAttrImmediate
        or ConstrType.ConstrAttrEnforced or ConstrType.ConstrAttrNotEnforced;

    /// <summary>Reads the constraints that are written after a column.</summary>
    public void BindColumn(string column, IEnumerable<Constraint> constraints)
    {
        Constraint? last = null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var constraint in constraints)
        {
            if (!IsAttribute(constraint.Contype))
            {
                Finish();
                (last, seen) = (constraint.Clone(), new(StringComparer.Ordinal));
                continue;
            }

            Apply(last, constraint, seen);
        }

        Finish();

        void Finish()
        {
            if (last is not null && Handles(last.Contype))
            {
                Bind(last, column);
            }
        }
    }

    /// <summary>Reads a constraint.</summary>
    /// <param name="constraint">It.</param>
    /// <param name="column">The column that it is written after, or <see langword="null"/> for one of the table.</param>
    public void Bind(Constraint constraint, string? column = null)
    {
        CheckClauses(constraint);
        var isUnnamed = constraint.Conname.Length == 0;

        // Nobody writes this character, and the numbers keep the order.
        var name = isUnnamed ? string.Create(CultureInfo.InvariantCulture, $"\u0001{++UnnamedCount:D4}") : constraint.Conname;
        var id = ConstraintKind.IdOf(table.Id.Name, name);
        var span = statement.GetTokenSpan(constraint.Location) ?? statement.Span;
        if (table.HasChild(id))
        {
            context.Diagnostics.Add(new(RepeatedName, context.Locate(span), ConstraintMessages.PGDT1027(table.Id, name)));
            return;
        }

        var element = context.DefineChild(table, id, span)
            .Set(ConstraintKind.IsDeferrable, constraint.Deferrable)
            .Set(ConstraintKind.IsInitiallyDeferred, constraint.Initdeferred);
        element.IsNameGenerated = isUnnamed;
        if (constraint.Contype is ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrExclusion)
        {
            element.Set(IndexDefinition.Included, IndexDefinition.IncludedOf(table.Id.Name, constraint.Including))
                .Set(IndexDefinition.Tablespace, constraint.Indexspace.Length == 0 ? null : constraint.Indexspace);
            IndexDefinition.SetStorage(element, constraint.AccessMethod.Length == 0 ? IndexMethod.OfKey(constraint.WithoutOverlaps) : constraint.AccessMethod, constraint.Options);
        }

        switch (constraint.Contype)
        {
            case ConstrType.ConstrPrimary:
                BindKey(element, constraint, ConstraintKind.PrimaryKey, column is null ? Names(constraint.Keys) : [column]);
                break;
            case ConstrType.ConstrUnique:
                BindKey(element.Set(ConstraintKind.IsNullsNotDistinct, constraint.NullsNotDistinct), constraint, ConstraintKind.Unique, column is null ? Names(constraint.Keys) : [column]);
                break;
            case ConstrType.ConstrCheck:
                element.Set(ConstraintKind.Type, ConstraintKind.Check)
                    .Set(ConstraintKind.Expression, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!))
                    .Set(ConstraintKind.IsNoInherit, constraint.IsNoInherit)
                    .Set(ConstraintKind.IsNotEnforced, !constraint.IsEnforced);
                ScriptPlaces.Record(element, ConstraintKind.Expression.Name, constraint.RawExpr.Unwrap(), statement);
                break;
            case ConstrType.ConstrForeign:
                BindForeignKey(element, constraint, column is null ? Names(constraint.FkAttrs) : [column]);
                break;
            case ConstrType.ConstrExclusion:
                element.Set(ConstraintKind.Type, ConstraintKind.Exclusion)
                    .Set(IndexDefinition.Method, constraint.AccessMethod)
                    .Set(IndexDefinition.Keys, [.. ExclusionKeys(table.Id.Name, constraint).Select(key => key.ToValue())])
                    .Set(IndexDefinition.Predicate, constraint.WhereClause?.Unwrap() is { } where ? PostgresSqlParser.Instance.Deparse(where) : null);
                IndexKey.RecordPlaces(element, constraint.Exclusions.Select(node => node.List.Items[0].IndexElem), constraint.WhereClause, statement);
                IndexDefinition.Check(
                    constraint.AccessMethod, [.. constraint.Exclusions.Select(node => node.List.Items[0].IndexElem)], constraint.Including, constraint.Options, isUnique: false, isExclusion: true,
                    element, statement, context);
                break;
        }
    }

    /// <summary>The keys of an exclusion constraint, each with its operator.</summary>
    public static ImmutableArray<IndexKey> ExclusionKeys(QualifiedName table, Constraint constraint) => [.. constraint.Exclusions.Select(node => node.List.Items).Select(items =>
        IndexKey.Bind(table, items[0].IndexElem, items[1].List.Items is [var schema, var name] ? $"{SqlIdentifier.ToDisplay(schema.String.Sval)}.{name.String.Sval}" : items[1].List.Items[^1].String.Sval))];

    private void BindKey(ElementBuilder element, Constraint constraint, string type, ImmutableArray<string> columns)
    {
        element.Set(ConstraintKind.Type, type)
            .Set(ConstraintKind.Columns, ConstraintKind.ColumnsOf(table.Id.Name, columns))
            .Set(ConstraintKind.IsWithoutOverlaps, constraint.WithoutOverlaps);
        IndexDefinition.Check(IndexMethod.OfKey(constraint.WithoutOverlaps), [], constraint.Including, constraint.Options, isUnique: false, isExclusion: false, element, statement, context);
        if (constraint.WithoutOverlaps && columns.Length < 2)
        {
            context.Diagnostics.Add(new(MisplacedClause, element.Origin, ConstraintMessages.PGDT1030("WITHOUT OVERLAPS")));
        }

        if (columns.GroupBy(name => name, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { Key: var twice })
        {
            context.Diagnostics.Add(new(RepeatedKeyColumn, element.Origin, ConstraintMessages.PGDT1029(twice)));
        }
    }

    private void BindForeignKey(ElementBuilder element, Constraint constraint, ImmutableArray<string> columns)
    {
        var deleteColumns = Names(constraint.FkDelSetCols);
        element.Set(ConstraintKind.Type, ConstraintKind.ForeignKey)
            .Set(ConstraintKind.Columns, ConstraintKind.ColumnsOf(table.Id.Name, columns))
            .Set(ConstraintKind.WrittenReference, [NameOf(constraint.Pktable).ToString(), .. Names(constraint.PkAttrs)])
            .Set(ConstraintKind.IsPeriod, constraint.FkWithPeriod)
            .Set(ConstraintKind.IsMatchFull, constraint.FkMatchtype == "f")
            .Set(ConstraintKind.OnUpdate, ConstraintKind.ActionOf(constraint.FkUpdAction))
            .Set(ConstraintKind.OnDelete, ConstraintKind.ActionOf(constraint.FkDelAction))
            .Set(ConstraintKind.OnDeleteColumns, ConstraintKind.ColumnsOf(table.Id.Name, deleteColumns))
            .Set(ConstraintKind.IsNotEnforced, !constraint.IsEnforced);
        if (deleteColumns.Except(columns, StringComparer.Ordinal).FirstOrDefault() is { } wrong)
        {
            context.Diagnostics.Add(new(WrongDeleteColumn, element.Origin, ConstraintMessages.PGDT1032(wrong)));
        }
    }

    private void CheckClauses(Constraint constraint)
    {
        foreach (var (isUsed, clause) in new[]
        {
            (constraint.Indexname.Length > 0, "USING INDEX"),
            (constraint.SkipValidation && constraint.IsEnforced, "NOT VALID"),
        })
        {
            if (isUsed)
            {
                UnsupportedClause.Report(clause, constraint.Location, statement, context);
            }
        }

        if (constraint.WithoutOverlaps || constraint.FkWithPeriod)
        {
            UnsupportedClause.RequireVersion(18, constraint.WithoutOverlaps ? "WITHOUT OVERLAPS" : "PERIOD", constraint.Location, statement, context);
        }

        if (constraint.Contype is ConstrType.ConstrCheck or ConstrType.ConstrForeign && !constraint.IsEnforced)
        {
            UnsupportedClause.RequireVersion(18, "NOT ENFORCED", constraint.Location, statement, context);
        }
    }

    /// <summary>Adds an attribute to the constraint before it, as PostgreSQL does (<c>transformConstraintAttrs</c>).</summary>
    private void Apply(Constraint? target, Constraint attribute, HashSet<string> seen)
    {
        var isTiming = attribute.Contype is ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrNotDeferrable;
        var isMoment = attribute.Contype is ConstrType.ConstrAttrDeferred or ConstrType.ConstrAttrImmediate;
        var clause = attribute.Contype switch
        {
            ConstrType.ConstrAttrDeferrable => "DEFERRABLE",
            ConstrType.ConstrAttrNotDeferrable => "NOT DEFERRABLE",
            ConstrType.ConstrAttrDeferred => "INITIALLY DEFERRED",
            ConstrType.ConstrAttrImmediate => "INITIALLY IMMEDIATE",
            ConstrType.ConstrAttrEnforced => "ENFORCED",
            _ => "NOT ENFORCED",
        };
        var accepts = isTiming || isMoment
            ? target?.Contype is ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrForeign or ConstrType.ConstrExclusion
            : target?.Contype is ConstrType.ConstrCheck or ConstrType.ConstrForeign;
        if (!accepts || !seen.Add(isTiming ? "timing" : isMoment ? "moment" : "enforced")
            || (attribute.Contype == ConstrType.ConstrAttrNotDeferrable && target!.Initdeferred)
            || (attribute.Contype == ConstrType.ConstrAttrDeferred && seen.Contains("timing") && !target!.Deferrable))
        {
            context.Diagnostics.Add(new(MisplacedClause, context.Locate(statement.GetTokenSpan(attribute.Location) ?? statement.Span), ConstraintMessages.PGDT1030(clause)));
            return;
        }

        switch (attribute.Contype)
        {
            case ConstrType.ConstrAttrDeferrable:
                target!.Deferrable = true;
                break;
            case ConstrType.ConstrAttrDeferred:
                (target!.Deferrable, target.Initdeferred) = (true, true);
                break;
            case ConstrType.ConstrAttrNotEnforced:
                (target!.IsEnforced, target.SkipValidation) = (false, true);
                break;
        }
    }

    private static bool IsAttribute(ConstrType type) => Handles(type) && type is not (ConstrType.ConstrPrimary or ConstrType.ConstrUnique or ConstrType.ConstrCheck or ConstrType.ConstrForeign or ConstrType.ConstrExclusion);

    private static QualifiedName NameOf(RangeVar table) => table.Schemaname.Length == 0 ? new(table.Relname) : new(table.Schemaname, table.Relname);

    private static ImmutableArray<string> Names(IEnumerable<Node> names) => [.. names.Select(name => name.String.Sval)];
}
