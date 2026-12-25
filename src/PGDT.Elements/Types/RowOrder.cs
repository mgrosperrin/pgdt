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

        ImmutableArray<string> wanted = [.. NamesOf(source)];
        ImmutableArray<string> current = [.. NamesOf(target)];
        ImmutableArray<string> order = [.. current.Where(wanted.Contains), .. OrderOfAdded()];
        if (order.SequenceEqual(wanted))
        {
            yield break;
        }

        foreach (var element in FindUsers(source, context.Source).Where(element => element.Values.Values.Any(value => WritesRow(value, wanted.Length, IsRow))))
        {
            yield return new(element.Id, new(WrongPlaces, element.Origin, TypeMessages.PGDT5002(element.Id, source.Id, string.Join(", ", order))));
        }

        bool IsRow(QualifiedName type) => context.Source.Find(new(EnumKind.KindId, type)) is null && context.Source.Find(new(RangeTypeKind.KindId, type)) is null;

        // In the order of the project, but a generated column comes after the columns that it reads.
        IEnumerable<string> OrderOfAdded()
        {
            List<Element> waiting = [.. source.Children.Where(child => child.Id.Kind == partKind && !current.Contains(child.Id.Name.Name)).OrderBy(child => child.Get(position))];
            while (waiting.Count > 0)
            {
                var next = waiting.Find(child => !context.Source.Dependencies.DependenciesOf(child.Id).Any(dependency => waiting.Exists(other => other != child && other.Id.Equals(dependency.DependsOn)))) ?? waiting[0];
                waiting.Remove(next);
                yield return next.Id.Name.Name;
            }
        }

        IEnumerable<string> NamesOf(Element row) =>
            row.Children.Where(child => child.Id.Kind == partKind).OrderBy(child => child.Get(position)).Select(child => child.Id.Name.Name);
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

    private static bool WritesRow(PropertyValue value, int count, Func<QualifiedName, bool> isRow) => value switch
    {
        PropertyValue.Sql { Value: var sql } => SqlTree.ParseNode($"ROW({sql})") is RowExpr { Args: var values } && values.Any(node => WritesRow(node, count, isRow)),
        PropertyValue.List list => list.Items.Any(item => WritesRow(item, count, isRow)),
        PropertyValue.Map map => map.Entries.Values.Any(item => WritesRow(item, count, isRow)),
        _ => false,
    };

    /// <summary>Whether an expression can have a row with a number of parts.</summary>
    private static bool WritesRow(IMessage node, int count, Func<QualifiedName, bool> isRow)
    {
        if (!DeepRecursion.HasRoom)
        {
            return DeepRecursion.Run(() => WritesRow(node, count, isRow));
        }

        switch (node)
        {
            // Rows between parentheses that are only compared with each other have no type: (a, b) = (1, 2).
            case A_Expr { Lexpr.RowExpr: { } left, Rexpr: { } right } when right.RowExpr is not null || right.List is not null:
                return left.Args.Concat(right.List?.Items ?? [right]).SelectMany(item => item.RowExpr?.Args ?? [item]).Any(item => WritesRow(item, count, isRow));
            case NullTest { Arg.RowExpr: { } tested }:
                return tested.Args.Any(item => WritesRow(item, count, isRow));
            case RowExpr:
                return true;

            // A pattern is not a value.
            case A_Expr { Lexpr: { } text, Name: [{ String.Sval: "~" or "~*" or "!~" or "!~*" or "~~" or "~~*" or "!~~" or "!~~*" }], Rexpr.AConst: not null }:
                return WritesRow(text, count, isRow);

            // A text made of pieces can be anything once it is a type of the project.
            case TypeCast { Arg: { AExpr.Name: [{ String.Sval: "||" }] } or { FuncCall.Funcname: [.., { String.Sval: "format" or "concat" or "concat_ws" }] }, TypeName.Names: [{ String.Sval: var schema and not "pg_catalog" }, { String.Sval: var name }] } when isRow(new(schema, name)):
                return true;
            case A_Const { ValCase: A_Const.ValOneofCase.Sval } constant:
                return IsRowText(constant.Sval.Sval.AsSpan().Trim(), count);
        }

        return node.Descriptor.Fields.InFieldNumberOrder().Any(field => field.Accessor.GetValue(node) switch
        {
            IMessage message => WritesRow(message, count, isRow),
            IList list => list.OfType<IMessage>().Any(item => WritesRow(item, count, isRow)),
            _ => false,
        });
    }

    /// <summary>
    /// Whether a text can be a row, or an array or a range of rows: <c>(1,2)</c>, <c>{"(1,2)"}</c>, <c>["(1,2)","(3,4)"]</c>.
    /// The quotes inside are not read: a text with enough commas is one.
    /// </summary>
    private static bool IsRowText(ReadOnlySpan<char> text, int count) =>
        text is ['(' or '[' or '{', .., ')' or ']' or '}'] && text.IndexOf('(') is >= 0 and var start && text.LastIndexOf(')') is var end && end > start
        && text[start..end].Count(',') >= count - 1;
}
