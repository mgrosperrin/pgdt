using System.Windows.Markup;

namespace PGDT.VisualStudio.Windows;

/// <summary>A text of Texts.resx in XAML: <c>{ui:Text Compare}</c>.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TextExtension(string name) : MarkupExtension
{
    /// <inheritdoc />
    public override object ProvideValue(IServiceProvider serviceProvider) => Texts.Get(name);
}
