using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;

namespace PGDT.Core.Kinds;

/// <summary>
/// A kind whose definitions can copy parts of another element, as <c>CREATE TABLE a (LIKE b)</c> does. PostgreSQL forgets
/// the template once the copy is done, and so does the Model.
/// </summary>
public interface ITemplateExpander : IElementKind
{
    /// <summary>What an element copies, as written. Empty for most.</summary>
    ImmutableArray<ElementTarget> GetTemplates(Element element);

    /// <summary>
    /// Adds the copies. Everything in the project is defined by then, and the templates are complete: they have their own
    /// copies, and the names that PostgreSQL generates. Only comments are still missing.
    /// </summary>
    void Expand(ElementBuilder element, ExpansionContext context);
}

/// <summary>What an <see cref="ITemplateExpander"/> can see.</summary>
/// <param name="find">Looks a template up.</param>
/// <param name="copyComment">Copies the comment of a child of a template, once comments are known.</param>
/// <param name="diagnostics">Where to report problems.</param>
public sealed class ExpansionContext(Func<ElementTarget, Element?> find, Action<Element, ElementId, ElementId> copyComment, DiagnosticBag diagnostics)
{
    /// <summary>Where to report problems.</summary>
    public DiagnosticBag Diagnostics { get; } = diagnostics;

    /// <summary>A template, or <see langword="null"/> when nothing has this name.</summary>
    public Element? Find(ElementTarget target) => find(target);

    /// <summary>Gives a child of the copy the comment of a child of the template.</summary>
    /// <param name="template">The template.</param>
    /// <param name="from">Its child.</param>
    /// <param name="to">The child of the element that is being expanded.</param>
    public void CopyComment(Element template, ElementId from, ElementId to) => copyComment(template, from, to);
}
