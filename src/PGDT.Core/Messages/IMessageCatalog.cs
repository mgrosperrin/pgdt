using System.Globalization;

namespace PGDT.Core.Messages;

/// <summary>Gives messages their wording.</summary>
public interface IMessageCatalog
{
    /// <summary>The ids of all messages.</summary>
    IReadOnlyCollection<string> Ids { get; }

    /// <summary>
    /// The wording of a message in a culture, or in English when the catalog has no translation. The culture is
    /// always the one the entry point was asked for, never the one of the machine.
    /// </summary>
    string Render(Message message, CultureInfo culture);
}
