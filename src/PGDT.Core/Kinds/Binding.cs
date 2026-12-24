using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Core.Kinds;

/// <summary>Reads elements from definition scripts.</summary>
public interface IStatementBinder : IElementKind
{
    /// <summary>The statements this kind reads. A statement has one binder, which may create elements of other kinds.</summary>
    ImmutableArray<StatementShape> Statements { get; }

    /// <summary>
    /// Reads one statement. It is alone: the other statements are not known yet, so a name that is not qualified
    /// stays as written until <see cref="IReferenceResolver"/>.
    /// </summary>
    void Bind(ParsedStatement statement, BindingContext context);
}

/// <summary>What a statement says about an element.</summary>
/// <param name="Element">The content.</param>
/// <param name="ParentId">For a supplement about a child, the element that contains it.</param>
/// <param name="IsSupplement">
/// Whether the element is defined by another statement: <c>COMMENT ON</c>, <c>GRANT</c>, <c>ALTER ... OWNER TO</c>.
/// </param>
public sealed record BoundElement(Element Element, ElementId? ParentId, bool IsSupplement);

/// <summary>Collects what a statement says. One instance per statement.</summary>
public sealed class BindingContext(string path, SourceText text, ProjectOptions options)
{
    private readonly List<(ElementBuilder Element, ElementId? ParentId, bool IsSupplement)> _elements = [];

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report what is wrong with the statement.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>What the statement says, so far.</summary>
    public ImmutableArray<BoundElement> Elements =>
        [.. _elements.Select(bound => new BoundElement(bound.Element.Build(), bound.ParentId, bound.IsSupplement))];

    /// <summary>Starts a top-level element that the statement creates.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="span">Its name in the script.</param>
    public ElementBuilder Define(ElementId id, TextSpan span) => Add(new(id), span, parentId: null, isSupplement: false);

    /// <summary>Starts a child of an element that the statement creates.</summary>
    public ElementBuilder DefineChild(ElementBuilder parent, ElementId id, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return Prepare(parent.Child(id), span);
    }

    /// <summary>Starts to complete an element that another statement creates, before or after this one.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="span">Its name in the script.</param>
    /// <param name="parentId">The element that contains it, for a child.</param>
    public ElementBuilder Supplement(ElementId id, TextSpan span, ElementId? parentId = null) =>
        Add(new(id), span, parentId, isSupplement: true);

    /// <summary>The name of an object to create: in the default schema unless the script says otherwise.</summary>
    public QualifiedName QualifyNew(string? schema, string name) =>
        new(string.IsNullOrEmpty(schema) ? Options.DefaultSchema : schema, name);

    /// <summary>A place in the file.</summary>
    public SourceLocation Locate(TextSpan span) => SourceLocation.Create(path, text, span);

    private ElementBuilder Add(ElementBuilder element, TextSpan span, ElementId? parentId, bool isSupplement)
    {
        _elements.Add((element, parentId, isSupplement));
        return Prepare(element, span);
    }

    private ElementBuilder Prepare(ElementBuilder element, TextSpan span)
    {
        element.Origin = Locate(span);
        return element;
    }
}
