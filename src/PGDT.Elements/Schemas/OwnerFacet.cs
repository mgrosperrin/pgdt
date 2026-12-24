using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Schemas;

/// <summary>
/// The role that owns an object. Only schemas have it for now, because <c>CREATE SCHEMA</c> can say it; step 15 adds
/// <c>ALTER ... OWNER TO</c> and the other kinds.
/// </summary>
public sealed class OwnerFacet : IElementFacet, ICatalogReader, IElementPlanner
{
    /// <summary>
    /// The name of the role. A project that does not say it leaves the owner alone. Not compared before step 15, which
    /// knows how to change it.
    /// </summary>
    public static readonly ElementProperty<string?> Owner =
        ElementProperty.Text("owner", SchemaMessages.PropertyOwner(), PropertyComparison.NotCompared, PropertyAbsence.Unmanaged);

    /// <summary>PGDT1018: a role that depends on who runs the statement.</summary>
    public static readonly DiagnosticDescriptor VariableRole = new("PGDT1018", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Owner];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(OwnerFacet), "owners.sql", (row, context) =>
            context.Find(new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))?.Set(Owner, row.GetString(2))),
    ];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind) => kind is SchemaKind;

    /// <inheritdoc />
    /// <remarks>Step 15 adds the changes. For now only <c>CREATE SCHEMA</c> says an owner, and its kind writes it.</remarks>
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context) => [];

    /// <summary>The name of a role, or <see langword="null"/> after a Diagnostic when it is not one.</summary>
    internal static string? NameOf(RoleSpec role, ParsedStatement statement, BindingContext context)
    {
        if (role.Roletype == RoleSpecType.RolespecCstring)
        {
            return role.Rolename;
        }

        var span = statement.GetTokenSpan(role.Location) ?? statement.Span;
        context.Diagnostics.Add(new(
            VariableRole, context.Locate(span), SchemaMessages.PGDT1018(statement.Script.Source.GetText(span).ToUpperInvariant())));
        return null;
    }
}
