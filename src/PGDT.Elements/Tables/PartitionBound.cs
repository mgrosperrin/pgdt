using System.Collections.Immutable;
using System.Globalization;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>The rows of a partition: what is after <c>PARTITION OF</c>.</summary>
/// <param name="Strategy"><see cref="Range"/>, <see cref="List"/> or <see cref="Hash"/>; nothing for <c>DEFAULT</c>.</param>
internal sealed record PartitionBound(string? Strategy)
{
    /// <summary>How a table chooses the partition of a row.</summary>
    public const string Range = "range", List = "list", Hash = "hash";

    /// <summary>Instead of the name of an enumeration: two of its values are the same when their texts are.</summary>
    public const string Enumeration = "enum";

    private const string Minimum = "MINVALUE", Maximum = "MAXVALUE", Null = "NULL";

    /// <summary>The values of a list, or the first one of a range, column by column.</summary>
    public ImmutableArray<string> Values { get; private init; } = [];

    /// <summary>What comes just after a range.</summary>
    public ImmutableArray<string> End { get; private init; } = [];

    /// <summary>What the hash is divided by, and what remains.</summary>
    public (int Modulus, int Remainder) Division { get; private init; }

    /// <summary>Whether it takes the rows that no other partition takes.</summary>
    public bool IsDefault => Strategy is null;

    /// <summary>Reads what a script says.</summary>
    public static PartitionBound Of(PartitionBoundSpec bound)
    {
        return bound.IsDefault ? new((string?)null) : bound.Strategy switch
        {
            "l" => new(List) { Values = [.. bound.Listdatums.Select(TextOf)] },
            "h" => new(Hash) { Division = (bound.Modulus, bound.Remainder) },
            _ => new(Range) { Values = [.. bound.Lowerdatums.Select(TextOf)], End = [.. bound.Upperdatums.Select(TextOf)] },
        };

        static string TextOf(Node node) => node.Unwrap() switch
        {
            ColumnRef { Fields: [{ String.Sval: "minvalue" }] } => Minimum,
            ColumnRef { Fields: [{ String.Sval: "maxvalue" }] } => Maximum,
            A_Const { Isnull: true } => Null,
            var value => PostgresSqlParser.Instance.Deparse(value!),
        };
    }

    /// <summary>Reads what <see cref="ToString"/>, or the server, writes.</summary>
    public static PartitionBound? Parse(string? text) =>
        text is not null && PostgresSqlParser.Instance.ParseScript(SourceText.From($"CREATE TABLE p PARTITION OF t {text}")).Statements is [{ Statement: CreateStmt { Partbound: { } bound } }] ? Of(bound) : null;

    /// <summary>The bound as SQL.</summary>
    public override string ToString() => Strategy switch
    {
        null => "DEFAULT",
        List => $"FOR VALUES IN ({string.Join(", ", Values)})",
        Hash => string.Create(CultureInfo.InvariantCulture, $"FOR VALUES WITH (MODULUS {Division.Modulus}, REMAINDER {Division.Remainder})"),
        _ => $"FOR VALUES FROM ({string.Join(", ", Values)}) TO ({string.Join(", ", End)})",
    };

    /// <summary>The texts of a key, such as the values of an enumeration.</summary>
    /// <param name="index">The place of the key.</param>
    public IEnumerable<string> TextsOf(int index) => (Strategy == List ? Values : Values.Skip(index).Take(1).Concat(End.Skip(index).Take(1))).Select(ConstantOf).OfType<string>();

    /// <summary>Replaces a text of a key by another one.</summary>
    /// <param name="index">The place of the key.</param>
    /// <param name="from">The text.</param>
    /// <param name="to">The other one.</param>
    public PartitionBound Replace(int index, string from, string to)
    {
        return this with { Values = [.. Values.Select(Change)], End = [.. End.Select(Change)] };

        string Change(string value, int place) => (Strategy == List || place == index) && value is not (Minimum or Maximum or Null) && ConstantOf(value) == from ? SqlLiteral.Quote(to) : value;
    }

    /// <summary>Compares two bounds.</summary>
    /// <param name="other">Another one.</param>
    /// <param name="types">The types of the keys, without what a domain adds; <see langword="null"/> for one that nobody knows here.</param>
    public ComparisonResult Compare(PartitionBound other, ImmutableArray<string?> types)
    {
        if (Strategy != other.Strategy || Division != other.Division || Values.Length != other.Values.Length || End.Length != other.End.Length)
        {
            return ComparisonResult.Different;
        }

        if (Strategy == List)
        {
            // Their order counts for nothing.
            var left = other.Values.ToList();
            var isUncertain = false;
            foreach (var value in Values)
            {
                var found = left.FindIndex(item => AreEqual(value, item, types.FirstOrDefault()) == true);
                if (found < 0)
                {
                    found = left.FindIndex(item => AreEqual(value, item, types.FirstOrDefault()) is null);
                    isUncertain = true;
                }

                if (found < 0)
                {
                    return ComparisonResult.Different;
                }

                left.RemoveAt(found);
            }

            return isUncertain ? ComparisonResult.Unverifiable : ComparisonResult.Equal;
        }

        var results = Values.Concat(End).Zip(other.Values.Concat(other.End), types.Concat(types).Concat(Enumerable.Repeat<string?>(null, Values.Length + End.Length)))
            .Select(item => AreEqual(item.First, item.Second, item.Third)).ToList();
        return results.Contains(false) ? ComparisonResult.Different : results.Contains(null) ? ComparisonResult.Unverifiable : ComparisonResult.Equal;
    }

    /// <summary>The same text for a value of a list and for another way to write it: <c>1</c> and <c>'1'</c>.</summary>
    public static string KeyOf(string value) => value == Null ? Null : ConstantOf(value) is { } text ? SqlLiteral.Quote(text) : value;

    /// <summary>Whether a row can belong to both, for certain.</summary>
    public bool Overlaps(PartitionBound other, ImmutableArray<string?> types)
    {
        if (Strategy != other.Strategy || Strategy is null)
        {
            return Strategy == other.Strategy;
        }

        switch (Strategy)
        {
            case List:
                return Values.Any(value => other.Values.Any(item => AreEqual(value, item, types.FirstOrDefault()) == true));
            case Hash:
                var (small, large) = Division.Modulus <= other.Division.Modulus ? (Division, other.Division) : (other.Division, Division);
                return small.Modulus > 0 && large.Modulus % small.Modulus == 0 && large.Remainder % small.Modulus == small.Remainder;
            default:
                return Order(Values, other.End, types) < 0 && Order(other.Values, End, types) < 0;
        }
    }

    /// <summary>The order of two ranges by their first values. Those that nobody can compare are the same.</summary>
    public int CompareStart(PartitionBound other, ImmutableArray<string?> types) => Order(Values, other.Values, types) ?? 0;

    /// <summary>Whether no row can belong to it, for certain.</summary>
    public bool IsEmpty(ImmutableArray<string?> types) => Strategy == Range && Order(Values, End, types) >= 0;

    private static int? Order(ImmutableArray<string> first, ImmutableArray<string> second, ImmutableArray<string?> types)
    {
        foreach (var ((left, right), type) in first.Zip(second).Zip(types))
        {
            // After MINVALUE or MAXVALUE, nothing counts.
            if (left is Minimum or Maximum || right is Minimum or Maximum)
            {
                return left == right ? 0 : left == Minimum || right == Maximum ? -1 : 1;
            }

            var order = type is not null and not Enumeration && ConstantOf(left) is { } one && ConstantOf(right) is { } two ? ConstantComparer.Order(type, one, two) : left == right ? 0 : (int?)null;
            if (order != 0)
            {
                return order;
            }
        }

        return 0;
    }

    private static bool? AreEqual(string left, string right, string? type) =>
        left == right ? true
        : left is Minimum or Maximum or Null || right is Minimum or Maximum or Null ? false
        : type is not null && ConstantOf(left) is { } first && ConstantOf(right) is { } second ? type == Enumeration ? first == second : ConstantComparer.AreEqual(type, first, second)
        : null;

    /// <summary>The text of a constant, or <see langword="null"/> for anything that must be computed.</summary>
    private static string? ConstantOf(string value) => SqlTree.Parse(value)?.ConstantText;
}
