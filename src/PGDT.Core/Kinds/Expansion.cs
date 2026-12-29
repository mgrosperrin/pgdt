using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Core.Kinds;

/// <summary>
/// A kind whose definitions can copy parts of another element, as <c>CREATE TABLE a (LIKE b)</c> does, or take its columns
/// from others, as a view does. PostgreSQL forgets
/// the template once the copy is done, and so does the Model.
/// </summary>
public interface ITemplateExpander : IElementKind
{
    /// <summary>What an element copies, as written. Empty for most.</summary>
    ImmutableArray<ElementTarget> GetTemplates(Element element);

    /// <summary>Whether <see cref="Expand"/> is useful. A view has columns even when it reads no table.</summary>
    bool MustExpand(Element element) => !GetTemplates(element).IsEmpty;

    /// <summary>
    /// Adds the copies. Everything in the project is defined by then, and the templates are complete: they have their own
    /// copies, and the names that PostgreSQL generates. Only comments are still missing.
    /// </summary>
    void Expand(ElementBuilder element, ExpansionContext context);
}

/// <summary>What an <see cref="ITemplateExpander"/> can see.</summary>
/// <param name="find">Looks a template up.</param>
/// <param name="findAll">Looks up everything with a complete name.</param>
/// <param name="copyComment">Copies the comment of a child of a template, once comments are known.</param>
/// <param name="diagnostics">Where to report problems.</param>
/// <param name="options">The settings of the project.</param>
/// <param name="services">What else the phase gives.</param>
public sealed class ExpansionContext(
    Func<ElementTarget, Element?> find, Func<string, QualifiedName, IEnumerable<Element>> findAll, Action<Element, ElementId, ElementId> copyComment, DiagnosticBag diagnostics,
    ProjectOptions options, KindServices? services = null) : KindContext(services)
{
    /// <summary>The settings of the project.</summary>
    public ProjectOptions Options { get; } = options;

    /// <summary>Where to report problems.</summary>
    public DiagnosticBag Diagnostics { get; } = diagnostics;

    /// <summary>A template, or <see langword="null"/> when nothing has this name.</summary>
    public Element? Find(ElementTarget target) => find(target);

    /// <summary>The elements with a complete name: several when they have signatures.</summary>
    /// <param name="scope">The set of names (<see cref="IElementKind.NameScope"/>).</param>
    /// <param name="name">The name.</param>
    public IEnumerable<Element> FindAll(string scope, QualifiedName name) => findAll(scope, name);

    /// <summary>Gives a child of the copy the comment of a child of the template.</summary>
    /// <param name="template">The template.</param>
    /// <param name="from">Its child.</param>
    /// <param name="to">The child of the element that is being expanded.</param>
    public void CopyComment(Element template, ElementId from, ElementId to) => copyComment(template, from, to);
}
