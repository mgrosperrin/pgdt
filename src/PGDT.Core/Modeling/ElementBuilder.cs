namespace PGDT.Core.Modeling;

/// <summary>Builds an <see cref="Element"/>. Not thread-safe.</summary>
public sealed class ElementBuilder
{
    private readonly SortedDictionary<ElementId, ElementBuilder> _children = [];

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

    /// <summary>The text of <c>COMMENT ON</c>.</summary>
    public string? Comment { get; set; }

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
    /// the comment. Those of a child start with its id.
    /// </returns>
    public IReadOnlyList<string> Merge(Element other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (!other.Id.Equals(Id))
        {
            throw new ArgumentException($"Cannot merge {other.Id} into {Id}.", nameof(other));
        }

        var conflicts = new List<string>();
        foreach (var (name, value) in other.Values)
        {
            if (!Values.TryAdd(name, value) && !Values[name].Equals(value))
            {
                conflicts.Add(name);
            }
        }

        if (other.Comment is not null && Comment is not null && Comment != other.Comment)
        {
            conflicts.Add("comment");
        }

        Comment ??= other.Comment;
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

    internal void SetValue(string name, PropertyValue? value)
    {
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
