using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements;

/// <summary>Reads the options of a statement, which the parser accepts in any order and any number.</summary>
internal static class StatementOptions
{
    /// <summary>PGDT1019: PostgreSQL refuses an option that is given twice, but its grammar does not.</summary>
    public static readonly DiagnosticDescriptor RepeatedOption = new("PGDT1019", DiagnosticSeverity.Error);

    /// <summary>The options by name. Reports those that are there twice.</summary>
    public static ImmutableDictionary<string, DefElem> Read(IEnumerable<Node> options, ParsedStatement statement, BindingContext context)
    {
        var result = ImmutableDictionary.CreateBuilder<string, DefElem>(StringComparer.Ordinal);
        foreach (var option in options.Select(node => node.DefElem))
        {
            if (!result.TryAdd(option.Defname, option))
            {
                var span = statement.GetTokenSpan(option.Location) ?? statement.Span;
                context.Diagnostics.Add(new(
                    RepeatedOption, context.Locate(span), ElementMessages.PGDT1019(statement.Script.Source.GetText(span).ToUpperInvariant())));
            }
        }

        return result.ToImmutable();
    }
}
