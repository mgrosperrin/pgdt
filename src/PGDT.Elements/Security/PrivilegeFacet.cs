using System.Collections.Immutable;
using System.Text.Json;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Routines;
using PGDT.Elements.Schemas;
using PGDT.Elements.Sequences;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>What roles can do with an object: <c>GRANT</c> and <c>REVOKE</c>.</summary>
/// <remarks>
/// The property has what is not as in a new object, on both sides: a project says which privileges to give and to take,
/// and a database is read in the same way. The rest is not managed, entry by entry, unless an option says so.
/// </remarks>
public sealed class PrivilegeFacet : IElementFacet, IStatementBinder, IReferenceResolver, IElementValidator, ICatalogReader, IPropertyComparer, IElementPlanner
{
    /// <summary>The privileges, such as <c>SELECT TO app_reader</c>, with <c>granted</c>, <c>grantable</c> or <c>revoked</c>.</summary>
    public static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Privileges =
        ElementProperty.Map("privileges", SecurityMessages.PropertyPrivileges(), PropertyComparison.Exact, PropertyAbsence.Unmanaged);

    /// <summary>In a database, who gave a privilege, when that is not only the owner: the names of the roles.</summary>
    internal static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Grantors =
        ElementProperty.Map("grantors", SecurityMessages.PropertyGrantors(), PropertyComparison.NotCompared);

    // GRANT ALL ON x, when nobody knows yet whether x is a table or a sequence.
    private const string AllPrivileges = "ALL";

    /// <summary>Takes the privileges that the project does not say.</summary>
    public static readonly OptionDefinition<bool> DropPrivilegesNotInSource =
        OptionDefinition.Flag("dropPrivilegesNotInSource", OptionScope.Comparison, SecurityMessages.OptionDropPrivilegesNotInSource());

    /// <summary>Leaves the owners alone.</summary>
    public static readonly OptionDefinition<bool> IgnoreOwner = OptionDefinition.Ignore("ignoreOwner", SecurityMessages.OptionIgnoreOwner(), OwnerFacet.Owner);

    /// <summary>Leaves the privileges alone.</summary>
    public static readonly OptionDefinition<bool> IgnorePrivileges =
        OptionDefinition.Ignore("ignorePrivileges", SecurityMessages.OptionIgnorePrivileges(), Privileges, DefaultPrivilegesKind.Privileges);

    // By the type of object in the statement. A table can also be a view; ROUTINE and TYPE are for several kinds.
    private static readonly ImmutableDictionary<ObjectType, (string Word, string Secured, string? Kind)> Types = ImmutableDictionary.CreateRange<ObjectType, (string, string, string?)>(
    [
        new(ObjectType.ObjectTable, ("TABLE", TableKind.KindId, null)), new(ObjectType.ObjectSequence, ("SEQUENCE", SequenceKind.KindId, SequenceKind.KindId)),
        new(ObjectType.ObjectSchema, ("SCHEMA", SchemaKind.KindId, SchemaKind.KindId)), new(ObjectType.ObjectFunction, ("FUNCTION", FunctionKind.KindId, FunctionKind.KindId)),
        new(ObjectType.ObjectProcedure, ("PROCEDURE", ProcedureKind.KindId, ProcedureKind.KindId)), new(ObjectType.ObjectRoutine, ("ROUTINE", FunctionKind.KindId, null)),
        new(ObjectType.ObjectType, ("TYPE", EnumKind.KindId, null)), new(ObjectType.ObjectDomain, ("DOMAIN", DomainKind.KindId, DomainKind.KindId)),
    ]);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Privileges, Grantors];

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [.. Types.Keys.Select(StatementShape.Of<GrantStmt>)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(PrivilegeFacet), "privileges.sql", (row, context) =>
            context.Find(new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1), row.GetInt32(2)))?.Set(Privileges, ReadEntries(row, 3)).Set(Grantors, ReadGrantors(row, 3))),
    ];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return SecuredKind.All.GetValueOrDefault(kind.Id) is { GrantWord.Length: > 0 };
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var grant = (GrantStmt)statement.Statement;
        var (word, secured, kind) = Types[grant.Objtype];
        if (grant.Targtype != GrantTargetType.AclTargetObject)
        {
            UnsupportedClause.Report($"ON ALL {word}S IN SCHEMA", -1, statement, context);
            return;
        }

        GrantBinder.CheckClauses(grant, statement, context);
        var type = SecuredKind.All[secured];
        var privileges = GrantBinder.Read(grant, grant.Objtype == ObjectType.ObjectTable ? type with { Privileges = [.. type.Privileges, SecuredKind.Usage, AllPrivileges] } : type, word, statement, context);
        ImmutableArray<(string Column, ImmutableSortedDictionary<string, PropertyValue> Privileges)> columns = grant.Objtype == ObjectType.ObjectTable
            ? [.. GrantBinder.ReadColumns(grant, SecuredKind.All[ColumnKind.KindId], statement, context)] : [];
        foreach (var (target, span) in grant.Objects.Select(node => TargetOf(node)))
        {
            if (!privileges.IsEmpty)
            {
                context.Supplement(target, span).Set(Privileges, privileges);
            }

            foreach (var column in columns.Where(column => !column.Privileges.IsEmpty))
            {
                context.Supplement(new(ColumnKind.KindId, new(column.Column), Parent: target), span).Set(Privileges, column.Privileges);
            }
        }

        (ElementTarget Target, Text.TextSpan Span) TargetOf(Node node)
        {
            var place = statement.GetNameSpanAfter(word);
            return node switch
            {
                { RangeVar: { } relation } => (
                    new(TableKind.RelationScope, relation.Schemaname.Length == 0 ? new(relation.Relname) : new(relation.Schemaname, relation.Relname)) { Kind = kind },
                    statement.GetNameSpan(relation.Location) ?? place),
                { ObjectWithArgs: { } routine } => (RoutineBinder.TargetOf(routine, kind), place),
                { String: { } schema } => (new(SchemaKind.KindId, new(schema.Sval)), place),
                _ => (new(TypeNames.Scope, new([.. node.List.Items.Select(item => item.String.Sval)])) { Kind = kind }, place),
            };
        }
    }

    /// <summary><c>GRANT ALL ON TABLE</c> also accepts a sequence, which has other privileges.</summary>
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        var privileges = element.Get(Privileges);
        var roles = privileges.Keys.Select(Privilege.Parse).Where(privilege => privilege.Name == AllPrivileges).Select(privilege => privilege.Role).ToHashSet();
        if (roles.Count > 0)
        {
            var secured = SecuredKind.All[element.Id.Kind];
            element.Set(Privileges, privileges.RemoveRange(privileges.Keys.Where(key => Privilege.Parse(key) is var privilege && roles.Contains(privilege.Role) && !secured.Privileges.Contains(privilege.Name))));
        }
    }

    /// <summary><c>GRANT ... ON TABLE</c> does not say what it is about.</summary>
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var secured = SecuredKind.All[element.Id.Kind];
        foreach (var name in element.Get(Privileges).Keys.Select(key => Privilege.Parse(key).Name).Distinct().Where(name => !secured.Privileges.Contains(name)))
        {
            context.Diagnostics.Add(new(GrantBinder.UnknownPrivilege, element.Origin, SecurityMessages.PGDT1056(name, secured.GrantWord, string.Join(", ", secured.Privileges))));
        }
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return PrivilegePlan.Changes(source, target, context).Any() ? ComparisonResult.Different : ComparisonResult.Equal;
    }

    /// <summary>Default privileges of the Target can give something to what the project says nothing about.</summary>
    public bool CompletesEveryElement => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return difference.Kind == DifferenceKind.Drop ? [] : PrivilegePlan.Plan(difference, context);
    }

    private static ImmutableSortedDictionary<string, PropertyValue> ReadGrantors(System.Data.Common.DbDataReader row, int first)
    {
        var (roles, names, grantors) = (row.GetFieldValue<string[]>(first), row.GetFieldValue<string[]>(first + 1), row.GetFieldValue<string[]>(first + 3));
        return roles.Select((role, place) => (Key: new Privilege(role, names[place]).ToKey(), Grantors: JsonSerializer.Deserialize<string[]>(grantors[place])!)).Where(entry => entry.Grantors.Length > 0)
            .ToImmutableSortedDictionary(entry => entry.Key, PropertyValue (entry) => new PropertyValue.List([.. entry.Grantors.Select(PropertyValue (name) => new PropertyValue.Text(name))]), StringComparer.Ordinal);
    }

    /// <summary>Reads the columns <c>role</c>, <c>privilege</c> and <c>state</c>, which are arrays.</summary>
    internal static ImmutableSortedDictionary<string, PropertyValue> ReadEntries(System.Data.Common.DbDataReader row, int first)
    {
        var (roles, names, states) = (row.GetFieldValue<string[]>(first), row.GetFieldValue<string[]>(first + 1), row.GetFieldValue<string[]>(first + 2));
        return AccessList.Write(roles.Select((role, place) => KeyValuePair.Create(new Privilege(role, names[place]), Enum.Parse<PrivilegeState>(states[place], ignoreCase: true))));
    }
}
