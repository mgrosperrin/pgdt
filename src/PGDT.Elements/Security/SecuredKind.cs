using System.Collections.Frozen;
using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Collations;
using PGDT.Elements.EventTriggers;
using PGDT.Elements.Routines;
using PGDT.Elements.Schemas;
using PGDT.Elements.Sequences;
using PGDT.Elements.Statistics;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Elements.Views;

namespace PGDT.Elements.Security;

/// <summary>How statements about security name the objects of a kind, and what they can give.</summary>
/// <param name="OwnerWord">The words after <c>ALTER</c> in <c>ALTER ... OWNER TO</c>; empty for what has the owner of its parent.</param>
/// <param name="GrantWord">The word after <c>ON</c> in <c>GRANT</c>.</param>
/// <param name="Privileges">What a role can receive, in the order of the documentation of PostgreSQL.</param>
internal sealed record SecuredKind(string OwnerWord, string GrantWord, ImmutableArray<string> Privileges)
{
    public const string Usage = "USAGE", Execute = "EXECUTE", Maintain = "MAINTAIN";

    private static readonly SecuredKind Relation = new("TABLE", "TABLE", ["SELECT", "INSERT", "UPDATE", "DELETE", "TRUNCATE", "REFERENCES", "TRIGGER", Maintain]);

    private static readonly SecuredKind Type = new("TYPE", "TYPE", [Usage]) { PublicPrivilege = Usage };

    /// <summary>What every role can do with a new object, or <see langword="null"/>.</summary>
    public string? PublicPrivilege { get; init; }

    /// <summary>The kinds whose objects have privileges, by id.</summary>
    public static FrozenDictionary<string, SecuredKind> All { get; } = new Dictionary<string, SecuredKind>
    {
        [SchemaKind.KindId] = new("SCHEMA", "SCHEMA", [Usage, "CREATE"]),
        [TableKind.KindId] = Relation,
        [ViewKind.KindId] = Relation with { OwnerWord = "VIEW" },
        [MaterializedViewKind.KindId] = Relation with { OwnerWord = "MATERIALIZED VIEW" },
        [ColumnKind.KindId] = new("", "TABLE", ["SELECT", "INSERT", "UPDATE", "REFERENCES"]),
        [SequenceKind.KindId] = new("SEQUENCE", "SEQUENCE", [Usage, "SELECT", "UPDATE"]),
        [FunctionKind.KindId] = new("FUNCTION", "FUNCTION", [Execute]) { PublicPrivilege = Execute },
        [ProcedureKind.KindId] = new("PROCEDURE", "PROCEDURE", [Execute]) { PublicPrivilege = Execute },
        [AggregateKind.KindId] = new("FUNCTION", "FUNCTION", [Execute]) { PublicPrivilege = Execute },
        [EnumKind.KindId] = Type,
        [CompositeTypeKind.KindId] = Type,
        [RangeTypeKind.KindId] = Type,
        [CollationKind.KindId] = new("COLLATION", "", []),
        [EventTriggerKind.KindId] = new("EVENT TRIGGER", "", []),
        [StatisticsKind.KindId] = new("STATISTICS", "", []),
        [DomainKind.KindId] = Type with { OwnerWord = "DOMAIN", GrantWord = "DOMAIN" },
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The privileges that a version of PostgreSQL has.</summary>
    public IEnumerable<string> PrivilegesOf(int postgresVersion) => Privileges.Where(privilege => privilege != Maintain || postgresVersion >= 17);

    /// <summary>The name of an object in a statement, with the arguments of a routine.</summary>
    public static string NameToSql(ElementId id) => id.Signature is null ? id.Name.ToSql() : RoutineDefinition.NameToSql(id);
}
