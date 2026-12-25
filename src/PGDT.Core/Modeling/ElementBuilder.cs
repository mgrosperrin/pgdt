namespace PGDT.Core.Modeling;

/// <summary>Builds an <see cref="Element"/>. Not thread-safe.</summary>
public sealed class ElementBuilder
{
    private const string CommentName = "comment";

    private readonly SortedDictionary<ElementId, ElementBuilder> _children = [];

    // What the elements merged into this one gave a value to, default values included.
    private readonly HashSet<string> _merged = new(StringComparer.Ordinal);

    /// <summary>Starts an empty element.</summary>
    public ElementBuilder(ElementId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        Id = id;
    }

    internal ElementBuilder(Element element)
        : this(element.Id)
    {
        Comment = element.Comment;
        Origin = element.Origin;
        IsNameGenerated = element.IsNameGenerated;
        ImpliedBy = element.ImpliedBy;
        Provider = element.Provider;
        SetNames.Clear();
        SetNames.UnionWith(element.SetNames);
        foreach (var (name, value) in element.Values)
        {
            Values.Add(name, value);
        }

        foreach (var child in element.Children)
        {
            _children.Add(child.Id, new(child));
        }
    }

    /// <summary>What identifies the element.</summary>
    public ElementId Id { get; }

    /// <summary>The text of <c>COMMENT ON</c>. An empty one is none, as in PostgreSQL.</summary>
    public string? Comment
    {
        get;
        set
        {
            field = value is "" ? null : value;
            SetNames.Add(CommentName);
        }
    }

    /// <summary>Where the element is defined.</summary>
    public SourceLocation? Origin { get; set; }

    /// <summary>
    /// Whether the script does not name the element. Its kind then chooses a name (<c>INameGenerator</c>), once the
    /// names that the scripts give are known.
    /// </summary>
    public bool IsNameGenerated { get; set; }

    /// <summary>The element whose creation also creates this one.</summary>
    public ElementId? ImpliedBy { get; set; }

    /// <summary>What provides the element when the project does not define it.</summary>
    public ElementProvider? Provider { get; set; }

    /// <summary>The parts of the element, sorted by id.</summary>
    public IReadOnlyCollection<ElementBuilder> Children => _children.Values;

    internal SortedDictionary<string, PropertyValue> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// What was given a value, even the default one: a statement that says "no comment" is not one that says nothing.
    /// </summary>
    internal HashSet<string> SetNames { get; } = new(StringComparer.Ordinal);

    /// <summary>Sets a property; its default value removes it.</summary>
    public ElementBuilder Set<T>(ElementProperty<T> property, T value)
    {
        ArgumentNullException.ThrowIfNull(property);
        SetValue(property.Name, property.ToValue(value));
        return this;
    }

    /// <summary>The value of a property.</summary>
    public T Get<T>(ElementProperty<T> property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.FromValue(Values.GetValueOrDefault(property.Name));
    }

    /// <summary>The child with an id, created when it does not exist.</summary>
    public ElementBuilder Child(ElementId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_children.TryGetValue(id, out var child))
        {
            _children.Add(id, child = new(id));
        }

        return child;
    }

    /// <summary>Adds a child.</summary>
    /// <exception cref="ArgumentException">A child with the same id exists.</exception>
    public ElementBuilder AddChild(ElementBuilder child)
    {
        ArgumentNullException.ThrowIfNull(child);
        _children.Add(child.Id, child);
        return this;
    }

    /// <summary>Whether a child with this id exists.</summary>
    public bool HasChild(ElementId id) => _children.ContainsKey(id);

    /// <summary>Removes a child.</summary>
    /// <returns>Whether it existed.</returns>
    public bool RemoveChild(ElementId id) => _children.Remove(id);

    /// <summary>
    /// The same content under another id. The ids of the parts follow; references elsewhere do not, so give ids before
    /// anything refers to them.
    /// </summary>
    public ElementBuilder WithId(ElementId id)
    {
        var result = new ElementBuilder(id)
        {
            Comment = Comment,
            Origin = Origin,
            IsNameGenerated = IsNameGenerated,
            ImpliedBy = ImpliedBy,
            Provider = Provider,
        };
        result.SetNames.Clear();
        result.SetNames.UnionWith(SetNames);
        result._merged.UnionWith(_merged);
        foreach (var (name, value) in Values)
        {
            result.Values.Add(name, value);
        }

        foreach (var child in Children)
        {
            var childId = child.Id.Rebase(Id, id);
            result._children.Add(childId, child.WithId(childId));
        }

        return result;
    }

    /// <summary>
    /// Adds what another description of the same element says: properties, children and comment. This is how
    /// <c>COMMENT ON</c> or <c>ALTER ... OWNER TO</c> completes a <c>CREATE</c>, in any order.
    /// </summary>
    /// <returns>
    /// The names of the properties that both set to different values, which keep their first value; <c>comment</c> for
    /// the comment. Those of a child start with its id. A default value counts when a merged element set it, but not in
    /// the element that is completed: its statement can leave it out. Maps are put together: only an entry can be in
    /// conflict.
    /// </returns>
    public IReadOnlyList<string> Merge(Element other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!other.Id.Equals(Id))
        {
            throw new ArgumentException($"Cannot merge {other.Id} into {Id}.", nameof(other));
        }

        var conflicts = new List<string>();
        foreach (var name in other.SetNames.Order(StringComparer.Ordinal))
        {
            var isKnown = !_merged.Add(name);
            if (name == CommentName)
            {
                if ((isKnown || Comment is not null) && Comment != other.Comment)
                {
                    conflicts.Add(name);
                }
                else
                {
                    Comment = other.Comment;
                }

                continue;
            }

            var value = other.Values.GetValueOrDefault(name);
            var current = Values.GetValueOrDefault(name);
            if (current is PropertyValue.Map known && value is PropertyValue.Map added)
            {
                // Several GRANT are about one object: each one says a part.
                if (added.Entries.Any(entry => known.Entries.TryGetValue(entry.Key, out var other) && !other.Equals(entry.Value)))
                {
                    conflicts.Add(name);
                }

                SetValue(name, new PropertyValue.Map(added.Entries.SetItems(known.Entries)));
            }
            else if ((isKnown || current is not null) && !Equals(current, value))
            {
                conflicts.Add(name);
            }
            else
            {
                SetValue(name, value);
            }
        }

        Origin ??= other.Origin;
        ImpliedBy ??= other.ImpliedBy;
        Provider ??= other.Provider;
        foreach (var child in other.Children)
        {
            conflicts.AddRange(Child(child.Id).Merge(child).Select(conflict => $"{child.Id} {conflict}"));
        }

        return conflicts;
    }

    /// <summary>Creates the element.</summary>
    public Element Build() => new(this);

    /// <summary>Forgets the value of a property, for the element and all that is in it.</summary>
    public ElementBuilder RemoveEverywhere(ElementProperty property)
    {
        ArgumentNullException.ThrowIfNull(property);
        Values.Remove(property.Name);
        foreach (var child in Children)
        {
            child.RemoveEverywhere(property);
        }

        return this;
    }

    /// <summary>Takes the value that a property has in another element, or has no value either.</summary>
    public ElementBuilder CopyFrom(Element other, ElementProperty property)
    {
        ArgumentNullException.ThrowIfNull(other);
        ArgumentNullException.ThrowIfNull(property);
        if (ReferenceEquals(property, ElementProperty.Comment))
        {
            Comment = other.Comment;
        }
        else if (other.Values.TryGetValue(property.Name, out var value))
        {
            SetValue(property.Name, value);
        }
        else
        {
            Values.Remove(property.Name);
        }

        return this;
    }

    internal void SetValue(string name, PropertyValue? value)
    {
        SetNames.Add(name);
        if (value is null)
        {
            Values.Remove(name);
        }
        else
        {
            Values[name] = value;
        }
    }
}
