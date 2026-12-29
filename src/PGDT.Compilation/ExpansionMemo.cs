using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Compilation;

/// <summary>
/// What an element took from others, and what it asked to know it. As long as the answers are the same, so is the result:
/// analysing again the query of each view would be most of the time after a key.
/// </summary>
/// <param name="Input">The element as the scripts say.</param>
/// <param name="Templates">What it copies.</param>
/// <param name="Output">The element with its copies, before PostgreSQL chooses names.</param>
/// <param name="Questions">In their order: an answer can lead to another question.</param>
/// <param name="Comments">The comments to copy.</param>
/// <param name="Diagnostics">The problems.</param>
internal sealed record ExpansionMemo(
    Element Input, ImmutableArray<ElementTarget> Templates, Element Output, ImmutableArray<ExpansionQuestion> Questions,
    ImmutableArray<(ElementId Template, ElementId From, ElementId To)> Comments, ImmutableArray<Diagnostic> Diagnostics)
{
    /// <summary>Whether two elements are the same at the same place: Diagnostics and dependencies have places too.</summary>
    public static bool IsSame(Element left, Element right) => ReferenceEquals(left, right)
        || (left.Equals(right) && left.SelfAndDescendants().Zip(right.SelfAndDescendants())
            .All(pair => pair.First.Origin == pair.Second.Origin && pair.First.IsNameGenerated == pair.Second.IsNameGenerated));

    /// <summary>Whether the questions still have the same answers.</summary>
    public bool Matches(Func<ElementTarget, Element?> find, Func<string, QualifiedName, IEnumerable<Element>> findAll) =>
        Questions.All(question => question.Answer.AsSpan().SequenceEqual([.. question.Ask(find, findAll)], SameElement.Instance));

    private sealed class SameElement : IEqualityComparer<Element>
    {
        public static SameElement Instance { get; } = new();

        public bool Equals(Element? x, Element? y) => x is not null && y is not null && IsSame(x, y);

        public int GetHashCode(Element obj) => obj.Id.GetHashCode();
    }
}

/// <summary>A question of an <see cref="ITemplateExpander"/>: either a target, or a name in a scope.</summary>
internal sealed record ExpansionQuestion(ElementTarget? Target, string Scope, QualifiedName? Name, ImmutableArray<Element> Answer)
{
    public IEnumerable<Element> Ask(Func<ElementTarget, Element?> find, Func<string, QualifiedName, IEnumerable<Element>> findAll) =>
        Target is null ? findAll(Scope, Name!) : find(Target) is { } found ? [found] : [];
}
