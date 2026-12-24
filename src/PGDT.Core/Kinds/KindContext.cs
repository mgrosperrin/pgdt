using System.Collections.Immutable;

namespace PGDT.Core.Kinds;

/// <summary>
/// What a phase gives to all kinds beyond this assembly, by type: the catalog of PostgreSQL objects, for example. It
/// lets a later step give more without changing the contract. Immutable.
/// </summary>
public sealed class KindServices
{
    private readonly ImmutableDictionary<Type, object> _services;

    private KindServices(ImmutableDictionary<Type, object> services) => _services = services;

    /// <summary>No service.</summary>
    public static KindServices None { get; } = new(ImmutableDictionary<Type, object>.Empty);

    /// <summary>The same services and one more, which must be safe to call from several threads.</summary>
    public KindServices With<T>(T service)
        where T : class => new(_services.SetItem(typeof(T), service));

    /// <summary>The service of a type, or <see langword="null"/> when the phase does not give it.</summary>
    public T? Find<T>()
        where T : class => (T?)_services.GetValueOrDefault(typeof(T));

    /// <summary>The service of a type.</summary>
    /// <exception cref="InvalidOperationException">The phase does not give it.</exception>
    public T Get<T>()
        where T : class => Find<T>()
        ?? throw new InvalidOperationException($"This phase has no {typeof(T).Name}.");
}

/// <summary>What the contexts of all phases have.</summary>
public abstract class KindContext
{
    private protected KindContext(KindServices? services) => Services = services ?? KindServices.None;

    /// <summary>What the phase gives beyond the members of its context.</summary>
    public KindServices Services { get; }
}
