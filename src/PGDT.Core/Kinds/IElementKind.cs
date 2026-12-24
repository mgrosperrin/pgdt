using System.Collections.Immutable;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>
/// Something that knows a part of what elements are: an <see cref="IElementKind"/>, or an <see cref="IElementFacet"/>
/// that adds to several kinds. What PGDT can do with that part comes from the other interfaces of this namespace,
/// which it implements as needed (ADR 0006).
/// </summary>
/// <remarks>
/// <see cref="ElementKindRegistry"/> finds the implementations: no list to edit. An implementation has a constructor
/// without parameters and no state, and is called from several threads.
/// </remarks>
public interface IElementPart
{
    /// <summary>The properties that this part adds to elements, except the comment.</summary>
    ImmutableArray<ElementProperty> Properties { get; }
}

/// <summary>A family of database objects: what its elements look like.</summary>
public interface IElementKind : IElementPart
{
    /// <summary>The first part of an <see cref="ElementId"/>: lower-case letters, digits and hyphens. It is stable.</summary>
    string Id { get; }

    /// <summary>The name for people, such as "table".</summary>
    Message DisplayName { get; }

    /// <summary>
    /// The set of names that this kind shares with others: two elements of one set cannot have the same name. Tables,
    /// views, indexes and sequences share <c>relation</c>. A statement often gives a name of the set and not the kind:
    /// <c>ALTER TABLE v OWNER TO x</c> is valid for a view.
    /// </summary>
    string NameScope => Id;

    /// <summary>
    /// The kinds that can contain this one, such as <c>table</c> and <c>view</c> for a trigger; empty for elements that
    /// belong to a schema or to the database.
    /// </summary>
    ImmutableArray<string> ParentKinds => [];

    /// <summary>
    /// The schema that an element is in, for filters: for a schema, itself. <see langword="null"/> when it belongs to the
    /// database.
    /// </summary>
    string? SchemaOf(ElementId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.Name.Parts.Length > 1 ? id.Name.Parts[0] : null;
    }

    /// <summary>
    /// Whether a new database already has an element, such as the schema <c>public</c>. A project does not have to say
    /// it: that only the Target has it means nothing.
    /// </summary>
    bool IsInNewDatabase(ElementId id) => false;

    /// <summary>
    /// Whether an element is as PostgreSQL makes it, when a new database already has it or when another element brings
    /// it. Nobody then has to hear about it.
    /// </summary>
    bool IsAsCreated(Element element) => element?.Comment is null;

    /// <summary>The page of <c>docs/user</c> that describes what is supported, such as <c>objects/table.md</c>.</summary>
    string DocumentationPage { get; }
}

/// <summary>
/// Properties that several kinds have in common, or that a separate family of features adds to a kind: the owner,
/// privileges, row-level security.
/// </summary>
public interface IElementFacet : IElementPart
{
    /// <summary>Whether elements of a kind have these properties.</summary>
    bool AppliesTo(IElementKind kind);
}
