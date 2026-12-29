using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Security;

/// <summary>Reads what <c>GRANT</c> and <c>REVOKE</c> say, on objects and in <c>ALTER DEFAULT PRIVILEGES</c>.</summary>
internal static class GrantBinder
{
    /// <summary>PGDT1056: a privilege that this type of object does not have.</summary>
    public static readonly DiagnosticDescriptor UnknownPrivilege = new("PGDT1056", DiagnosticSeverity.Error);

    /// <summary>PGDT1057: the right to grant, for every role.</summary>
    public static readonly DiagnosticDescriptor GrantableToPublic = new("PGDT1057", DiagnosticSeverity.Error);

    /// <summary>The privileges that a statement gives or takes, on whole objects.</summary>
    /// <param name="grant">The statement.</param>
    /// <param name="secured">What it is about.</param>
    /// <param name="word">The type of object in the statement, such as <c>TABLE</c> or <c>TABLES</c>.</param>
    /// <param name="statement">The statement, for the places.</param>
    /// <param name="context">Where to report.</param>
    public static ImmutableSortedDictionary<string, PropertyValue> Read(GrantStmt grant, SecuredKind secured, string word, ParsedStatement statement, BindingContext context)
    {
        var names = grant.Privileges.Count == 0 ? secured.PrivilegesOf(context.Options.PostgresVersion)
            : grant.Privileges.Select(node => node.AccessPriv).Where(privilege => privilege.Cols.Count == 0).SelectMany(privilege => NamesOf(privilege, secured, word, statement, context));
        return Write(grant, names, statement, context);
    }

    /// <summary>The privileges that a statement gives or takes on columns, by the name of the column.</summary>
    public static IEnumerable<(string Column, ImmutableSortedDictionary<string, PropertyValue> Privileges)> ReadColumns(GrantStmt grant, SecuredKind secured, ParsedStatement statement, BindingContext context) =>
        grant.Privileges.Select(node => node.AccessPriv).Where(privilege => privilege.Cols.Count > 0)
            .SelectMany(privilege => NamesOf(privilege, secured, "COLUMN", statement, context).ToList() is var names ? privilege.Cols.Select(column => (Column: column.String.Sval, names)) : [])
            .GroupBy(item => item.Column, StringComparer.Ordinal)
            .Select(group => (group.Key, Write(grant, group.SelectMany(item => item.names), statement, context))).ToList();

    /// <summary>Reports what a definition cannot say. PGDT itself decides how to take something back.</summary>
    public static void CheckClauses(GrantStmt grant, ParsedStatement statement, BindingContext context)
    {
        if (grant is { IsGrant: false, GrantOption: true })
        {
            UnsupportedClause.Report("GRANT OPTION FOR", -1, statement, context);
        }

        if (grant.Grantor is { } grantor)
        {
            UnsupportedClause.Report("GRANTED BY", grantor.Location, statement, context);
        }

        if (grant.Behavior == DropBehavior.DropCascade)
        {
            UnsupportedClause.Report("CASCADE", -1, statement, context);
        }
    }

    private static IEnumerable<string> NamesOf(AccessPriv privilege, SecuredKind secured, string word, ParsedStatement statement, BindingContext context)
    {
        if (privilege.PrivName.Length == 0)
        {
            return secured.PrivilegesOf(context.Options.PostgresVersion);
        }

        var name = privilege.PrivName.ToUpperInvariant();
        if (secured.PrivilegesOf(context.Options.PostgresVersion).Contains(name))
        {
            return [name];
        }

        if (secured.Privileges.Contains(name))
        {
            UnsupportedClause.RequireVersion(17, name, -1, statement, context);
        }
        else
        {
            context.Diagnostics.Add(new(UnknownPrivilege, context.Locate(statement.Span), SecurityMessages.PGDT1056(name, word, string.Join(", ", secured.PrivilegesOf(context.Options.PostgresVersion)))));
        }

        return [];
    }

    private static ImmutableSortedDictionary<string, PropertyValue> Write(GrantStmt grant, IEnumerable<string> names, ParsedStatement statement, BindingContext context)
    {
        var state = !grant.IsGrant ? PrivilegeState.Revoked : grant.GrantOption ? PrivilegeState.Grantable : PrivilegeState.Granted;
        var roles = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in grant.Grantees)
        {
            if (RoleNames.Read(node.RoleSpec, acceptsPublic: true, statement, context) is not { } role)
            {
                continue;
            }

            if (role == RoleNames.Public && state == PrivilegeState.Grantable)
            {
                context.Diagnostics.Add(new(GrantableToPublic, context.Locate(statement.GetTokenSpan(node.RoleSpec.Location) ?? statement.Span), SecurityMessages.PGDT1057()));
                continue;
            }

            roles.Add(role);
        }

        return AccessList.Write(names.Distinct().SelectMany(name => roles.Select(role => KeyValuePair.Create(new Privilege(role, name), state))));
    }
}
