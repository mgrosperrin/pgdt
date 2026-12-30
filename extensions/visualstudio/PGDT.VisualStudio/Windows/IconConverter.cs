using System.Globalization;
using System.Windows.Data;
using Microsoft.VisualStudio.Imaging;

namespace PGDT.VisualStudio.Windows;

/// <summary>The icon of Visual Studio for the id of a kind of element, or of an action. The text next to it says the same.</summary>
public sealed class IconConverter : IValueConverter
{
    /// <inheritdoc />
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
    {
        "create" => KnownMonikers.Add,
        "alter" => KnownMonikers.Edit,
        "rename" => KnownMonikers.Rename,
        "drop" => KnownMonikers.Cancel,
        "schema" => KnownMonikers.DatabaseSchema,
        "table" => KnownMonikers.Table,
        "view" or "materialized-view" => KnownMonikers.View,
        "index" => KnownMonikers.TableGroup,
        "sequence" => KnownMonikers.OrderedList,
        "function" or "procedure" or "aggregate" => KnownMonikers.DatabaseStoredProcedures,
        "trigger" or "event-trigger" => KnownMonikers.Trigger,
        "policy" => KnownMonikers.Lock,
        "enum" => KnownMonikers.Enumeration,
        "domain" or "composite-type" or "range-type" => KnownMonikers.DomainType,
        _ => KnownMonikers.Database,
    };

    /// <inheritdoc />
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
