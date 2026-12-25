using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Compilation;

/// <summary>
/// Puts together what the statements say, in any order: gives every element its final id, adds the implicit ones, then
/// what completes them. Its work grows with the number of elements only.
/// </summary>
internal sealed class Assembler(CompilationSettings settings, DiagnosticBag diagnostics, IReadOnlyDictionary<ElementId, ExpansionMemo>? known = null)
{
    private readonly ElementKindRegistry _kinds = settings.Kinds;
    private readonly Dictionary<ElementId, Slot> _slots = [];
    private readonly Dictionary<(string Scope, QualifiedName Name), List<Slot>> _names = [];
    private readonly ILookup<string, IElementKind> _kindsByScope = settings.Kinds.Kinds.ToLookup(kind => kind.NameScope, StringComparer.Ordinal);
    private readonly List<(ElementId Template, ElementId From, ElementId Copy, ElementId To)> _comments = [];

    private readonly Dictionary<ElementId, ExpansionMemo> _expansions = [];
    private readonly List<(ElementBuilder Element, SourceLocation Origin, bool IsDefinition)> _others = [];

    // From the provisional ids of the copies.
    private readonly Dictionary<ElementId, ElementId> _generated = [];
    private Dictionary<(string Scope, QualifiedName Name), (Slot Slot, ElementId Element)>? _ownNames;
    private SymbolTable? _symbols;
    private bool _areNamesKnown;

    /// <summary>The statements that say more about an element that has a definition.</summary>
    public ImmutableArray<OtherStatement> OtherStatements => [.. _others.Select(other => new OtherStatement(other.Element.Id, other.Origin, other.IsDefinition))];

    /// <summary>What elements took from others, for the next version of the project.</summary>
    public IReadOnlyDictionary<ElementId, ExpansionMemo> Expansions => _expansions;

    /// <summary>Puts bound elements together.</summary>
    /// <param name="bound">Sorted: when two statements disagree, the first one wins.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns>The top-level elements, sorted by id.</returns>
    public ImmutableArray<Element> Assemble(IReadOnlyCollection<BoundElement> bound, CancellationToken cancellationToken)
    {
        foreach (var element in settings.Packages.Elements)
        {
            Add(new(element));
        }

        DefineElements([.. bound.Where(item => item is { IsSupplement: false, Target: null }).Select(item => item.Element)]);
        cancellationToken.ThrowIfCancellationRequested();

        // What contains others first.
        foreach (var child in bound.Where(item => item is { IsSupplement: false, Target: not null }).OrderBy(item => Depth(item.Target!)))
        {
            DefineChild(child.Element, child.Target!);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var names = new HashSet<(string Scope, QualifiedName Name)>();
        var unnamed = new List<Slot>();
        var copies = new HashSet<ElementId>();
        foreach (var slot in _slots.Values)
        {
            var element = slot.Build();
            var hasProvisional = AddNames(element, names);
            if (slot.Provider is null && _kinds.Get(slot.Id.Kind) is ITemplateExpander expander && expander.MustExpand(element))
            {
                copies.Add(slot.Id);
            }
            else if (hasProvisional)
            {
                unnamed.Add(slot);
            }
        }

        var context = new NamingContext((scope, name) => names.Contains((scope, name)), settings.Services);
        GenerateNames(unnamed, names, context);
        ExpandTemplates(copies, names, context);
        AddImplicitElements(names, context);
        CheckOtherNames();
        cancellationToken.ThrowIfCancellationRequested();
        _areNamesKnown = true;
        foreach (var supplement in bound.Where(item => item.IsSupplement))
        {
            Complete(supplement.Element, supplement.Target!);
        }

        CopyComments();

        return [.. _slots.Values.Select(slot => slot.Build()).OrderBy(element => element.Id)];

        static int Depth(ElementTarget target) => target.Parent is null ? 1 : Depth(target.Parent) + 1;
    }

    private void DefineElements(ImmutableArray<Element> definitions)
    {
        // Signatures can use any name of the project, but no name depends on a signature.
        ResolutionContext? context = null;
        foreach (var definition in definitions)
        {
            var id = definition.Id;
            if (id.Signature is { } signature && _kinds.Get(id.Kind) is ISignatureResolver resolver)
            {
                context ??= new(new(_kinds, settings.Packages.Elements.Concat(definitions)), settings.Options, services: settings.Services);
                id = new(id.Kind, id.Name, resolver.ResolveSignature(signature, context));
            }

            if (_names.GetValueOrDefault(Key(id))?.Find(other => other.Id.Signature == id.Signature) is { } first)
            {
                if (first.Provider is null && _kinds.Get(id.Kind).HasSeveralDefinitions)
                {
                    first.IsChanged = true;
                    Merge(first.Builder, definition.ToBuilder().WithId(first.Id).Build());
                    Remember(first.Builder, definition, isDefinition: true);
                    continue;
                }

                if (first.Provider is null || !settings.Packages.IsBroughtByExtension(first.Id))
                {
                    ReportDuplicate(definition, first.Origin, first.Provider);
                    continue;
                }

                // As in one project, what someone wrote wins over what an extension brings.
                Remove(first);
            }

            Add(new(id == definition.Id ? definition : definition.ToBuilder().WithId(id).Build()));
        }
    }

    private void DefineChild(Element child, ElementTarget target)
    {
        if (!TryFind(target, out var slot, out var parent))
        {
            ReportUnknown(child, target);
            return;
        }

        var kind = _kinds.Get(child.Id.Kind);
        if (!kind.ParentKinds.Contains(parent.Id.Kind))
        {
            diagnostics.Add(new(CompilationDiagnostics.WrongParent, child.Origin,
                CompilationMessages.PGDT2008(child.Id.Name.Name, kind.DisplayName, parent.Id, _kinds.Get(parent.Id.Kind).DisplayName)));
            return;
        }

        var id = new ElementId(child.Id.Kind, parent.Id.Name.Append(child.Id.Name.Name), child.Id.Signature);
        for (var number = 1; child.IsNameGenerated && parent.HasChild(id); number++)
        {
            // Several statements can leave a name out, and the order of the numbers is theirs.
            id = new(id.Kind, parent.Id.Name.Append(string.Create(CultureInfo.InvariantCulture, $"{child.Id.Name.Name}{number:D4}")), id.Signature);
        }

        if (parent.HasChild(id))
        {
            ReportDuplicate(child, parent.Child(id).Origin, parent.Child(id).Provider);
            return;
        }

        if (IsExternal(child, parent))
        {
            return;
        }

        slot.IsChanged = true;
        parent.AddChild(child.ToBuilder().WithId(id));
    }

    /// <summary>Adds the names of an element and of everything in it.</summary>
    /// <returns>Whether one of them is provisional.</returns>
    private bool AddNames(Element element, HashSet<(string Scope, QualifiedName Name)> names)
    {
        // A Package has the final names.
        var hasProvisional = element is { IsNameGenerated: true, Provider: null };
        names.Add(Key(element.Id));
        if (!hasProvisional)
        {
            AddOtherNames(element, names);
        }

        foreach (var child in element.Children)
        {
            hasProvisional |= AddNames(child, names);
        }

        return hasProvisional;
    }

    private void AddOtherNames(Element element, HashSet<(string Scope, QualifiedName Name)> names) =>
        names.UnionWith(_kinds.Get(element.Id.Kind).GetOtherNames(element).Select(name => (name.Scope, name.Name)));

    /// <summary>Reports an element that takes the name of another one, such as a primary key with the name of a table.</summary>
    private void CheckOtherNames()
    {
        var taken = new Dictionary<(string Scope, QualifiedName Name), Element>();
        foreach (var element in _slots.Values.OrderBy(slot => slot.Id).SelectMany(slot => slot.Build().SelfAndDescendants()))
        {
            foreach (var name in _kinds.Get(element.Id.Kind).GetOtherNames(element).Where(name => name.IsExclusive))
            {
                var key = (name.Scope, name.Name);
                if (_names.GetValueOrDefault(key) is [var slot, ..])
                {
                    ReportDuplicate(element, slot.Origin, slot.Provider, slot.Id);
                }
                else if (!taken.TryAdd(key, element))
                {
                    ReportDuplicate(element, taken[key].Origin, taken[key].Provider, taken[key].Id);
                }
            }
        }
    }

    /// <summary>Copies what elements take from others, which are complete before that.</summary>
    private void ExpandTemplates(HashSet<ElementId> copies, HashSet<(string Scope, QualifiedName Name)> names, NamingContext naming)
    {
        var isDone = new Dictionary<ElementId, bool>();
        foreach (var id in copies.Order())
        {
            if (!isDone.ContainsKey(id))
            {
                Expand(_slots[id]);
            }
        }

        void Expand(Slot slot)
        {
            isDone.Add(slot.Id, false);
            var expander = (ITemplateExpander)_kinds.Get(slot.Id.Kind);
            var input = slot.Build();
            var memo = known?.GetValueOrDefault(slot.Id) is { } before && ExpansionMemo.IsSame(before.Input, input) ? before : null;
            var templates = memo?.Templates ?? expander.GetTemplates(input);
            foreach (var target in templates)
            {
                if (!TryFind(target, out var template, out _) || !copies.Contains(template.Id))
                {
                    continue;
                }

                if (!isDone.TryGetValue(template.Id, out var isComplete))
                {
                    Expand(template);
                }
                else if (!isComplete)
                {
                    diagnostics.Add(new(CompilationDiagnostics.CopyOfItself, slot.Origin, CompilationMessages.PGDT2021(slot.Id, template.Id)));
                }
            }

            if (memo?.Matches(Find, FindAll) != true)
            {
                memo = ExpandNow(slot, expander, input, templates);
            }

            _expansions.Add(slot.Id, memo);
            slot.Replace(memo.Output);
            diagnostics.AddRange(memo.Diagnostics);
            _comments.AddRange(memo.Comments.Select(comment => (comment.Template, comment.From, slot.Id, comment.To)));
            if (AddNames(slot.Build(), names))
            {
                GenerateNames([slot], names, naming);
            }

            isDone[slot.Id] = true;
        }

        ExpansionMemo ExpandNow(Slot slot, ITemplateExpander expander, Element input, ImmutableArray<ElementTarget> templates)
        {
            var (questions, comments, problems) = (new List<ExpansionQuestion>(), new List<(ElementId, ElementId, ElementId)>(), new DiagnosticBag());
            var builder = input.ToBuilder();
            expander.Expand(builder, new(
                target =>
                {
                    var found = Find(target);
                    questions.Add(new(target, "", null, found is null ? [] : [found]));
                    return found;
                },
                (scope, name) =>
                {
                    ImmutableArray<Element> found = [.. FindAll(scope, name)];
                    questions.Add(new(null, scope, name, found));
                    return found;
                },
                (template, from, to) => comments.Add((template.Id, from, to)),
                problems, settings.Options, settings.Services));
            return new(input, templates, builder.Build(), [.. questions], [.. comments], problems.ToImmutable());
        }

        IEnumerable<Element> FindAll(string scope, QualifiedName name) => (_names.GetValueOrDefault((scope, name)) ?? []).Select(found => found.Build());

        Element? Find(ElementTarget target)
        {
            if (!TryFind(target, out var template, out _))
            {
                return null;
            }

            // What the element does not name itself, such as the view whose rows a function returns.
            if (copies.Contains(template.Id) && !isDone.ContainsKey(template.Id))
            {
                Expand(template);
            }

            return template.Build();
        }
    }

    /// <summary>In the order of the copies, since one can be the template of another.</summary>
    private void CopyComments()
    {
        foreach (var (template, from, copy, to) in _comments)
        {
            // What a script says about the copy wins.
            _slots[copy].IsChanged = true;
            var child = _slots[copy].Builder.Child(_generated.GetValueOrDefault(to, to));
            child.Comment ??= _slots[template].Build().Children.First(item => item.Id.Equals(from)).Comment;
        }
    }

    /// <summary>The names that PostgreSQL chooses, once those that the scripts give are known.</summary>
    private void GenerateNames(List<Slot> unnamed, HashSet<(string Scope, QualifiedName Name)> names, NamingContext context)
    {
        var renamed = new List<ElementId>();
        foreach (var slot in unnamed.Where(slot => slot is { IsNameGenerated: true, Provider: null }).OrderBy(slot => slot.Id))
        {
            var element = slot.Build();
            Remove(slot);
            names.Remove(Key(slot.Id));
            var id = new ElementId(slot.Id.Kind, Generate(element, parent: null), slot.Id.Signature);
            Add(new(element.ToBuilder().WithId(id).Build()));
            AddOtherNames(_slots[id].Build(), names);
            renamed.Add(id);
        }

        foreach (var slot in unnamed.Where(slot => slot is not { IsNameGenerated: true, Provider: null }).Select(slot => slot.Id).Concat(renamed).Order().Select(id => _slots[id]))
        {
            slot.IsChanged = true;
            GenerateChildren(slot.Builder);
        }

        void GenerateChildren(ElementBuilder parent)
        {
            foreach (var child in parent.Children.Where(child => child is { IsNameGenerated: true, Provider: null }).ToArray())
            {
                parent.RemoveChild(child.Id);
                names.Remove(Key(child.Id));
                var id = new ElementId(child.Id.Kind, Generate(child.Build(), parent.Build()), child.Id.Signature);
                var named = child.WithId(id);
                parent.AddChild(named);
                AddOtherNames(named.Build(), names);
                _generated[child.Id] = id;
            }

            foreach (var child in parent.Children)
            {
                GenerateChildren(child);
            }
        }

        QualifiedName Generate(Element element, Element? parent)
        {
            var name = _kinds.Get(element.Id.Kind) is INameGenerator generator
                ? generator.GenerateName(element, parent, context)
                : throw new InvalidOperationException($"The kind {element.Id.Kind} leaves elements without a name and does not implement {nameof(INameGenerator)}.");
            return names.Add((_kinds.Get(element.Id.Kind).NameScope, name))
                ? name
                : throw new InvalidOperationException($"The kind {element.Id.Kind} gave the name {name}, which is in use.");
        }
    }

    /// <summary>
    /// Adds what comes with other elements, and says which one brings it. When a project defines two extensions that
    /// bring a third one, the first one to be created brings it: an element that others need is visited before them.
    /// </summary>
    private void AddImplicitElements(HashSet<(string Scope, QualifiedName Name)> names, NamingContext context)
    {
        var visited = new HashSet<ElementId>();
        foreach (var source in _slots.Values.Where(IsSource).OrderBy(slot => slot.Id).ToArray())
        {
            Visit(source);
        }

        void Visit(Slot source)
        {
            if (!visited.Add(source.Id))
            {
                return;
            }

            var brought = new List<Slot>();
            Expand(source, brought);
            foreach (var slot in brought)
            {
                // Another source, visited since, can have brought it.
                visited.Add(slot.Id);
                if (_slots.ContainsKey(slot.Id))
                {
                    continue;
                }

                if (_names.TryGetValue(Key(slot.Id), out var others) && others.Find(other => other.Id.Signature == slot.Id.Signature) is { } first)
                {
                    ReportDuplicate(slot.Build(), first.Origin, first.Provider);
                    continue;
                }

                Add(slot);
            }
        }

        void Expand(Slot source, List<Slot> brought)
        {
            foreach (var builder in ((IImplicitElementSource)_kinds.Get(source.Id.Kind)).GetImplicitElements(source.Build(), context))
            {
                // A project can also define it, as an extension that another one would install.
                if (_slots.TryGetValue(builder.Id, out var known))
                {
                    if (IsSource(known))
                    {
                        Visit(known);
                    }

                    continue;
                }

                if (brought.Exists(other => other.Id == builder.Id))
                {
                    continue;
                }

                builder.Origin ??= source.Origin;
                var slot = new Slot(builder.Build());
                brought.Add(slot);
                names.Add(Key(slot.Id));
                if (IsSource(slot))
                {
                    Expand(slot, brought);
                }
            }
        }

        // The Package has what its elements bring.
        bool IsSource(Slot slot) => slot.Provider is null && _kinds.Get(slot.Id.Kind) is IImplicitElementSource;
    }

    private void Merge(ElementBuilder element, Element other)
    {
        foreach (var name in element.Merge(other))
        {
            var property = _kinds.PartsOf(element.Id.Kind).SelectMany(part => part.Properties).Append(ElementProperty.Comment)
                .FirstOrDefault(property => property.Name == name);
            diagnostics.Add(new(CompilationDiagnostics.Conflict, other.Origin,
                CompilationMessages.PGDT2004(property is null ? name : property.DisplayName, element.Id)));
        }
    }

    private void Complete(Element supplement, ElementTarget target)
    {
        // ALTER TABLE can name an index, which has no owner of its own.
        if (!TryFind(target, out var slot, out var element)
            || supplement.Values.Keys.Any(name => !_kinds.PartsOf(element.Id.Kind).SelectMany(part => part.Properties).Any(property => property.Name == name)))
        {
            ReportUnknown(supplement, target);
            return;
        }

        if (IsExternal(supplement, element))
        {
            return;
        }

        slot.IsChanged = true;
        Merge(element, supplement.ToBuilder().WithId(element.Id).Build());
        Remember(element, supplement, isDefinition: false);
    }

    private void Remember(ElementBuilder element, Element statement, bool isDefinition)
    {
        if (statement.Origin is { } origin)
        {
            _others.Add((element, origin, isDefinition));
        }
    }

    private bool TryFind(ElementTarget target, [NotNullWhen(true)] out Slot? slot, [NotNullWhen(true)] out ElementBuilder? element)
    {
        slot = null;
        element = null;
        if (target.Parent is null)
        {
            slot = FindTopLevel(target);
            element = slot?.Builder;
            if (slot is null && _areNamesKnown && settings.Options.GetCandidates(target.Name).Select(name => (target.NameScope, name)).FirstOrDefault((_ownNames ??= IndexOwnNames()).ContainsKey) is { name: not null } key)
            {
                (slot, var child) = _ownNames[key];
                element = child == slot.Id ? slot.Builder : Descendant(slot.Builder, child);
            }
        }
        else if (TryFind(target.Parent, out slot, out var parent))
        {
            element = _kindsByScope[target.NameScope]
                .Select(kind => new ElementId(kind.Id, parent.Id.Name.Append(target.Name.Name), target.Signature))
                .Where(parent.HasChild).Select(parent.Child).FirstOrDefault();
        }

        return slot is not null && element is not null && (target.Kind is null || target.Kind == element.Id.Kind || target.OtherKind == element.Id.Kind);
    }

    /// <summary>
    /// Finds what statements call by another name than its id, such as an index, which is a part of its table. Once all the
    /// names are known.
    /// </summary>
    private Dictionary<(string Scope, QualifiedName Name), (Slot Slot, ElementId Element)> IndexOwnNames()
    {
        var found = new Dictionary<(string Scope, QualifiedName Name), (Slot Slot, ElementId Element)>();
        foreach (var slot in _slots.Values.OrderBy(slot => slot.Id))
        {
            foreach (var element in slot.Build().SelfAndDescendants())
            {
                foreach (var name in _kinds.Get(element.Id.Kind).GetOtherNames(element).Where(name => name.IsOwnName))
                {
                    found.TryAdd((name.Scope, name.Name), (slot, element.Id));
                }
            }
        }

        return found;
    }

    private static ElementBuilder? Descendant(ElementBuilder element, ElementId id) =>
        element.HasChild(id) ? element.Child(id) : element.Children.Select(child => Descendant(child, id)).FirstOrDefault(found => found is not null);

    private Slot? FindTopLevel(ElementTarget target)
    {
        var signature = target.Signature;
        if (signature is not null && _kindsByScope[target.NameScope].OfType<ISignatureResolver>().FirstOrDefault() is { } resolver)
        {
            _symbols ??= new(_kinds, _slots.Values.Select(slot => slot.Build()));
            signature = resolver.ResolveSignature(signature, new(_symbols, settings.Options, services: settings.Services));
        }

        foreach (var name in settings.Options.GetCandidates(target.Name))
        {
            var slots = _names.GetValueOrDefault((target.NameScope, name)) ?? [];
            if (slots.Find(slot => slot.Id.Signature == signature) is { } found)
            {
                return found;
            }

            // A routine without its arguments: fine when there is only one.
            if (signature is null && slots.Count > 0)
            {
                return slots is [var only] ? only : null;
            }
        }

        return null;
    }

    private void Add(Slot slot)
    {
        _slots.Add(slot.Id, slot);
        if (!_names.TryGetValue(Key(slot.Id), out var slots))
        {
            _names.Add(Key(slot.Id), slots = []);
        }

        slots.Add(slot);
    }

    private void Remove(Slot slot)
    {
        _slots.Remove(slot.Id);
        _names[Key(slot.Id)].Remove(slot);
    }

    private (string Scope, QualifiedName Name) Key(ElementId id) => (_kinds.Get(id.Kind).NameScope, id.Name);

    /// <param name="element">The second one.</param>
    /// <param name="first">Where the first one is.</param>
    /// <param name="provider">What provides the first one.</param>
    /// <param name="other">The first one, when it is something else that has the name.</param>
    private void ReportDuplicate(Element element, SourceLocation? first, ElementProvider? provider, ElementId? other = null) => diagnostics.Add(provider is null
        ? new(CompilationDiagnostics.Duplicate, element.Origin, CompilationMessages.PGDT2002(other ?? element.Id, first!))
        : new(CompilationDiagnostics.AlreadyProvided, element.Origin, CompilationMessages.PGDT3008(provider.Name, other ?? element.Id)));

    /// <summary>Whether a Package that the project does not deploy provides an element; then nothing can change it.</summary>
    private bool IsExternal(Element change, ElementBuilder element)
    {
        if (element.Provider is not { } provider || settings.Packages.IsMerged(provider))
        {
            return false;
        }

        diagnostics.Add(new(CompilationDiagnostics.ExternalChange, change.Origin, CompilationMessages.PGDT3010(element.Id, provider.Name)));
        return true;
    }

    private void ReportUnknown(Element element, ElementTarget target) => diagnostics.Add(FindBringer(target) is { } bringer
        ? new(CompilationDiagnostics.ComesWith, element.Origin, CompilationMessages.PGDT1044(target.FullName, bringer))
        : new(CompilationDiagnostics.UnknownTarget, element.Origin, CompilationMessages.PGDT2003(target.FullName)));

    /// <summary>The element that something without an id of its own comes with, such as the multirange of a range.</summary>
    private ElementId? FindBringer(ElementTarget target)
    {
        if (target.Parent is not null || target.Kind is not null)
        {
            return null;
        }

        var names = settings.Options.GetCandidates(target.Name).ToHashSet();
        return _slots.Values.OrderBy(slot => slot.Id).FirstOrDefault(slot => _kinds.Get(slot.Id.Kind).GetOtherNames(slot.Build())
            .Any(name => name.IsReference && name.Scope == target.NameScope && names.Contains(name.Name)))?.Id;
    }

    /// <summary>A top-level element. It is copied only if something changes it, so that the others are recognised as the same.</summary>
    private sealed class Slot(Element element)
    {
        private ElementBuilder? _builder;

        public ElementId Id => element.Id;

        public SourceLocation? Origin => element.Origin;

        public bool IsNameGenerated => element.IsNameGenerated;

        public ElementProvider? Provider => element.Provider;

        public bool IsChanged { get; set; }

        public ElementBuilder Builder => _builder ??= element.ToBuilder();

        public Element Build() => IsChanged ? Builder.Build() : element;

        /// <summary>Takes another version of the element, with the same id.</summary>
        public void Replace(Element other) => (element, _builder, IsChanged) = (other, null, false);
    }
}
