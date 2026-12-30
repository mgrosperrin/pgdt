using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using PGDT.Core.Modeling;

namespace PGDT.Comparison.Normalization;

/// <summary>
/// Compares two texts that are values of the same type. A script says <c>'2020-1-1'</c>, and PostgreSQL shows
/// <c>'2020-01-01 00:00:00'</c>: it stores the value, and writes it in its own way.
/// </summary>
public static partial class ConstantComparer
{
    private static readonly ImmutableArray<(string Name, long Months, long Days, long Microseconds)> Units =
    [
        ("microsecond", 0, 0, 1), ("millisecond", 0, 0, 1000), ("second", 0, 0, 1_000_000), ("sec", 0, 0, 1_000_000),
        ("minute", 0, 0, 60_000_000), ("min", 0, 0, 60_000_000), ("hour", 0, 0, 3_600_000_000), ("day", 0, 1, 0), ("week", 0, 7, 0),
        ("month", 1, 0, 0), ("mon", 1, 0, 0), ("year", 12, 0, 0),
        ("us", 0, 0, 1), ("ms", 0, 0, 1000), ("s", 0, 0, 1_000_000), ("m", 0, 0, 60_000_000), ("h", 0, 0, 3_600_000_000), ("hr", 0, 0, 3_600_000_000),
        ("d", 0, 1, 0), ("w", 0, 7, 0), ("y", 12, 0, 0), ("yr", 12, 0, 0),
    ];

    /// <summary>Which of two values comes first, for the types whose order never depends on a setting.</summary>
    /// <returns>Less than zero, zero or more than zero, or <see langword="null"/> when only a database can tell.</returns>
    public static int? Order(string type, string left, string right)
    {
        return type switch
        {
            "smallint" or "integer" or "bigint" or "oid" or "numeric" => Compare(Exact(left), Exact(right)),
            "date" => Compare(Timestamp(left)?.Local.Date, Timestamp(right)?.Local.Date),
            "timestamp without time zone" => Compare(Timestamp(left)?.Local, Timestamp(right)?.Local),
            "timestamp with time zone" => (Timestamp(left), Timestamp(right)) is ({ Offset: { } first } one, { Offset: { } second } two) ? (one.Local - first).CompareTo(two.Local - second) : null,
            _ => AreEqual(type, left, right) == true ? 0 : null,
        };

        static int? Compare<T>(T? first, T? second)
            where T : struct, IComparable<T> => first is { } one && second is { } two ? one.CompareTo(two) : null;
    }

    /// <summary>Whether both texts are the same value, or <see langword="null"/> when only a database can tell.</summary>
    /// <param name="type">The type, as PostgreSQL writes it.</param>
    /// <param name="left">A text.</param>
    /// <param name="right">Another one.</param>
    public static bool? AreEqual(string type, string left, string right)
    {
        if (left == right)
        {
            return true;
        }

        if (type.EndsWith("[]", StringComparison.Ordinal))
        {
            return ItemsOf(left) is { } first && ItemsOf(right) is { } second ? AreEqual(type[..^2], first, second) : null;
        }

        var start = type.IndexOf('(', StringComparison.Ordinal);
        var name = start < 0 ? type : type.Remove(start, type.IndexOf(')', start) - start + 1);
        switch (name)
        {
            case "text" or "json":
                return false;
            case "character varying":
                return Cut(left) == Cut(right);
            case "bit" or "bit varying":
                return Bits().IsMatch(left) && Bits().IsMatch(right) ? Cut(left) == Cut(right) : null;
            case "jsonb":
                return SqlTree.Canonical(left) == SqlTree.Canonical(right) ? true : AreSameJson(left, right);

            // These two only keep the first bytes.
            case "name":
                return NameOf(left) == NameOf(right);
            case "\"char\"":
                return left.Concat(right).All(char.IsAscii) && !left.StartsWith('\\') && !right.StartsWith('\\') ? left.AsSpan(0, Math.Min(left.Length, 1)).SequenceEqual(right.AsSpan(0, Math.Min(right.Length, 1))) : null;
            // Both are already written in the same way, and nothing changes a path without any filter.
            case "jsonpath":
                return SimplePath().IsMatch(left) && SimplePath().IsMatch(right) ? false : null;
            case "regtype":
                return TypeNameNormalizer.Normalize(left) == TypeNameNormalizer.Normalize(right);
            case "regclass":
                return AreSameRelation(left, right);
            case "character":
                return left.TrimEnd(' ') == right.TrimEnd(' ');

            // Without a length, the spaces stay.
            case "bpchar":
                return left.TrimEnd(' ') == right.TrimEnd(' ') ? null : false;
            case "timestamp with time zone":
                return Both(Timestamp(left), Timestamp(right), AreSameMoment);
            case "real":
                return Both(Number(left), Number(right), (first, second) => (float)first == (float)second);
        }

        // A length can round the value.
        return start >= 0 ? null : name switch
        {
            "smallint" or "integer" or "bigint" or "oid" or "numeric" => Both(Exact(left), Exact(right)),
            "double precision" => Both(Number(left), Number(right)),
            "boolean" => Both(Truth(left), Truth(right)),
            "uuid" => Guid.TryParse(left, out var first) && Guid.TryParse(right, out var second) ? first == second : null,
            "bytea" => left.StartsWith("\\x", StringComparison.Ordinal) && right.StartsWith("\\x", StringComparison.Ordinal) ? left.Equals(right, StringComparison.OrdinalIgnoreCase) : null,
            "date" => Both(Timestamp(left)?.Local.Date, Timestamp(right)?.Local.Date),
            "timestamp without time zone" => Both(Timestamp(left)?.Local, Timestamp(right)?.Local),
            "time without time zone" => Both(Time(left), Time(right)),
            "interval" => Both(Interval(left), Interval(right)),
            "money" => Both(Money(left), Money(right)),

            // An enumeration, or a type of an extension that keeps words as they are.
            _ => !SqlTree.IsTypeName(name) && Word().IsMatch(left) && Word().IsMatch(right) ? false : null,
        };

        // A cast to a length cuts the rest.
        string Cut(string text) => start >= 0 && int.TryParse(type.AsSpan(start + 1, type.IndexOf(')', start) - start - 1), CultureInfo.InvariantCulture, out var length)
            ? string.Concat(text.EnumerateRunes().Take(length)) : text;
    }

    /// <summary>PostgreSQL cuts a name that is too long, but not in the middle of a character.</summary>
    private static string NameOf(string text)
    {
        var bytes = 0;
        return string.Concat(text.EnumerateRunes().TakeWhile(rune => (bytes += rune.Utf8SequenceLength) <= SqlIdentifier.MaximumBytes));
    }

    /// <summary>PostgreSQL keeps the zeros of 1.0, where 1.0 and 1 are the same number.</summary>
    private static bool? AreSameJson(string left, string right)
    {
        try
        {
            using var first = JsonDocument.Parse(left, new() { AllowDuplicateProperties = false });
            using var second = JsonDocument.Parse(right, new() { AllowDuplicateProperties = false });
            return JsonElement.DeepEquals(first.RootElement, second.RootElement) ? null : false;
        }
        // The type json takes "\ud800", which is half of a character and which .NET does not read.
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>Without a schema, the name depends on the search path.</summary>
    private static bool? AreSameRelation(string left, string right) =>
        QualifiedName.TryParse(left, out var first) && QualifiedName.TryParse(right, out var second) && !char.IsAsciiDigit(left[0]) && !char.IsAsciiDigit(right[0])
            && (first.Name != second.Name || first.Parts.Length == second.Parts.Length) ? first.Equals(second) : null;

    private static bool? AreEqual(string type, ImmutableArray<string?> left, ImmutableArray<string?> right)
    {
        bool? result = left.Length == right.Length;
        foreach (var (first, second) in left.Zip(right))
        {
            var isEqual = first is null || second is null ? first == second : AreEqual(type, first, second);
            result = result == false || isEqual == false ? false : isEqual is null ? null : result;
        }

        return result;
    }

    /// <summary>The items of an array that has one dimension. <see langword="null"/> is NULL.</summary>
    private static ImmutableArray<string?>? ItemsOf(string array)
    {
        var text = array.Trim();
        if (text is not ['{', .. var items, '}'])
        {
            return null;
        }

        var result = ImmutableArray.CreateBuilder<string?>();
        var item = new StringBuilder();
        var (isQuoted, isInside) = (false, false);
        for (var index = 0; index < items.Length; index++)
        {
            switch (items[index])
            {
                case '\\' when index + 1 < items.Length:
                    item.Append(items[++index]);
                    isQuoted = true;
                    break;
                case '"':
                    (isQuoted, isInside) = (true, !isInside);
                    break;
                case ',' when !isInside:
                    Add();
                    break;

                // Several dimensions.
                case '{' or '}' when !isInside:
                    return null;

                // Outside quotes, the spaces around an item do not count.
                case var space when !isInside && char.IsWhiteSpace(space) && (item.Length == 0 || isQuoted || items.AsSpan(index).TrimStart() is [] or [',', ..]):
                    break;
                case var other:
                    item.Append(other);
                    break;
            }
        }

        if (result.Count > 0 || item.Length > 0 || isQuoted)
        {
            Add();
        }

        return isInside ? null : result.ToImmutable();

        void Add()
        {
            result.Add(!isQuoted && item.ToString().Equals("null", StringComparison.OrdinalIgnoreCase) ? null : item.ToString());
            item.Clear();
            isQuoted = false;
        }
    }

    private static bool? Both<T>(T? left, T? right, Func<T, T, bool>? areEqual = null)
        where T : struct => left is { } first && right is { } second ? areEqual?.Invoke(first, second) ?? first.Equals(second) : null;

    private static decimal? Exact(string text) => decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    private static double? Number(string text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : null;

    /// <summary>What a text means for a boolean.</summary>
    public static bool? Truth(string text) => text.Trim().ToUpperInvariant() switch
    {
        "T" or "TRUE" or "Y" or "YES" or "ON" or "1" => true,
        "F" or "FALSE" or "N" or "NO" or "OFF" or "0" => false,
        _ => null,
    };

    /// <summary>
    /// Without a time zone, a value is in the one of the session, which is also the one that the database writes it in when
    /// PGDT reads it: PGDT never changes it.
    /// </summary>
    private static bool AreSameMoment((DateTime Local, TimeSpan? Offset) left, (DateTime Local, TimeSpan? Offset) right) =>
        left.Offset is { } first && right.Offset is { } second ? left.Local - first == right.Local - second : left.Local == right.Local;

    /// <summary>A date, with or without a time, that starts with the year: the order of the others depends on the session.</summary>
    private static (DateTime Local, TimeSpan? Offset)? Timestamp(string text)
    {
        if (TimestampPattern().Match(text.Trim()) is not { Success: true } match
            || !DateTime.TryParseExact(
                $"{match.Groups["year"].Value}-{match.Groups["month"].Value}-{match.Groups["day"].Value}", "yyyy-M-d", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            return null;
        }

        var time = TimeSpan.Zero;
        if (match.Groups["time"].Success)
        {
            if (Time(match.Groups["time"].Value) is not { } found)
            {
                return null;
            }

            time = found;
        }

        TimeSpan? offset = null;
        if (match.Groups["zone"] is { Success: true, Value: var zone })
        {
            var digits = zone[1..].Replace(":", "", StringComparison.Ordinal);
            offset = zone is "Z" or "z" ? TimeSpan.Zero
                : (zone[0] == '-' ? -1 : 1) * new TimeSpan(int.Parse(digits[..Math.Min(2, digits.Length)], CultureInfo.InvariantCulture), digits.Length > 2 ? int.Parse(digits[2..], CultureInfo.InvariantCulture) : 0, 0);
        }

        return (date + time, offset);
    }

    private static TimeSpan? Time(string text) =>
        TimeSpan.TryParseExact(text.Trim(), [@"h\:mm", @"h\:mm\:ss", @"h\:mm\:ss\.FFFFFF"], CultureInfo.InvariantCulture, out var time) ? time : null;

    private static decimal? Money(string text) =>
        MoneyPattern().IsMatch(text) ? decimal.Parse(text.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), NumberStyles.Number, CultureInfo.InvariantCulture) : null;

    /// <summary>Months, days and microseconds, which PostgreSQL keeps apart, for the usual ways to write them.</summary>
    private static (long Months, long Days, long Microseconds)? Interval(string text)
    {
        var (months, days, microseconds) = (0L, 0L, 0L);
        if (IntervalPattern().Match(text.Trim()) is not { Success: true } match)
        {
            return null;
        }

        foreach (var (number, unit) in match.Groups["number"].Captures.Zip(match.Groups["unit"].Captures))
        {
            var name = unit.Value.ToLowerInvariant();
            var found = Units.FirstOrDefault(item => item.Name == name || item.Name + "s" == name);
            if (found.Name is null || !long.TryParse(number.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var count) || Math.Abs(count) > 1_000_000)
            {
                return null;
            }

            (months, days, microseconds) = (months + (count * found.Months), days + (count * found.Days), microseconds + (count * found.Microseconds));
        }

        if (match.Groups["hours"].Success)
        {
            var time = (long.Parse(match.Groups["hours"].Value, CultureInfo.InvariantCulture) * 3600) + (long.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture) * 60);
            var seconds = match.Groups["seconds"].Success ? decimal.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture) : 0;
            microseconds += (match.Groups["sign"].Value == "-" ? -1 : 1) * ((time * 1_000_000) + (long)(seconds * 1_000_000));
        }

        return (months, days, microseconds);
    }

    [GeneratedRegex("""^\$(\."[^"]*"|\.[A-Za-z_][A-Za-z0-9_]*|\[[0-9]+\]|\[\*\]|\.\*)*$""", RegexOptions.CultureInvariant)]
    private static partial Regex SimplePath();

    [GeneratedRegex(@"^(?<year>\d{4})-(?<month>\d{1,2})-(?<day>\d{1,2})(?:[ T]+(?<time>\d{1,2}:\d{2}(?::\d{2}(?:\.\d{1,6})?)?))?\s*(?<zone>[Zz]|[+-]\d{1,2}(?::?\d{2})?)?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex TimestampPattern();

    [GeneratedRegex(@"^(?:(?<number>[+-]?\d+)\s*(?<unit>[A-Za-z]+)\s*)*(?:(?<sign>[+-]?)(?<hours>\d{1,6}):(?<minutes>\d{2})(?::(?<seconds>\d{2}(?:\.\d{1,6})?))?)?$", RegexOptions.ExplicitCapture | RegexOptions.CultureInvariant, 1000)]
    private static partial Regex IntervalPattern();

    [GeneratedRegex(@"^-?\$?[0-9][0-9,]*(?:\.[0-9]{1,2})?$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex MoneyPattern();

    [GeneratedRegex("^[01]*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Bits();

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_ -]*$", RegexOptions.CultureInvariant, 1000)]
    private static partial Regex Word();
}
