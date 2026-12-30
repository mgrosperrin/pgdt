using System.Collections.Immutable;
using System.Globalization;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>Another type with conditions on its values. The conditions are its children.</summary>
public sealed class DomainKind : IElementKind, IStatementBinder, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "domain";

    /// <summary>The type under it, with its length.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", TypeMessages.DomainPropertyType(), PropertyComparison.TypeName);

    /// <summary>The collation, when it is not the one of the type.</summary>
    public static readonly ElementProperty<string?> Collation = ElementProperty.Text("collation", TypeMessages.DomainPropertyCollation());

    /// <summary>Whether NULL is refused.</summary>
    public static readonly ElementProperty<bool> IsNotNull = ElementProperty.Flag("isNotNull", TypeMessages.DomainPropertyNotNull());

    /// <summary>The default value of the columns that do not have another one.</summary>
    public static readonly ElementProperty<string?> Default = ElementProperty.Sql("default", TypeMessages.DomainPropertyDefault());

    /// <summary>PGDT1042: a clause that a domain does not have, or has twice.</summary>
    public static readonly DiagnosticDescriptor WrongClause = new("PGDT1042", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.DomainDisplayName();

    /// <inheritdoc />
    public string NameScope => TypeNames.Scope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Type, Collation, IsNotNull, Default, ScriptPlaces.Property];

    /// <inheritdoc />
    public bool IsUsedAsWhole => true;

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateDomainStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectDomain)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(DomainKind), "domains.sql", (row, context) =>
    {
        // As in a script: NULL only counts when it hides the default value of a domain under this one.
        var value = row.IsDBNull(8) || (!row.GetBoolean(9) && ColumnKind.IsNull(row.GetString(8))) ? null : row.GetString(8);
        context.Define(IdOf(new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
            .Set(Type, row.GetString(4))
            .Set(Collation, row.IsDBNull(5) ? null : new QualifiedName(row.GetString(5), row.GetString(6)).ToString())
            .Set(IsNotNull, row.GetBoolean(7))
            .Set(Default, value)
            .Comment = row.IsDBNull(10) ? null : row.GetString(10);
    })];

    /// <summary>The id of a domain.</summary>
    public static ElementId IdOf(QualifiedName name) => new(KindId, name);

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(TypeNames.TargetOf(comment.Object.TypeName) with { Kind = KindId }, statement.GetNameSpanAfter("DOMAIN")).Comment = comment.Comment;
            return;
        }

        var create = (CreateDomainStmt)statement.Statement;
        var domain = context.Define(IdOf(TypeNames.Qualify(create.Domainname, context)), statement.GetNameSpanAfter("DOMAIN"));
        domain.Set(Type, PostgresSqlParser.Instance.Deparse(create.TypeName));
        if (create.CollClause is { } collate)
        {
            domain.Set(Collation, new QualifiedName([.. collate.Collname.Select(part => part.String.Sval)]).ToString());
        }

        string? nullability = null;
        var unnamed = 0;
        foreach (var constraint in create.Constraints.Select(node => node.Constraint))
        {
            var span = statement.GetTokenSpan(constraint.Location) ?? statement.Span;
            switch (constraint.Contype)
            {
                case ConstrType.ConstrDefault:
                    if (domain.Get(Default) is not null)
                    {
                        Report("DEFAULT ... DEFAULT", span);
                    }

                    domain.Set(Default, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!));
                    ScriptPlaces.Record(domain, Default.Name, constraint.RawExpr.Unwrap(), statement);
                    break;
                case ConstrType.ConstrNotnull or ConstrType.ConstrNull:
                    var word = constraint.Contype == ConstrType.ConstrNull ? "NULL" : "NOT NULL";
                    if ((nullability ??= word) != word)
                    {
                        Report("NULL ... NOT NULL", span);
                    }

                    if (constraint.Contype == ConstrType.ConstrNotnull && constraint.Conname.Length > 0 && constraint.Conname != GeneratedName.Make(domain.Id.Name.Name, null, "not_null"))
                    {
                        // Before PostgreSQL 17, the name is lost.
                        UnsupportedClause.Report("CONSTRAINT ... NOT NULL", constraint.Location, statement, context);
                    }

                    if (nullability == word && domain.Get(IsNotNull))
                    {
                        // PostgreSQL 18 refuses it.
                        Report("NOT NULL ... NOT NULL", span);
                    }

                    domain.Set(IsNotNull, word == "NOT NULL");
                    break;
                case ConstrType.ConstrCheck:
                    var isUnnamed = constraint.Conname.Length == 0;
                    if (constraint.IsNoInherit)
                    {
                        Report("CHECK ... NO INHERIT", span);
                    }

                    // Nobody writes this character, and the numbers keep the order.
                    var id = DomainConstraintKind.IdOf(domain.Id.Name, isUnnamed ? string.Create(CultureInfo.InvariantCulture, $"\u0001{++unnamed:D4}") : constraint.Conname);
                    if (domain.HasChild(id))
                    {
                        context.Diagnostics.Add(new(ConstraintBinder.RepeatedName, context.Locate(span), ConstraintMessages.PGDT1027(domain.Id, id.Name.Name)));
                        break;
                    }

                    var check = context.DefineChild(domain, id, span).Set(DomainConstraintKind.Expression, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!));
                    ScriptPlaces.Record(check, DomainConstraintKind.Expression.Name, constraint.RawExpr.Unwrap(), statement);
                    check.IsNameGenerated = isUnnamed;
                    break;
                default:
                    Report(NameOf(constraint.Contype), span);
                    break;
            }
        }

        if (unnamed > 0)
        {
            context.Diagnostics.Add(new(ConstraintBinder.Unnamed, domain.Origin, ConstraintMessages.PGDT1033(domain.Id, unnamed)));
        }

        void Report(string clause, TextSpan span) => context.Diagnostics.Add(new(WrongClause, context.Locate(span), TypeMessages.PGDT1042(domain.Id, clause)));

        static string NameOf(ConstrType type) => type switch
        {
            ConstrType.ConstrPrimary => "PRIMARY KEY",
            ConstrType.ConstrUnique => "UNIQUE",
            ConstrType.ConstrExclusion => "EXCLUDE",
            ConstrType.ConstrForeign => "REFERENCES",
            ConstrType.ConstrGenerated or ConstrType.ConstrIdentity => "GENERATED",
            ConstrType.ConstrAttrDeferrable or ConstrType.ConstrAttrNotDeferrable => "DEFERRABLE",
            ConstrType.ConstrAttrDeferred or ConstrType.ConstrAttrImmediate => "INITIALLY",
            _ => "ENFORCED",
        };
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var places = ScriptPlaces.Take(element);
        var values = new ExpressionResolver(element, table: null, context);
        TypeNames.Resolve(element, Type, Collation, values);
        var type = element.Get(Type)!;
        if (element.Get(Default) is { } value)
        {
            element.Set(Default, ColumnKind.IsNull(value) && !values.IsDomain(type) ? null : values.ResolveDefault(value, type, places.Of(Default.Name, () => SqlTree.ParseNode(value))));
            return;
        }

        // PostgreSQL copies the default value of the domain under this one.
        for (var steps = 0; steps < 100 && !TypeNames.NameOf(type).IsArray && values.FindOwner(type) is { } other && other.Id.Kind == KindId; steps++)
        {
            type = other.Get(Type)!;
            if (other.Get(Default) is { } inherited)
            {
                element.Set(Default, ColumnKind.IsNull(inherited) && !values.IsDomain(type) ? null : values.Resolve(inherited));
                return;
            }
        }
    }

    /// <summary>PostgreSQL adds casts to a default value.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return ReferenceEquals(definition, Default) && source.Get(Default) is { } wanted && target.Get(Default) is { } current
            ? ColumnKind.CompareDefaults(wanted, TypeNames.BaseOf(source.Get(Type)!, context.Source), current, TypeNames.BaseOf(target.Get(Type)!, context.Target), context)
            : null;
    }

    /// <inheritdoc />
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, Default);

    /// <summary>
    /// PostgreSQL never changes the type of a domain. It cannot check again the values that are inside others, such as
    /// the items of an array.
    /// </summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var isStricter = (difference.Find(IsNotNull) is not null && difference.Source!.Get(IsNotNull))
            || difference.Children.Any(child => child.Source is not null && (child.Kind == DifferenceKind.Create || child.Find(DomainConstraintKind.Expression) is not null || child.Find(DomainConstraintKind.IsNotValidated) is not null));
        return difference.Find(Type) is not null || difference.Find(Collation) is not null
            || (isStricter && !TypeNames.FindColumns(difference.Target!, context, onlyInside: true).IsEmpty);
    }

    /// <inheritdoc />
    public ReplacedElement? SetAside(Difference difference, PlanningContext context) => TypeNames.SetAside(difference, "DOMAIN", context);

    /// <summary>A default value can go and come back. The type under the domain cannot.</summary>
    public ImmutableArray<ElementProperty> GetReattached(Element current, Element replaced, bool isBeside, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(replaced);
        return current.Get(Default) is not null && !TypeNames.IsAbout(current.Get(Type)!, replaced) && !TypeNames.IsCollation(current.Get(Collation), replaced) ? [Default] : [];
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names);
        element.Set(Default, sql.InExpression(element.Get(Default), before.Get(Type)))
            .Set(Type, sql.InType(element.Get(Type)))
            .Set(Collation, sql.InName("collation", element.Get(Collation)));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [TypeOperations.Rename(element, newId, "DOMAIN")];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [TypeOperations.Move(element, newId, "DOMAIN")];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var domain = $"ALTER DOMAIN {id.Name.ToSql()}";
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP DOMAIN {difference.Target!.Id.Name.ToSql()}", TypeMessages.PlanDropType(id));
            yield break;
        }

        if (difference.Kind == DifferenceKind.Create)
        {
            yield return new(id, OperationKind.Create, Definition(difference.Source!), TypeMessages.PlanCreateType(id));
        }

        foreach (var operation in TypeOperations.Comment(difference, "DOMAIN"))
        {
            yield return operation;
        }

        if (difference.Kind != DifferenceKind.Alter)
        {
            yield break;
        }

        if (difference.Find(Default) is { } changed)
        {
            var value = difference.Source!.Get(Default);
            if (value is not null && !changed.Leaves.IsEmpty)
            {
                yield return new(id, OperationKind.Alter, $"{domain} DROP DEFAULT", TypeMessages.PlanDomainDefault(id)) { Leaves = changed.Leaves };
            }

            yield return new(id, OperationKind.Alter, value is null ? $"{domain} DROP DEFAULT" : $"{domain} SET DEFAULT {ColumnKind.DefaultOf(value)}", TypeMessages.PlanDomainDefault(id))
            {
                Reason = changed.IsUnverifiable ? TableMessages.ReasonUnsureDefault() : null,
            };
        }

        if (difference.Find(IsNotNull) is not null)
        {
            var isNotNull = difference.Source!.Get(IsNotNull);
            yield return new(id, OperationKind.Alter, $"{domain} {(isNotNull ? "SET" : "DROP")} NOT NULL", TypeMessages.PlanDomainNotNull(id)) { RequiresExclusiveLock = isNotNull };
        }
    }

    private static string Definition(Element domain) => string.Concat(
        $"CREATE DOMAIN {domain.Id.Name.ToSql()} AS {domain.Get(Type)}",
        domain.Get(Collation) is { } collation ? $" COLLATE {QualifiedName.Parse(collation).ToSql()}" : "",
        domain.Get(Default) is { } value ? $" DEFAULT {ColumnKind.DefaultOf(value)}" : "",
        domain.Get(IsNotNull) ? " NOT NULL" : "",
        string.Concat(domain.Children.Select(check => $"\n    {DomainConstraintKind.Definition(check)}")));
}
