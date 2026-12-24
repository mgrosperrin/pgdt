using PGDT.Core.Kinds;

namespace PGDT.Elements;

/// <summary>Every kind of object that PGDT knows.</summary>
public static class ElementKinds
{
    /// <summary>The kinds and facets of this assembly.</summary>
    public static ElementKindRegistry All { get; } = new([typeof(ElementKinds).Assembly]);
}
