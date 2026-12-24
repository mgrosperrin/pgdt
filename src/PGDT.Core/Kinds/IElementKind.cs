using System.Collections.Immutable;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>
/// A family of database objects: what its elements look like. What PGDT can do with them comes from the other
/// interfaces of this namespace, which a kind implements as needed (ADR 0006).
/// </summary>
/// <remarks>
/// <see cref="ElementKindRegistry"/> finds the implementations: no list to edit. An implementation has a constructor
/// without parameters and no state, and is called from several threads.
/// </remarks>
public interface IElementKind
{
    /// <summary>The first part of an <see cref="ElementId"/>: lower-case letters, digits and hyphens. It is stable.</summary>
    string Id { get; }

    /// <summary>The name for people, such as "table".</summary>
    Message DisplayName { get; }

    /// <summary>
    /// The kind that contains this one, such as <c>table</c> for a column, or <see langword="null"/> for elements that
    /// belong to a schema or to the database.
    /// </summary>
    string? ParentKind => null;

    /// <summary>The properties of the elements, except the comment.</summary>
    ImmutableArray<ElementProperty> Properties { get; }

    /// <summary>The page of <c>docs/user</c> that describes what is supported, such as <c>objects/table.md</c>.</summary>
    string DocumentationPage { get; }
}
