using System.ComponentModel;
using System.Globalization;

namespace PGDT.VisualStudio;

// The attributes of a page of options, with the texts of Texts.resx.
[AttributeUsage(AttributeTargets.Property)]
internal sealed class LocalizedCategoryAttribute(string name) : CategoryAttribute(name)
{
    protected override string GetLocalizedString(string value) => Texts.Get(value);
}

[AttributeUsage(AttributeTargets.Property)]
internal sealed class LocalizedDisplayNameAttribute(string name) : DisplayNameAttribute
{
    public override string DisplayName => Texts.Get(name);
}

[AttributeUsage(AttributeTargets.Property)]
internal sealed class LocalizedDescriptionAttribute(string name) : DescriptionAttribute
{
    public override string Description => Texts.Get(name);
}

/// <summary>Shows a value of an enumeration with the text that has its name, such as <c>ServerLogLevel_Everything</c>.</summary>
internal sealed class LocalizedEnumConverter(Type type) : EnumConverter(type)
{
    public override object? ConvertTo(ITypeDescriptorContext? context, CultureInfo? culture, object? value, Type destinationType) =>
        destinationType == typeof(string) && context is not null && value is not null ? TextOf(value) : base.ConvertTo(context, culture, value, destinationType);

    public override object? ConvertFrom(ITypeDescriptorContext? context, CultureInfo? culture, object value) =>
        value is string text && Enum.GetValues(EnumType).Cast<object>().FirstOrDefault(item => TextOf(item) == text) is { } found ? found : base.ConvertFrom(context, culture, value);

    private string TextOf(object value) => Texts.Get(EnumType.Name + "_" + value);
}
