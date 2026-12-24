using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Comparison;

/// <summary>
/// The stable id of a Difference: a hash of the element and of the change. A choice that someone saved, such as an
/// exclusion, stops being valid when the change is not the one that they saw.
/// </summary>
internal sealed class DifferenceId(ElementKindRegistry kinds, PropertyNormalizers normalizers)
{
    private readonly StringBuilder _text = new();

    public string Of(Difference difference)
    {
        _text.Clear();
        Write(difference);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_text.ToString())).AsSpan(0, 8));
    }

    private void Write(Difference difference)
    {
        Write(difference.Kind.ToString());
        Write(difference.Id.ToString());
        Write(difference.RenamedFrom?.ToString());
        if (difference.Kind == DifferenceKind.Alter)
        {
            foreach (var property in difference.Properties)
            {
                Write(property.Property.Name);
                Write(property.Property, property.Target);
                Write(property.Property, property.Source);
            }

            foreach (var child in difference.Children)
            {
                Write(child);
            }
        }
        else
        {
            WriteContent((difference.Source ?? difference.Target)!);
        }

        Write("end");
    }

    private void WriteContent(Element element)
    {
        Write(element.Id.ToString());
        Write(element.Comment);
        foreach (var property in kinds.PartsOf(element.Id.Kind).SelectMany(part => part.Properties)
            .Where(property => property.Comparison != PropertyComparison.NotCompared && element.Values.ContainsKey(property.Name)).OrderBy(property => property.Name, StringComparer.Ordinal))
        {
            Write(property.Name);
            Write(property, element.Values[property.Name]);
        }

        foreach (var child in element.Children)
        {
            WriteContent(child);
        }

        Write("end");
    }

    private void Write(ElementProperty property, PropertyValue? value) => Write(value is null ? null : normalizers.Normalize(property, value));

    /// <summary>With its length, so that two lists of texts never give the same result.</summary>
    private void Write(string? text) => _text.Append(CultureInfo.InvariantCulture, $"{text?.Length ?? -1}:{text};");
}
