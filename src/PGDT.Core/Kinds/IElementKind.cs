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

/// <summary>A name that an element takes besides its own.</summary>
/// <param name="Scope">The set of names (<see cref="IElementKind.NameScope"/>), or one that only counts for generated names.</param>
/// <param name="Name">The name.</param>
/// <param name="IsExclusive">
/// Whether nothing else in the set can have it. If not, only the names that PostgreSQL generates avoid it.
/// </param>
public sealed record TakenName(string Scope, QualifiedName Name, bool IsExclusive = true)
{
    /// <summary>
    /// Whether statements use this name for the element itself, as <c>COMMENT ON INDEX</c>: the index is a part of its
    /// table, but its name is one of the schema.
    /// </summary>
    public bool IsOwnName { get; init; }

    /// <summary>
    /// Whether what uses the name uses the element, as a column whose type is the one of the rows of a table. Then
    /// <see cref="SymbolTable"/> finds the element by it.
    /// </summary>
    public bool IsReference { get; init; }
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
    /// The names that an element takes besides its own, such as the one of the index of a primary key, which no table of
    /// the schema can have.
    /// </summary>
    IEnumerable<TakenName> GetOtherNames(Element element) => [];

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
    /// The place among the parts of the same kind, when PostgreSQL keeps the order in which they are added, as for columns.
    /// </summary>
    long GetPlace(Element element) => 0;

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

    /// <summary>
    /// Whether several statements can say parts of an element, without one that creates it, as for default privileges. For
    /// the other kinds, the second statement is a duplicate.
    /// </summary>
    bool HasSeveralDefinitions => false;

    /// <summary>
    /// Whether it changes what PostgreSQL gives to the elements that are created after it, as default privileges do. Such
    /// changes come as soon as they can.
    /// </summary>
    bool AffectsNewElements => false;

    /// <summary>
    /// Whether it is an object that someone creates and drops. If not, it is a setting of the database: dropping what is
    /// not in the Source is not about it.
    /// </summary>
    bool IsObject => true;

    /// <summary>
    /// Whether an element that only one side has is a Difference. If not, nobody hears of it: it says what every database
    /// has, or the Target has it and the project does not have to say it.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="isInSource">Which side has it.</param>
    /// <param name="context">The two sides.</param>
    bool CountsAlone(Element element, bool isInSource, ComparisonContext context) => true;

    /// <summary>
    /// For a kind of children: whether another element decides that one side has this child and the other does not, as
    /// for the columns that a partition gets from its table. The Difference about that element says enough.
    /// </summary>
    /// <param name="element">The child. Only one side has it.</param>
    /// <param name="context">The two sides.</param>
    bool IsDecidedElsewhere(Element element, ComparisonContext context) => false;

    /// <summary>
    /// Whether what uses an element depends on all its parts, as for a type: a column does not name the attributes of its
    /// type. Otherwise, what uses a part names it, as the columns of a table.
    /// </summary>
    bool IsUsedAsWhole => false;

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
