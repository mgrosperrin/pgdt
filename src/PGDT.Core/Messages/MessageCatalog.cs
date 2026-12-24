using System.Collections;
using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text;

namespace PGDT.Core.Messages;

/// <summary>
/// Reads the <c>*Messages.resx</c> catalogs embedded in assemblies. A translation is a satellite assembly that .NET
/// builds from <c>*Messages.fr.resx</c>: nothing here changes when one is added.
/// </summary>
public sealed class MessageCatalog : IMessageCatalog
{
    private const string ResourceSuffix = "Messages.resources";

    private readonly Dictionary<string, ResourceManager> _catalogs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, MessageTemplate> _templates = new(StringComparer.Ordinal);

    /// <summary>Reads the catalogs of some assemblies.</summary>
    /// <exception cref="InvalidOperationException">Two catalogs have the same message id.</exception>
    public MessageCatalog(IEnumerable<Assembly> assemblies)
    {
        ArgumentNullException.ThrowIfNull(assemblies);
        foreach (var assembly in assemblies)
        {
            foreach (var resource in assembly.GetManifestResourceNames().Where(name => name.EndsWith(ResourceSuffix, StringComparison.Ordinal)))
            {
                var manager = new ResourceManager(resource[..^".resources".Length], assembly);
                foreach (DictionaryEntry entry in manager.GetResourceSet(CultureInfo.InvariantCulture, createIfNotExists: true, tryParents: false)!)
                {
                    if (!_catalogs.TryAdd((string)entry.Key, manager))
                    {
                        throw new InvalidOperationException($"Two catalogs have the message {entry.Key}.");
                    }
                }
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyCollection<string> Ids => _catalogs.Keys;

    /// <inheritdoc />
    public string Render(Message message, CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(culture);
        if (!_catalogs.TryGetValue(message.Id, out var catalog))
        {
            // Tests make sure this does not happen. If it does, a raw id is more useful than a crash.
            return message.ToString();
        }

        var isPseudo = PseudoLocale.Is(culture);
        var text = catalog.GetString(message.Id, isPseudo ? CultureInfo.InvariantCulture : culture)!;
        var rendered = new StringBuilder(isPseudo ? "[" : "");
        foreach (var part in _templates.GetOrAdd(text, MessageTemplate.Parse).Parts)
        {
            rendered.Append(part.IsPlaceholder
                ? RenderArgument(message, part.Text, culture)
                : isPseudo ? PseudoLocale.Transform(part.Text) : part.Text);
        }

        return rendered.Append(isPseudo ? "]" : "").ToString();
    }

    private string RenderArgument(Message message, string name, CultureInfo culture)
    {
        foreach (var argument in message.Arguments)
        {
            if (argument.Name == name)
            {
                return argument.Value.Message is { } nested ? Render(nested, culture) : argument.Value.ToString();
            }
        }

        return $"{{{name}}}";
    }
}
