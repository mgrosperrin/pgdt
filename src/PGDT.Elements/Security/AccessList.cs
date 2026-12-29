using System.Collections.Immutable;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Security;

/// <summary>One privilege of one role.</summary>
/// <param name="Role">The role, or <see cref="RoleNames.Public"/>.</param>
/// <param name="Name">The key word, such as <c>SELECT</c>.</param>
internal readonly record struct Privilege(string Role, string Name)
{
    private const string Separator = " TO ";

    /// <summary>The name in a map: <c>SELECT TO app_reader</c>.</summary>
    public string ToKey() => Name + Separator + Role;

    /// <summary>Reads the name in a map.</summary>
    public static Privilege Parse(string key)
    {
        var place = key.IndexOf(Separator, StringComparison.Ordinal);
        return new(key[(place + Separator.Length)..], key[..place]);
    }
}

/// <summary>What a role can do with a privilege.</summary>
internal enum PrivilegeState
{
    /// <summary>It does not have it.</summary>
    Revoked,

    /// <summary>It has it.</summary>
    Granted,

    /// <summary>It has it, and can give it to others.</summary>
    Grantable,
}

/// <summary>A privilege that is not as it must be.</summary>
/// <param name="Privilege">The privilege.</param>
/// <param name="From">What the role has.</param>
/// <param name="To">What it must have.</param>
internal readonly record struct PrivilegeChange(Privilege Privilege, PrivilegeState From, PrivilegeState To);

/// <summary>
/// The privileges on an object, as a project says them: only those that are not what PostgreSQL gives to a new object.
/// The owner has every privilege, and all roles have some on functions and types.
/// </summary>
/// <param name="Entries">What is said.</param>
/// <param name="Owner">The owner, when it is known.</param>
/// <param name="IsDefault">Whether a new object gives a privilege to a role that is not its owner.</param>
internal sealed record AccessList(ImmutableDictionary<Privilege, PrivilegeState> Entries, string? Owner, Func<Privilege, bool> IsDefault)
{
    /// <summary>Reads a property.</summary>
    public static ImmutableDictionary<Privilege, PrivilegeState> Read(ImmutableSortedDictionary<string, PropertyValue> value) =>
        value.ToImmutableDictionary(entry => Privilege.Parse(entry.Key), entry => Enum.Parse<PrivilegeState>(((PropertyValue.Text)entry.Value).Value, ignoreCase: true));

    /// <summary>Writes a property.</summary>
    public static ImmutableSortedDictionary<string, PropertyValue> Write(IEnumerable<KeyValuePair<Privilege, PrivilegeState>> entries) =>
        entries.ToImmutableSortedDictionary(entry => entry.Key.ToKey(), PropertyValue (entry) => new PropertyValue.Text(entry.Value.ToString().ToLowerInvariant()), StringComparer.Ordinal);

    /// <summary>What a role has.</summary>
    public PrivilegeState this[Privilege privilege] => Entries.TryGetValue(privilege, out var state) ? state : DefaultOf(privilege);

    /// <summary>What a role has when nobody says anything.</summary>
    public PrivilegeState DefaultOf(Privilege privilege) => privilege.Role == Owner || IsDefault(privilege) ? PrivilegeState.Granted : PrivilegeState.Revoked;

    /// <summary>The list after <c>ALTER ... OWNER TO</c>: PostgreSQL gives to the new owner what the old one has.</summary>
    public AccessList WithOwner(string? owner)
    {
        if (owner == Owner || owner is null || Owner is null)
        {
            return this with { Owner = owner ?? Owner };
        }

        var entries = Entries.Where(entry => entry.Key.Role != Owner && entry.Key.Role != owner).ToImmutableDictionary();
        foreach (var name in Entries.Keys.Where(key => key.Role == Owner).Select(key => key.Name))
        {
            if (this[new(Owner, name)] == PrivilegeState.Revoked && !(Entries.TryGetValue(new(owner, name), out var state) && state != PrivilegeState.Revoked))
            {
                entries = entries.Add(new(owner, name), PrivilegeState.Revoked);
            }
        }

        return this with { Entries = entries, Owner = owner };
    }

    /// <summary>What to change so that an object is as a project says.</summary>
    /// <param name="wanted">What the project says.</param>
    /// <param name="isExtraAllowed">
    /// Whether a privilege that the project does not say can stay as it is, or <see langword="null"/> to leave them all.
    /// </param>
    public IEnumerable<PrivilegeChange> ChangesTo(ImmutableDictionary<Privilege, PrivilegeState> wanted, Func<Privilege, PrivilegeState, bool>? isExtraAllowed)
    {
        var changes = wanted.Select(entry => new PrivilegeChange(entry.Key, this[entry.Key], entry.Value));
        if (isExtraAllowed is not null)
        {
            changes = changes.Concat(Entries.Where(entry => !wanted.ContainsKey(entry.Key) && !isExtraAllowed(entry.Key, entry.Value))
                .Select(entry => new PrivilegeChange(entry.Key, entry.Value, DefaultOf(entry.Key))));
        }

        // An owner can always give its privileges.
        return changes.Where(change => change.From != change.To && !(change.Privilege.Role == Owner && change.From != PrivilegeState.Revoked && change.To != PrivilegeState.Revoked))
            .OrderBy(change => change.Privilege.Role, StringComparer.Ordinal).ThenBy(change => change.Privilege.Name, StringComparer.Ordinal);
    }
}
