using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Core.Kinds;

/// <summary>Reads elements from definition scripts.</summary>
public interface IStatementBinder : IElementPart
{
    /// <summary>The statements that this part reads. A shape has one binder.</summary>
    ImmutableArray<StatementShape> Statements { get; }

    /// <summary>
    /// Reads one statement, once even when several of its shapes are for this binder. An <c>ALTER TABLE</c> can also
    /// contain commands for others, to leave alone. The other statements are not known yet, so a name that is not
    /// qualified stays as written until <see cref="IReferenceResolver"/>.
    /// </summary>
    void Bind(ParsedStatement statement, BindingContext context);
}

/// <summary>
/// An element that a statement names without saying what it is: <c>COMMENT ON COLUMN v.c</c> can be about a table or a
/// view, and <c>v</c> can be in any schema of the search path. It is looked up once all statements are read.
/// </summary>
/// <param name="NameScope">The set of names to look in (<see cref="IElementKind.NameScope"/>).</param>
/// <param name="Name">The name as written; one part when <paramref name="Parent"/> says the rest.</param>
/// <param name="Signature">For elements that have one, as the kind writes it.</param>
/// <param name="Parent">What contains the element, for a child.</param>
public sealed record ElementTarget(string NameScope, QualifiedName Name, string? Signature = null, ElementTarget? Parent = null)
{
    /// <summary>
    /// The only kind that the statement accepts, or <see langword="null"/> for any kind of the scope: PostgreSQL refuses
    /// <c>COMMENT ON TABLE</c> for a sequence, but accepts <c>COMMENT ON TYPE</c> for every sort of type.
    /// </summary>
    public string? Kind { get; init; }

    /// <summary>Another kind that the statement accepts next to <see cref="Kind"/>: a function can be an aggregate.</summary>
    public string? OtherKind { get; init; }

    /// <summary>The whole name as written.</summary>
    public QualifiedName FullName => Parent is null ? Name : new([.. Parent.FullName.Parts, .. Name.Parts]);
}

/// <summary>What a statement says about an element.</summary>
/// <param name="Element">
/// The content. With a <paramref name="Target"/>, its id is a placeholder: the target tells the real one.
/// </param>
/// <param name="IsSupplement">
/// Whether another statement defines the element, before or after this one: <c>COMMENT ON</c>, <c>GRANT</c>,
/// <c>ALTER ... OWNER TO</c>.
/// </param>
/// <param name="Target">
/// For a supplement, the element it completes. For a definition, what contains the element, as the table of a trigger;
/// <see langword="null"/> when the element is top-level.
/// </param>
public sealed record BoundElement(Element Element, bool IsSupplement, ElementTarget? Target);

/// <summary>Collects what a statement says. One instance per statement.</summary>
public sealed class BindingContext(string path, SourceText text, ProjectOptions options, KindServices? services = null) : KindContext(services)
{
    private readonly List<(ElementBuilder Element, bool IsSupplement, ElementTarget? Target)> _elements = [];

    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report what is wrong with the statement.</summary>
    public DiagnosticBag Diagnostics { get; } = new();

    /// <summary>What the statement says, so far.</summary>
    public ImmutableArray<BoundElement> Elements =>
        [.. _elements.Select(bound => new BoundElement(bound.Element.Build(), bound.IsSupplement, bound.Target))];

    /// <summary>Starts a top-level element that the statement creates.</summary>
    /// <param name="id">Its id.</param>
    /// <param name="span">Its name in the script.</param>
    public ElementBuilder Define(ElementId id, TextSpan span) => Add(new(id), span, isSupplement: false, target: null);

    /// <summary>Starts a child of an element that the same statement creates, such as a column.</summary>
    public ElementBuilder DefineChild(ElementBuilder parent, ElementId id, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return Prepare(parent.Child(id), span);
    }

    /// <summary>Starts a child of an element that another statement creates, such as a trigger.</summary>
    /// <param name="parent">What contains it.</param>
    /// <param name="kind">Its kind.</param>
    /// <param name="name">Its own name.</param>
    /// <param name="span">Its name in the script.</param>
    public ElementBuilder DefineChild(ElementTarget parent, string kind, string name, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(parent);
        return Add(new ElementBuilder(new ElementId(kind, parent.FullName.Append(name))), span, isSupplement: false, parent);
    }

    /// <summary>Starts to complete an element that another statement creates, before or after this one.</summary>
    /// <param name="target">The element.</param>
    /// <param name="span">Its name in the script.</param>
    public ElementBuilder Supplement(ElementTarget target, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(target);
        return Add(new ElementBuilder(new ElementId(target.NameScope, target.FullName, target.Signature)), span, isSupplement: true, target);
    }

    /// <summary>The name of an object to create: in the default schema unless the script says otherwise.</summary>
    public QualifiedName QualifyNew(string? schema, string name) =>
        new(string.IsNullOrEmpty(schema) ? Options.DefaultSchema : schema, name);

    /// <summary>A place in the file.</summary>
    public SourceLocation Locate(TextSpan span) => SourceLocation.Create(path, text, span);

    private ElementBuilder Add(ElementBuilder element, TextSpan span, bool isSupplement, ElementTarget? target)
    {
        _elements.Add((element, isSupplement, target));
        return Prepare(element, span);
    }

    private ElementBuilder Prepare(ElementBuilder element, TextSpan span)
    {
        element.Origin = Locate(span);
        return element;
    }
}
