using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Routines;
using PGDT.Elements.Schemas;
using PGDT.Elements.Sequences;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>
/// What the new objects of a role give to others, for one type of object, in one schema or everywhere:
/// <c>ALTER DEFAULT PRIVILEGES</c>.
/// </summary>
public sealed class DefaultPrivilegesKind : IElementKind, IStatementBinder, ICatalogReader, IPropertyComparer, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "default-privileges";

    private const string Tables = "tables", Sequences = "sequences", Functions = "functions", TypesName = "types", Schemas = "schemas", LargeObjects = "large objects";

    /// <summary>
    /// The privileges, written as those of an object. Everywhere, they are what is not as usual; in a schema, they come in
    /// addition to these.
    /// </summary>
    public static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Privileges =
        ElementProperty.Map("privileges", SecurityMessages.PropertyPrivileges(), PropertyComparison.Exact, PropertyAbsence.Unmanaged);

    /// <summary>PGDT1058: default privileges without a role, which are those of who deploys.</summary>
    public static readonly DiagnosticDescriptor NoRole = new("PGDT1058", DiagnosticSeverity.Error);

    /// <summary>PGDT1059: a schema for what is in no schema.</summary>
    public static readonly DiagnosticDescriptor NotInSchema = new("PGDT1059", DiagnosticSeverity.Error);

    /// <summary>PGDT1060: something to take away in a schema, where nothing is given.</summary>
    public static readonly DiagnosticDescriptor NothingToRevoke = new("PGDT1060", DiagnosticSeverity.Error);

    // The letters are those of pg_default_acl.
    private static readonly ImmutableDictionary<string, SecuredKind> Types = ImmutableDictionary.CreateRange<string, SecuredKind>(
    [
        new(Tables, SecuredKind.All[TableKind.KindId]), new(Sequences, SecuredKind.All[SequenceKind.KindId]), new(Functions, SecuredKind.All[FunctionKind.KindId]),
        new(TypesName, SecuredKind.All[EnumKind.KindId]), new(Schemas, SecuredKind.All[SchemaKind.KindId]), new(LargeObjects, new("", "", ["SELECT", "UPDATE"])),
    ]);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => SecurityMessages.DefaultPrivilegesDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Privileges];

    /// <inheritdoc />
    public string DocumentationPage => "objects/security.md";

    /// <inheritdoc />
    public bool HasSeveralDefinitions => true;

    /// <inheritdoc />
    public bool AffectsNewElements => true;

    /// <inheritdoc />
    public bool IsObject => false;

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<AlterDefaultPrivilegesStmt>()];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(DefaultPrivilegesKind), "default-privileges.sql", (row, context) =>
        {
            var type = row.GetString(4) switch { "r" => Tables, "S" => Sequences, "f" => Functions, "T" => TypesName, "n" => Schemas, "L" => LargeObjects, _ => null };
            if (type is not null)
            {
                context.Define(IdOf(row.GetString(3), row.IsDBNull(2) ? null : row.GetString(2), type), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                    .Set(Privileges, PrivilegeFacet.ReadEntries(row, 5));
            }
        }),
    ];

    /// <summary>The id of default privileges.</summary>
    /// <param name="role">The role that creates the objects.</param>
    /// <param name="schema">The schema, or <see langword="null"/> for all of them.</param>
    /// <param name="type">The type of objects, in the plural, such as <c>tables</c>.</param>
    public static ElementId IdOf(string role, string? schema, string type) => new(KindId, schema is null ? new(type) : new(schema, type), role);

    /// <summary>What the default privileges of a Model give to an object, or take from it, when a role creates it.</summary>
    internal static IEnumerable<(string Role, Privilege Privilege, PrivilegeState State)> EntriesFor(ElementId id, Model model)
    {
        var type = id.Kind switch
        {
            TableKind.KindId or ViewKind.KindId or MaterializedViewKind.KindId => Tables,
            SequenceKind.KindId => Sequences,
            FunctionKind.KindId or ProcedureKind.KindId or AggregateKind.KindId => Functions,
            EnumKind.KindId or CompositeTypeKind.KindId or RangeTypeKind.KindId or DomainKind.KindId => TypesName,
            SchemaKind.KindId => Schemas,
            _ => null,
        };
        return type is null ? [] : model.Elements
            .Where(element => element.Id.Kind == KindId && element.Id.Name.Name == type && (element.Id.Name.Parts.Length == 1 || element.Id.Name.Parts[0] == id.Name.Parts[0]))
            .SelectMany(element => AccessList.Read(element.Get(Privileges)).Select(entry => (element.Id.Signature!, entry.Key, entry.Value)));
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var alter = (AlterDefaultPrivilegesStmt)statement.Statement;
        var grant = alter.Action;
        var options = StatementOptions.Read(alter.Options, statement, context);
        ImmutableArray<string> schemas = options.TryGetValue("schemas", out var written) ? [.. written.Arg.List.Items.Select(item => item.String.Sval)] : [];
        var (type, word) = grant.Objtype switch
        {
            ObjectType.ObjectTable => (Tables, "TABLES"),
            ObjectType.ObjectSequence => (Sequences, "SEQUENCES"),
            ObjectType.ObjectFunction or ObjectType.ObjectRoutine => (Functions, "FUNCTIONS"),
            ObjectType.ObjectType => (TypesName, "TYPES"),
            ObjectType.ObjectSchema => (Schemas, "SCHEMAS"),
            _ => (LargeObjects, "LARGE OBJECTS"),
        };
        if (type == LargeObjects)
        {
            UnsupportedClause.RequireVersion(18, word, -1, statement, context);
        }

        var isRefused = Refuse(!options.ContainsKey("roles"), NoRole, SecurityMessages.PGDT1058())
            | Refuse(schemas.Length > 0 && type is Schemas or LargeObjects, NotInSchema, SecurityMessages.PGDT1059(word))
            | Refuse(schemas.Length > 0 && !grant.IsGrant, NothingToRevoke, SecurityMessages.PGDT1060());
        GrantBinder.CheckClauses(grant, statement, context);
        var privileges = GrantBinder.Read(grant, Types[type], word, statement, context);
        if (isRefused || privileges.IsEmpty)
        {
            return;
        }

        foreach (var role in options["roles"].Arg.List.Items)
        {
            if (RoleNames.Read(role.RoleSpec, acceptsPublic: false, statement, context) is not { } name)
            {
                continue;
            }

            foreach (var schema in schemas.IsEmpty ? [null] : schemas.Distinct().Cast<string?>())
            {
                context.Define(IdOf(name, schema, type), statement.GetTokenSpan(role.RoleSpec.Location) ?? statement.Span).Set(Privileges, privileges);
            }
        }

        bool Refuse(bool isWrong, DiagnosticDescriptor descriptor, Message message)
        {
            if (isWrong)
            {
                context.Diagnostics.Add(new(descriptor, context.Locate(statement.GetNameSpanAfter("PRIVILEGES")), message));
            }

            return isWrong;
        }
    }

    /// <inheritdoc />
    public bool CountsAlone(Element element, bool isInSource, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        return !context.IsIgnored(Privileges) && (isInSource ? Changes(element, null, context).Any() : context.Options.Get(PrivilegeFacet.DropPrivilegesNotInSource));
    }

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        return Changes(source, target, context).Any() ? ComparisonResult.Different : ComparisonResult.Equal;
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var name = id.Name;
        var prefix = $"ALTER DEFAULT PRIVILEGES FOR ROLE {SqlIdentifier.Quote(id.Signature!)} {(name.Parts.Length > 1 ? $"IN SCHEMA {SqlIdentifier.Quote(name.Parts[0])} " : "")}";
        return PrivilegePlan.ToOperations(id, Types[name.Name], Changes(difference.Source, difference.Target, context.Comparison), isStrict: false, prefix, name.Name.ToUpperInvariant())
            .Select(operation => operation with
            {
                Kind = difference.Kind == DifferenceKind.Drop ? OperationKind.Drop : OperationKind.Alter,
                Roles = [id.Signature!, .. operation.Roles.Where(role => role != id.Signature)],
            });
    }

    private static IEnumerable<PrivilegeChange> Changes(Element? source, Element? target, ComparisonContext context)
    {
        var id = (source ?? target)!.Id;
        var wanted = source is null ? [] : AccessList.Read((context.Source.Find(id) ?? source).Get(Privileges));
        var current = target is null ? Usual(id) : Usual(id) with { Entries = AccessList.Read(target.Get(Privileges)) };
        if (context.IsTargetProject)
        {
            wanted = wanted.Where(entry => current.Entries.ContainsKey(entry.Key)).ToImmutableDictionary();
        }

        return current.ChangesTo(wanted, context.Options.Get(PrivilegeFacet.DropPrivilegesNotInSource) ? (_, _) => false : null);
    }

    /// <summary>What new objects have before anyone says anything. In a schema, that is nothing more.</summary>
    private static AccessList Usual(ElementId id)
    {
        var isEverywhere = id.Name.Parts.Length == 1;
        return new([], isEverywhere ? id.Signature : null, privilege => isEverywhere && privilege.Role == RoleNames.Public && privilege.Name == Types[id.Name.Name].PublicPrivilege);
    }
}
