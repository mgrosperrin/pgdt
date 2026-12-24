using System.Collections;
using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>
/// PostgreSQL adds an attribute or a column at the end, and moves none. An expression that writes a whole row, such as
/// <c>ROW(1, 2)</c>, gives each value to a place: in a database where the places are not those of the project, the same
/// text means something else.
/// </summary>
internal static class RowOrder
{
    /// <summary>PGDT5002: an expression that would give values to the wrong attributes.</summary>
    public static readonly DiagnosticDescriptor WrongPlaces = new("PGDT5002", DiagnosticSeverity.Error);

    /// <summary>Reports the expressions of the Source that write a row whose parts will not be in the same order.</summary>
    /// <param name="source">A composite type or a table of the Source.</param>
    /// <param name="target">The same in the Target.</param>
    /// <param name="partKind">The kind of the attributes or columns.</param>
    /// <param name="position">Their place.</param>
    /// <param name="context">The two sides.</param>
    public static IEnumerable<ComparisonProblem> Check(Element source, Element target, string partKind, ElementProperty<long?> position, ComparisonContext context)
    {
        // The other direction writes the project again, in the order of the database.
        if (context.IsTargetProject)
        {
            yield break;
        }

        ImmutableArray<string> wanted = [.. NamesOf(source, id => id)];
        ImmutableArray<string> current = [.. NamesOf(target, context.ToSource)];
        ImmutableArray<string> order = [.. current.Where(wanted.Contains), .. wanted.Where(name => !current.Contains(name))];
        if (order.SequenceEqual(wanted))
        {
            yield break;
        }

        foreach (var element in FindUsers(source, context.Source).Where(element => element.Values.Values.Any(WritesRow)))
        {
            yield return new(element.Id, new(WrongPlaces, element.Origin, TypeMessages.PGDT5002(element.Id, source.Id, string.Join(", ", order))));
        }

        IEnumerable<string> NamesOf(Element row, Func<ElementId, ElementId> rename) =>
            row.Children.Where(child => child.Id.Kind == partKind).OrderBy(child => child.Get(position)).Select(child => rename(child.Id).Name.Name);
    }

    /// <summary>What can have a value of a type in an expression, alone or inside others.</summary>
    private static IEnumerable<Element> FindUsers(Element type, Model model)
    {
        var seen = new HashSet<ElementId>();
        var carriers = new HashSet<ElementId> { type.Id };
        var next = new Queue<ElementId>(carriers);
        while (next.TryDequeue(out var id))
        {
            var isType = id.Kind is not (ColumnKind.KindId or AttributeKind.KindId);
            foreach (var dependent in model.Dependencies.DependentsOf(id).Where(dependency => dependency.Kind != DependencyKind.Soft).Select(dependency => dependency.Dependent).Distinct())
            {
                var parent = model.TopLevelOf(dependent);
                if (seen.Add(dependent) && model.Find(parent) is { Provider: null })
                {
                    yield return model.Find(dependent)!;
                }

                if (!isType)
                {
                    continue;
                }

                // The expressions about a column do not name its type, and its table is a type too.
                foreach (var carrier in dependent.Kind is ColumnKind.KindId or AttributeKind.KindId ? [dependent, parent]
                    : parent.Kind is DomainKind.KindId or RangeTypeKind.KindId ? new[] { parent } : [])
                {
                    if (carriers.Add(carrier))
                    {
                        next.Enqueue(carrier);
                    }
                }
            }
        }
    }

    private static bool WritesRow(PropertyValue value) => value switch
    {
        PropertyValue.Sql { Value: var sql } => SqlTree.ParseNode($"ROW({sql})") is RowExpr { Args: var values } && values.Any(WritesRow),
        PropertyValue.List list => list.Items.Any(WritesRow),
        PropertyValue.Map map => map.Entries.Values.Any(WritesRow),
        _ => false,
    };

    private static bool WritesRow(IMessage node)
    {
        if (!DeepRecursion.HasRoom)
        {
            return DeepRecursion.Run(() => WritesRow(node));
        }

        switch (node)
        {
            // Two rows between parentheses have no type: (a, b) = (1, 2).
            case A_Expr { Lexpr.RowExpr: { } left, Rexpr.RowExpr: { } right }:
                return left.Args.Concat(right.Args).Any(WritesRow);
            case RowExpr:
                return true;

            // The text of a row, or of an array of rows.
            case A_Const { ValCase: A_Const.ValOneofCase.Sval } constant:
                var text = constant.Sval.Sval.AsSpan().Trim();
                return text is ['(', .., ')'] || (text is ['{', .., '}'] && text.Contains('('));
        }

        return node.Descriptor.Fields.InFieldNumberOrder().Any(field => field.Accessor.GetValue(node) switch
        {
            IMessage message => WritesRow(message),
            IList list => list.OfType<IMessage>().Any(WritesRow),
            _ => false,
        });
    }
}
