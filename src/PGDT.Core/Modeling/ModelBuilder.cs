namespace PGDT.Core.Modeling;

/// <summary>Builds a <see cref="Model"/>. Not thread-safe.</summary>
public sealed class ModelBuilder
{
    private readonly Dictionary<ElementId, ElementBuilder> _elements = [];
    private readonly List<Dependency> _dependencies = [];

    /// <summary>Starts an empty Model.</summary>
    public ModelBuilder()
    {
    }

    internal ModelBuilder(Model model)
    {
        foreach (var element in model.Elements)
        {
            _elements.Add(element.Id, element.ToBuilder());
        }

        _dependencies.AddRange(model.Dependencies.Dependencies);
    }

    /// <summary>The top-level element with an id, created when it does not exist.</summary>
    public ElementBuilder Element(ElementId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (!_elements.TryGetValue(id, out var element))
        {
            _elements.Add(id, element = new(id));
        }

        return element;
    }

    /// <summary>Whether a top-level element with this id exists.</summary>
    public bool Contains(ElementId id) => _elements.ContainsKey(id);

    /// <summary>Adds a top-level element, unless one with the same id exists.</summary>
    /// <returns>Whether it was added.</returns>
    public bool TryAdd(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return _elements.TryAdd(element.Id, element.ToBuilder());
    }

    /// <summary>Removes a top-level element. Dependencies on it stay.</summary>
    public bool Remove(ElementId id) => _elements.Remove(id);

    /// <summary>Adds a dependency.</summary>
    public ModelBuilder Add(Dependency dependency)
    {
        ArgumentNullException.ThrowIfNull(dependency);
        _dependencies.Add(dependency);
        return this;
    }

    /// <summary>Creates the Model.</summary>
    /// <exception cref="InvalidOperationException">Two elements have the same id at different places.</exception>
    public Model Build() => new(_elements.Values.Select(element => element.Build()), _dependencies);
}
