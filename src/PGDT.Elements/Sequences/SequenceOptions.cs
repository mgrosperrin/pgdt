using System.Collections.Immutable;
using System.Globalization;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Sequences;

/// <summary>
/// How a sequence counts: what <c>CREATE SEQUENCE</c> and an identity column have in common. Every value is the one that
/// PostgreSQL uses, whether the script says it or not.
/// </summary>
/// <param name="Type"><c>smallint</c>, <c>integer</c> or <c>bigint</c>.</param>
/// <param name="Increment">The step; negative to count down.</param>
/// <param name="Minimum">The lowest value.</param>
/// <param name="Maximum">The highest value.</param>
/// <param name="Start">The first value.</param>
/// <param name="Cache">How many values a session takes at once.</param>
/// <param name="IsCycle">Whether it starts again after the last value.</param>
internal sealed record SequenceOptions(string Type, long Increment, long Minimum, long Maximum, long Start, long Cache, bool IsCycle)
{
    /// <summary>The type of a sequence that does not say one.</summary>
    public const string DefaultType = "bigint";

    /// <summary>PGDT1020: a value that PostgreSQL refuses.</summary>
    public static readonly DiagnosticDescriptor InvalidValue = new("PGDT1020", DiagnosticSeverity.Error);

    /// <summary>The options of a sequence that says nothing but its type and its direction.</summary>
    public static SequenceOptions Default(string type, long increment = 1)
    {
        var (lowest, highest) = Range(type);
        var (minimum, maximum) = increment > 0 ? (1, highest) : (lowest, -1L);
        return new(type, increment, minimum, maximum, increment > 0 ? minimum : maximum, 1, IsCycle: false);
    }

    /// <summary>Reads the options of a statement, and reports those that PostgreSQL refuses.</summary>
    /// <param name="options">The options, by the name that the parser gives them.</param>
    /// <param name="type">The type, for an identity column; otherwise the option <c>AS</c> says it.</param>
    /// <param name="statement">What to blame.</param>
    /// <param name="context">Where to report.</param>
    public static SequenceOptions Read(ImmutableDictionary<string, DefElem> options, string? type, ParsedStatement statement, BindingContext context)
    {
        type ??= options.TryGetValue("as", out var written) ? TypeOf(written.Arg.TypeName) : DefaultType;
        if (type is null)
        {
            Report("as", SequenceMessages.SequenceInvalidType());
            return Default(DefaultType);
        }

        var increment = Number("increment") ?? 1;
        if (increment == 0)
        {
            Report("increment", SequenceMessages.SequenceInvalidIncrement());
            increment = 1;
        }

        var defaults = Default(type, increment);
        var (lowest, highest) = Range(type);
        var minimum = Number("minvalue") ?? defaults.Minimum;
        var maximum = Number("maxvalue") ?? defaults.Maximum;
        var start = Number("start") ?? (increment > 0 ? minimum : maximum);
        var cache = Number("cache") ?? 1;
        if (minimum < lowest || minimum > highest)
        {
            Report("minvalue", SequenceMessages.SequenceInvalidRange(minimum, type));
        }
        else if (maximum < lowest || maximum > highest)
        {
            Report("maxvalue", SequenceMessages.SequenceInvalidRange(maximum, type));
        }
        else if (minimum >= maximum)
        {
            Report(options.ContainsKey("minvalue") ? "minvalue" : "maxvalue", SequenceMessages.SequenceInvalidBounds(minimum, maximum));
        }
        else if (start < minimum || start > maximum)
        {
            Report("start", SequenceMessages.SequenceInvalidStart(start, minimum, maximum));
        }
        else if (cache <= 0)
        {
            Report("cache", SequenceMessages.SequenceInvalidCache());
        }

        return new(type, increment, minimum, maximum, start, cache, options.TryGetValue("cycle", out var cycle) && cycle.Arg?.Boolean?.Boolval == true);

        // NO MINVALUE has no argument. A number that is too big for an int is a text.
        long? Number(string name)
        {
            if (!options.TryGetValue(name, out var option) || option.Arg is null)
            {
                return null;
            }

            if (option.Arg.Integer is { } small)
            {
                return small.Ival;
            }

            if (long.TryParse(option.Arg.Float?.Fval, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var value))
            {
                return value;
            }

            Report(name, SequenceMessages.SequenceInvalidNumber());
            return null;
        }

        void Report(string name, Core.Messages.Message reason)
        {
            var span = options.TryGetValue(name, out var option) ? statement.GetTokenSpan(option.Location) : null;
            context.Diagnostics.Add(new(InvalidValue, context.Locate(span ?? statement.Span), SequenceMessages.PGDT1020(reason)));
        }
    }

    /// <summary>The options that are not those of a sequence that says nothing, as they are written.</summary>
    /// <param name="hasType">Whether to say the type: an identity column has the one of the column.</param>
    public IEnumerable<string> ToSql(bool hasType)
    {
        var defaults = Default(Type, Increment);
        if (hasType && Type != DefaultType)
        {
            yield return $"AS {Type}";
        }

        if (Increment != 1)
        {
            yield return Write("INCREMENT BY", Increment);
        }

        if (Minimum != defaults.Minimum)
        {
            yield return Write("MINVALUE", Minimum);
        }

        if (Maximum != defaults.Maximum)
        {
            yield return Write("MAXVALUE", Maximum);
        }

        if (Start != (Increment > 0 ? Minimum : Maximum))
        {
            yield return Write("START WITH", Start);
        }

        if (Cache != 1)
        {
            yield return Write("CACHE", Cache);
        }

        if (IsCycle)
        {
            yield return "CYCLE";
        }
    }

    /// <summary>
    /// Every option, to change a sequence that exists: PostgreSQL keeps what the statement does not say.
    /// </summary>
    public string ToFullSql(string prefix = "") => string.Join(' ', ((string[])
    [
        Write("INCREMENT BY", Increment),
        Write("MINVALUE", Minimum),
        Write("MAXVALUE", Maximum),
        Write("START WITH", Start),
        Write("CACHE", Cache),
        IsCycle ? "CYCLE" : "NO CYCLE",
    ]).Select(option => prefix + option));

    /// <summary>The name of one of the three types, however it is written, or <see langword="null"/>.</summary>
    private static string? TypeOf(TypeName type) => type.Names[^1].String.Sval is var name && type.ArrayBounds.Count == 0
        && (type.Names.Count == 1 || type.Names[0].String.Sval == CatalogPack.SystemSchema)
            ? name switch
            {
                "int2" => "smallint",
                "int4" => "integer",
                "int8" => "bigint",
                _ => null,
            }
            : null;

    private static (long Lowest, long Highest) Range(string type) => type switch
    {
        "smallint" => (short.MinValue, short.MaxValue),
        "integer" => (int.MinValue, int.MaxValue),
        _ => (long.MinValue, long.MaxValue),
    };

    private static string Write(string option, long value) => string.Create(CultureInfo.InvariantCulture, $"{option} {value}");
}
