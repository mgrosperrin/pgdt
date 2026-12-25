using System.Collections.Immutable;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Schemas;
using PGDT.Elements.Sequences;
using PGDT.Elements.Tables;

namespace PGDT.Elements.Security;

/// <summary>Compares the privileges on an object, and writes the statements that change them.</summary>
internal static class PrivilegePlan
{
    /// <summary>What is not as the Source says. What only the Target has counts with an option.</summary>
    public static IEnumerable<PrivilegeChange> Changes(Element source, Element target, ComparisonContext context)
    {
        var wanted = AccessList.Read((context.Source.Find(source.Id) ?? source).Get(PrivilegeFacet.Privileges));
        var current = ListOf(target, OwnerOf(target, context.Target)).WithOwner(OwnerOf(source, context.Source));
        if (context.IsTargetProject)
        {
            // The project does not say everything about what it defines.
            wanted = wanted.Where(entry => current.Entries.ContainsKey(entry.Key)).ToImmutableDictionary();
        }

        // Only what the owner creates has its default privileges.
        return current.ChangesTo(wanted, context.Options.Get(PrivilegeFacet.DropPrivilegesNotInSource)
            ? (privilege, state) => DefaultPrivilegesKind.EntriesFor(source.Id, context.Source).Any(entry => entry.Privilege == privilege && entry.State == state && (current.Owner is null || entry.Role == current.Owner))
            : null);
    }

    /// <summary>The operations for a creation or a change.</summary>
    public static IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        var id = difference.Id;
        var element = difference.Source!;
        var isStrict = context.Options.Get(PrivilegeFacet.DropPrivilegesNotInSource);
        ImmutableArray<PrivilegeChange> changes;
        IEnumerable<Operation> others = [];
        if (difference.Target is { } target)
        {
            changes = [.. Changes(element, target, context.Comparison)];
            others = TakeFromOthers(id, target, [.. changes.Where(change => change.To < change.From)], isStrict).ToList();

            // The owner has nothing to take when it gave nothing.
            var owner = OwnerOf(target, context.Target);
            changes = [.. changes.Where(change => change.To > change.From || GrantorsOf(target, change.Privilege) is not { Length: > 0 } grantors || owner is null || grantors.Contains(owner))];
        }
        else
        {
            // Default privileges can give more or less than usual to a new object, so the statement says everything. An object
            // that is created again gets what it had, unless only the Source counts.
            var wanted = AccessList.Read((isStrict ? context.Source.Find(id) ?? element : element).Get(PrivilegeFacet.Privileges));
            changes = [.. wanted.Select(entry => new PrivilegeChange(entry.Key, entry.Value == PrivilegeState.Revoked ? PrivilegeState.Granted : PrivilegeState.Revoked, entry.Value))
                .Concat(CorrectDefaults(element, wanted, isStrict, context))
                .OrderBy(change => change.Privilege.Role, StringComparer.Ordinal).ThenBy(change => change.Privilege.Name, StringComparer.Ordinal)];
        }

        // Nobody must have the privilege before the policies of the table work.
        var table = id.Kind == ColumnKind.KindId ? TableKind.IdOf(id.Name.Qualifier!) : id;
        var protects = new[] { context.Source, context.Target }.Any(model => model.Find(table)?.Get(RowSecurityFacet.IsEnabled) == true) ? table : null;
        var operations = others.Concat(ToOperations(id, SecuredKind.All[id.Kind], changes, isStrict)).Select(operation => operation with { Protects = protects }).ToList();

        // Taking a privilege on a table also takes it on its columns.
        return id.Kind == ColumnKind.KindId ? operations.Select(operation => operation with { Phase = OperationPhase.Late })
            : operations.Concat(GiveAgain(difference, changes, context));
    }

    /// <summary>
    /// What default privileges give to a new object and the project does not want: nobody knows which role deploys, and so
    /// which ones count. An object that is created again must have what it had, and no more.
    /// </summary>
    private static IEnumerable<PrivilegeChange> CorrectDefaults(Element element, ImmutableDictionary<Privilege, PrivilegeState> wanted, bool isStrict, PlanningContext context)
    {
        var before = context.Target.Find(element.Id);
        var owner = OwnerOf(element, context.Source) ?? (before is null ? null : OwnerOf(before, context.Target));
        var list = ListOf(element, owner);
        foreach (var (role, privilege, state) in DefaultPrivilegesKind.EntriesFor(element.Id, context.Target).Concat(DefaultPrivilegesKind.EntriesFor(element.Id, context.Source)).Distinct())
        {
            if (wanted.TryGetValue(privilege, out var said))
            {
                // The rest is said anyway.
                if (state == PrivilegeState.Grantable && said == PrivilegeState.Granted)
                {
                    yield return new(privilege, state, said);
                }
            }
            else if (isStrict ? owner is not null && role != owner : before is not null)
            {
                if (list.DefaultOf(privilege) is var usual && usual != state)
                {
                    yield return new(privilege, state, usual);
                }
            }
        }
    }

    /// <summary>
    /// Takes what roles gave with their <c>GRANT OPTION</c>: PostgreSQL only lets each of them do it. Those who received from
    /// others who received come first.
    /// </summary>
    private static IEnumerable<Operation> TakeFromOthers(ElementId id, Element target, ImmutableArray<PrivilegeChange> changes, bool isStrict)
    {
        var owner = target.Get(OwnerFacet.Owner);
        var left = changes.SelectMany(change => GrantorsOf(target, change.Privilege).Where(grantor => grantor != owner).Select(grantor => (Grantor: grantor, Change: change))).ToList();
        while (left.Count > 0)
        {
            var next = left.FindIndex(item => !left.Any(other => other.Grantor == item.Change.Privilege.Role && other.Change.Privilege.Name == item.Change.Privilege.Name));
            var (grantor, change) = left[Math.Max(next, 0)];
            left.RemoveAt(Math.Max(next, 0));
            var statement = ToOperations(id, SecuredKind.All[id.Kind], [change], isStrict).Single();
            yield return statement with
            {
                Sql = $"""
                    DO {SqlLiteral.DollarQuote($"""

                        DECLARE
                            previous text := pg_catalog.current_setting('role');
                        BEGIN
                            PERFORM pg_catalog.set_config('role', {SqlLiteral.Quote(grantor)}, true);
                            {statement.Sql};
                            PERFORM pg_catalog.set_config('role', previous, true);
                        END

                        """)}
                    """,
                Description = SecurityMessages.PlanRevokeFromOther(change.Privilege.Name, id, change.Privilege.Role, grantor),
                Roles = [grantor, .. statement.Roles.Where(role => role != grantor)],
            };
        }
    }

    private static ImmutableArray<string> GrantorsOf(Element target, Privilege privilege) =>
        target.Get(PrivilegeFacet.Grantors).TryGetValue(privilege.ToKey(), out var value) && value is PropertyValue.List list ? [.. list.Items.OfType<PropertyValue.Text>().Select(item => item.Value)] : [];

    /// <summary>The statements for some changes: first what is taken, then what is given.</summary>
    /// <param name="id">The object.</param>
    /// <param name="secured">Its kind.</param>
    /// <param name="changes">The changes, sorted by role.</param>
    /// <param name="isStrict">Whether what a role gave to others goes with its own right to give.</param>
    /// <param name="prefix">What comes before the statement, for default privileges.</param>
    /// <param name="objects">What the statement names after <c>ON</c>, instead of the object.</param>
    public static IEnumerable<Operation> ToOperations(ElementId id, SecuredKind secured, IEnumerable<PrivilegeChange> changes, bool isStrict, string prefix = "", string? objects = null)
    {
        var isColumn = id.Kind == ColumnKind.KindId;
        var on = objects ?? $"{secured.GrantWord} {(isColumn ? id.Name.Qualifier!.ToSql() : SecuredKind.NameToSql(id))}";
        var groups = changes.GroupBy(change => (
                Step: change.To == PrivilegeState.Revoked ? 0 : change.From == PrivilegeState.Grantable ? 1 : change.To == PrivilegeState.Granted ? 2 : 3, change.Privilege.Role))
            .OrderBy(group => group.Key.Step).ThenBy(group => group.Key.Role, StringComparer.Ordinal);
        foreach (var group in groups)
        {
            var role = group.Key.Role;
            var words = group.Select(change => change.Privilege.Name).OrderBy(name => secured.Privileges.IndexOf(name)).ToList();
            var names = string.Join(", ", words);
            var list = isColumn ? string.Join(", ", words.Select(word => $"{word} ({SqlIdentifier.Quote(id.Name.Name)})")) : names;
            var cascade = isStrict ? " CASCADE" : "";
            var (sql, description) = group.Key.Step switch
            {
                0 => ($"REVOKE {list} ON {on} FROM {RoleNames.ToSql(role)}{cascade}", SecurityMessages.PlanRevoke(names, id, role)),
                1 => ($"REVOKE GRANT OPTION FOR {list} ON {on} FROM {RoleNames.ToSql(role)}{cascade}", SecurityMessages.PlanRevokeGrantOption(names, id, role)),
                2 => ($"GRANT {list} ON {on} TO {RoleNames.ToSql(role)}", SecurityMessages.PlanGrant(names, id, role)),
                _ => ($"GRANT {list} ON {on} TO {RoleNames.ToSql(role)} WITH GRANT OPTION", SecurityMessages.PlanGrantWithOption(names, id, role)),
            };
            yield return new(id, OperationKind.Alter, prefix + sql, description) { Roles = role == RoleNames.Public ? [] : [role] };
        }
    }

    /// <summary>What PostgreSQL gives to a new object of a kind, besides what its owner has.</summary>
    public static bool IsDefault(Privilege privilege, ElementId id) => privilege.Role == RoleNames.Public
        && (privilege.Name == SecuredKind.All[id.Kind].PublicPrivilege || (id.Kind == SchemaKind.KindId && id.Name.Name == RoleNames.Public && privilege.Name == SecuredKind.Usage));

    private static AccessList ListOf(Element element, string? owner) =>
        new(AccessList.Read(element.Get(PrivilegeFacet.Privileges)), owner, privilege => IsDefault(privilege, element.Id));

    /// <summary>A column has the owner of its table, and so has the sequence of a column. What they have is not a privilege of the column.</summary>
    private static string? OwnerOf(Element element, Model model)
    {
        var owner = element.Id.Kind == ColumnKind.KindId ? model.ParentOf(element.Id)
            : element.Id.Kind == SequenceKind.KindId && element.Get(SequenceKind.OwnedBy) is { } column ? model.ParentOf(column)
            : element;
        return owner?.Get(OwnerFacet.Owner);
    }

    private static IEnumerable<Operation> GiveAgain(Difference difference, ImmutableArray<PrivilegeChange> changes, PlanningContext context)
    {
        var secured = SecuredKind.All[ColumnKind.KindId];
        var taken = changes.Where(change => change.To < change.From && secured.Privileges.Contains(change.Privilege.Name)).Select(change => change.Privilege).ToHashSet();
        if (difference.Target is null || taken.Count == 0)
        {
            yield break;
        }

        foreach (var column in difference.Target.Children.Where(child => child.Id.Kind == ColumnKind.KindId))
        {
            if (context.Source.Find(column.Id) is not { } wanted)
            {
                continue;
            }

            // What changes has its own statement.
            var other = Changes(wanted, column, context.Comparison).Select(change => change.Privilege).ToHashSet();
            var kept = AccessList.Read(column.Get(PrivilegeFacet.Privileges)).Where(entry => taken.Contains(entry.Key) && entry.Value != PrivilegeState.Revoked && !other.Contains(entry.Key))
                .Select(entry => new PrivilegeChange(entry.Key, PrivilegeState.Revoked, entry.Value));
            foreach (var operation in ToOperations(column.Id, secured, kept, isStrict: false))
            {
                yield return operation with { Phase = OperationPhase.Late };
            }
        }
    }
}
