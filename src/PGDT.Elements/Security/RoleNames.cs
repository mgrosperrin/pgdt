using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>Reads the names of roles. PGDT never creates a role: a project says which ones it expects (ADR 0004).</summary>
internal static class RoleNames
{
    /// <summary>
    /// What stands for every role. PostgreSQL refuses a role with this name, so it cannot be mistaken for one.
    /// </summary>
    public const string Public = "public";

    /// <summary>PGDT1018: a role that depends on who runs the statement.</summary>
    public static readonly DiagnosticDescriptor VariableRole = new("PGDT1018", DiagnosticSeverity.Error);

    /// <summary>PGDT2072: a role that the project does not declare.</summary>
    public static readonly DiagnosticDescriptor UndeclaredRole = new("PGDT2072", DiagnosticSeverity.Error);

    /// <summary>The name of a role, or <see langword="null"/> after a Diagnostic when it cannot be one.</summary>
    /// <param name="role">The role as written.</param>
    /// <param name="acceptsPublic">Whether <c>PUBLIC</c> is valid: the result is then <see cref="Public"/>.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="context">Where to report.</param>
    public static string? Read(RoleSpec role, bool acceptsPublic, ParsedStatement statement, BindingContext context)
    {
        var span = statement.GetTokenSpan(role.Location) ?? statement.Span;
        if (role.Roletype == RoleSpecType.RolespecPublic && acceptsPublic)
        {
            return Public;
        }

        if (role.Roletype != RoleSpecType.RolespecCstring)
        {
            context.Diagnostics.Add(new(VariableRole, context.Locate(span), SecurityMessages.PGDT1018(statement.Script.Source.GetText(span).ToUpperInvariant())));
            return null;
        }

        // The name stays: one mistake is enough.
        if (!context.Options.Roles.Contains(role.Rolename) && context.Services.Get<ICatalog>().Contains(CatalogNameKind.Role, new(role.Rolename)) != true)
        {
            context.Diagnostics.Add(new(UndeclaredRole, context.Locate(span), SecurityMessages.PGDT2072(role.Rolename)));
        }

        return role.Rolename;
    }

    /// <summary>The name in a statement.</summary>
    public static string ToSql(string role) => role == Public ? "PUBLIC" : SqlIdentifier.Quote(role);
}
