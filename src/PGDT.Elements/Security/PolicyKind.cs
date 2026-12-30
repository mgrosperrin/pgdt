using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>A policy: which rows of a table some roles can see or write. A partition does not have those of its table.</summary>
public sealed class PolicyKind : IElementKind, IStatementBinder, IReferenceResolver, IElementValidator, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "policy";

    private const string All = "all", Select = "select", Insert = "insert", Delete = "delete";

    /// <summary>What it is for: <c>all</c>, <c>select</c>, <c>insert</c>, <c>update</c> or <c>delete</c>.</summary>
    public static readonly ElementProperty<string?> Command = ElementProperty.Text("command", SecurityMessages.PolicyPropertyCommand());

    /// <summary>Whether a row must respect it, and not only one of those that are not restrictive.</summary>
    public static readonly ElementProperty<bool> IsRestrictive = ElementProperty.Flag("isRestrictive", SecurityMessages.PolicyPropertyRestrictive());

    /// <summary>The roles that it is for, in the order of their names. <c>public</c> is alone: it is every role.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Roles = ElementProperty.TextList("roles", SecurityMessages.PolicyPropertyRoles());

    /// <summary>The condition on the rows that are already there, after <c>USING</c>.</summary>
    public static readonly ElementProperty<string?> Using = ElementProperty.Sql("using", SecurityMessages.PolicyPropertyUsing());

    /// <summary>The condition on the rows to write, after <c>WITH CHECK</c>. Without it, the other one is also for them.</summary>
    public static readonly ElementProperty<string?> Check = ElementProperty.Sql("check", SecurityMessages.PolicyPropertyCheck());

    /// <summary>PGDT1061: a condition that the command of the policy cannot have.</summary>
    public static readonly DiagnosticDescriptor NoCondition = new("PGDT1061", DiagnosticSeverity.Error);

    /// <summary>PGDT2074: a policy of a table that does not use its policies.</summary>
    public static readonly DiagnosticDescriptor NoRowSecurity = new("PGDT2074", DiagnosticSeverity.Warning);

    /// <summary>PGDT2075: a policy that needs itself to read its own table.</summary>
    public static readonly DiagnosticDescriptor ReadsItsTable = new("PGDT2075", DiagnosticSeverity.Warning);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => SecurityMessages.PolicyDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [TableKind.KindId];

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Command, IsRestrictive, Roles, Using, Check, ScriptPlaces.Property];

    /// <inheritdoc />
    public string DocumentationPage => "objects/security.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreatePolicyStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectPolicy)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(PolicyKind), "policies.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(2), row.GetFieldValue<uint>(3))) is { } table)
        {
            context.DefineChild(table, IdOf(table.Id.Name, row.GetString(4)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Command, row.GetString(5))
                .Set(IsRestrictive, row.GetBoolean(6))
                .Set(Roles, [.. row.GetFieldValue<string[]>(7).Order(StringComparer.Ordinal)])
                .Set(Using, row.IsDBNull(8) ? null : row.GetString(8))
                .Set(Check, row.IsDBNull(9) ? null : row.GetString(9))
                .Comment = row.IsDBNull(10) ? null : row.GetString(10);
        }
    })];

    /// <summary>The id of a policy.</summary>
    public static ElementId IdOf(QualifiedName table, string name)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new(KindId, table.Append(name));
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var place = statement.GetNameSpanAfter("POLICY");
        if (statement.Statement is CommentStmt comment)
        {
            ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
            context.Supplement(new(KindId, new(parts[^1]), Parent: new(TableKind.RelationScope, new(parts[..^1]))), place).Comment = comment.Comment;
            return;
        }

        var create = (CreatePolicyStmt)statement.Statement;
        var table = create.Table.Schemaname.Length == 0 ? new QualifiedName(create.Table.Relname) : new(create.Table.Schemaname, create.Table.Relname);
        var roles = create.Roles.Select(role => RoleNames.Read(role.RoleSpec, acceptsPublic: true, statement, context)).OfType<string>().Distinct().Order(StringComparer.Ordinal).ToList();
        var policy = context.DefineChild(new ElementTarget(TableKind.RelationScope, table), KindId, create.PolicyName, place)
            .Set(Command, create.CmdName)
            .Set(IsRestrictive, !create.Permissive)
            .Set(Roles, roles.Contains(RoleNames.Public) ? [RoleNames.Public] : [.. roles])
            .Set(Using, create.Qual?.Unwrap() is { } condition ? PostgresSqlParser.Instance.Deparse(condition) : null)
            .Set(Check, create.WithCheck?.Unwrap() is { } check ? PostgresSqlParser.Instance.Deparse(check) : null);
        ScriptPlaces.Record(policy, Using.Name, create.Qual?.Unwrap(), statement);
        ScriptPlaces.Record(policy, Check.Name, create.WithCheck?.Unwrap(), statement);
        Refuse(create.CmdName == Insert && create.Qual is not null, "USING");
        Refuse(create.CmdName is Select or Delete && create.WithCheck is not null, "WITH CHECK");

        void Refuse(bool isWrong, string clause)
        {
            if (isWrong)
            {
                context.Diagnostics.Add(new(NoCondition, policy.Origin, SecurityMessages.PGDT1061(create.PolicyName, clause, create.CmdName.ToUpperInvariant())));
            }
        }
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var places = ScriptPlaces.Take(element);
        PolicyResolver.Resolve(element, Using, places, context);
        PolicyResolver.Resolve(element, Check, places, context);
    }

    /// <summary>PostgreSQL accepts policies without <c>ENABLE ROW LEVEL SECURITY</c>, and does not use them.</summary>
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Model.ParentOf(element.Id) is { } table && !table.Get(RowSecurityFacet.IsEnabled))
        {
            context.Diagnostics.Add(new(NoRowSecurity, element.Origin, SecurityMessages.PGDT2074(table.Id, element.Id.Name.Name, table.Id.Name)));
        }
    }

    /// <summary>PostgreSQL adds casts to a condition.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return definition is ElementProperty<string?> condition && !ReferenceEquals(condition, Command) && source.Get(condition) is { } wanted && target.Get(condition) is { } current && wanted != current
            ? PolicyCondition.Compare(wanted, source, context.Source, current, target, context.Target) : null;
    }

    /// <summary>The same condition again changes nothing.</summary>
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, Using) || ReferenceEquals(definition, Check);

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        element.Set(Using, PolicyCondition.Rewrite(element.Get(Using), before, names)).Set(Check, PolicyCondition.Rewrite(element.Get(Check), before, names));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [new(newId, OperationKind.Rename, $"ALTER POLICY {NameToSql(element.Id)} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", SecurityMessages.PlanRenamePolicy(element.Id, newId))];
    }

    /// <summary>
    /// A policy can need any other object, and tables can need each other through their policies: they come after all the
    /// rest, and go before.
    /// </summary>
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return Change(difference).Select(operation => operation with { Protects = TableKind.IdOf(difference.Id.Name.Qualifier!) });
    }

    private static IEnumerable<Operation> Change(Difference difference)
    {
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return Drop() with { Phase = OperationPhase.Early };
            yield break;
        }

        var policy = difference.Source!;
        var isNew = difference.Kind == DifferenceKind.Create;
        if (!isNew && (difference.Find(Command) is not null || difference.Find(IsRestrictive) is not null || IsRemoved(Using) || IsRemoved(Check)))
        {
            // Nothing else can take a condition away.
            isNew = true;
            yield return Drop() with { Phase = OperationPhase.Early };
        }

        var roles = $"TO {string.Join(", ", policy.Get(Roles).Select(RoleNames.ToSql))}";
        ImmutableArray<string> named = [.. policy.Get(Roles).Where(role => role != RoleNames.Public)];
        if (isNew)
        {
            string?[] lines =
            [
                $"CREATE POLICY {NameToSql(id)}", policy.Get(IsRestrictive) ? "AS RESTRICTIVE" : null, policy.Get(Command) is { } command and not All ? $"FOR {command.ToUpperInvariant()}" : null,
                roles, Condition("USING", Using), Condition("WITH CHECK", Check),
            ];
            yield return new(id, OperationKind.Create, string.Join('\n', lines.OfType<string>()), SecurityMessages.PlanCreatePolicy(id)) { Phase = OperationPhase.Late, Roles = named };
        }
        else if (difference.Find(Roles) is not null || difference.Find(Using) is not null || difference.Find(Check) is not null)
        {
            // With the other changes: what the old condition used can then be dropped.
            var hasOtherRoles = difference.Find(Roles) is not null;
            string?[] lines =
            [
                $"ALTER POLICY {NameToSql(id)}", hasOtherRoles ? roles : null,
                difference.Find(Using) is not null ? Condition("USING", Using) : null, difference.Find(Check) is not null ? Condition("WITH CHECK", Check) : null,
            ];
            yield return new(id, OperationKind.Alter, string.Join('\n', lines.OfType<string>()), SecurityMessages.PlanAlterPolicy(id)) { Roles = hasOtherRoles ? named : [] };
        }

        if (isNew ? policy.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON POLICY {NameToSql(id)} IS {SqlLiteral.Quote(policy.Comment)}", SecurityMessages.PlanCommentPolicy(id)) { Phase = OperationPhase.Late };
        }

        Operation Drop() => new(id, OperationKind.Drop, $"DROP POLICY {NameToSql(id)}", SecurityMessages.PlanDropPolicy(id));

        bool IsRemoved(ElementProperty<string?> condition) => policy.Get(condition) is null && difference.Target!.Get(condition) is not null;

        string? Condition(string clause, ElementProperty<string?> condition) => policy.Get(condition) is { } sql ? $"{clause} ({sql})" : null;
    }

    /// <summary>Whether a query that reads the table must respect the policy.</summary>
    internal static bool IsForReading(ElementBuilder policy) => policy.Get(Command) is All or Select;

    private static string NameToSql(ElementId policy) => $"{SqlIdentifier.Quote(policy.Name.Name)} ON {policy.Name.Qualifier!.ToSql()}";
}
