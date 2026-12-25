using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Queries;

/// <summary>A column of a query, or of what a query reads.</summary>
/// <param name="Name">The name.</param>
/// <param name="Type">The type as PostgreSQL writes it, with its length, or <see langword="null"/> when nobody knows.</param>
internal sealed record QueryColumn(string Name, string? Type);

/// <summary>The columns that a query gives.</summary>
/// <param name="Columns">Those that are known.</param>
/// <param name="IsComplete">Whether there is no other one.</param>
internal sealed record QueryOutput(ImmutableArray<QueryColumn> Columns, bool IsComplete)
{
    /// <summary>For something that nobody knows here.</summary>
    public static QueryOutput Unknown { get; } = new([], IsComplete: false);
}

/// <summary>A table, a view, or anything else that <c>FROM</c> accepts by its name.</summary>
/// <param name="Name">The complete name.</param>
/// <param name="Element">What defines it in the Model, or <see langword="null"/> for something of PostgreSQL.</param>
/// <param name="Output">Its columns.</param>
internal sealed record QueryRelation(QualifiedName Name, ElementId? Element, QueryOutput Output);

/// <summary>What a query can use.</summary>
/// <param name="Catalog">Types, functions and operators.</param>
/// <param name="SearchPath">Where names without a schema are.</param>
/// <param name="FindRelation">
/// What a name after <c>FROM</c> means. The answer is absent when nothing has this name, for certain.
/// </param>
/// <param name="AttributesOf">The parts of a composite type or of the row of a table; nothing for any other type.</param>
internal sealed record QuerySource(
    ICatalog Catalog, ImmutableArray<string> SearchPath, Func<QualifiedName, CatalogAnswer<QueryRelation>> FindRelation, Func<QualifiedName, ImmutableArray<QueryColumn>> AttributesOf);

/// <summary>What a function gives to the statements of its body.</summary>
/// <param name="Name">The name of the function, which can come before the one of a parameter.</param>
/// <param name="Columns">The parameters in order: those without a name have an empty one.</param>
internal sealed record QueryParameters(string Name, ImmutableArray<QueryColumn> Columns)
{
    /// <summary>For the condition of a trigger, the table: the statement can use its rows <c>OLD</c> and <c>NEW</c>.</summary>
    public QualifiedName? RowsOf { get; init; }

    /// <summary>For a body in PL/pgSQL, how many of the columns are parameters, which <c>$1</c> can mean. The others are variables.</summary>
    public int? Count { get; init; }

    /// <summary>For a body in PL/pgSQL, the other names that can come before the one of a variable.</summary>
    public ImmutableArray<string> Labels { get; init; } = [];

    /// <summary>For a body in PL/pgSQL, the columns of the variables of type <c>record</c>, when they are known.</summary>
    public ImmutableDictionary<string, QueryOutput> Rows { get; init; } = ImmutableDictionary<string, QueryOutput>.Empty;
}

/// <summary>Something after <c>FROM</c>, or a join.</summary>
/// <param name="number">Its place in the whole statement, from 1. The server keeps this order.</param>
/// <param name="node">What says it.</param>
internal sealed class RangeItem(int number, object node)
{
    /// <summary>Its place in the whole statement.</summary>
    public int Number { get; } = number;

    /// <summary>What says it.</summary>
    public object Node { get; } = node;

    /// <summary>The table or the view, if it is one.</summary>
    public QueryRelation? Relation { get; init; }

    /// <summary>Whether it is a function that gives one value: its name alone means this value, and not a row.</summary>
    public bool IsValue { get; init; }

    /// <summary>
    /// Whether the row has a type with a name, and then the columns that this type has. For any other row, the names are
    /// those that the query gives, and functions such as <c>row_to_json</c> show them.
    /// </summary>
    public bool HasNamedType { get; init; }

    /// <summary>For the parts of a parameter that has several, its number.</summary>
    public int Parameter { get; init; }

    /// <summary>The columns by the names that the query uses, which can be others than those of the relation.</summary>
    public required QueryOutput Output { get; init; }

    /// <summary>The name of a column in what is read, whatever the query calls it.</summary>
    public string NameOf(int index) => Relation is not null && index < Relation.Output.Columns.Length ? Relation.Output.Columns[index].Name : Output.Columns[index].Name;
}

/// <summary>What the name of a column means.</summary>
/// <param name="Item">Where it comes from.</param>
/// <param name="Index">Which column of it, or <see cref="WholeRow"/>.</param>
internal sealed record ColumnUse(RangeItem Item, int Index)
{
    /// <summary>The index for the name of a table where a column could be.</summary>
    public const int WholeRow = -1;

    /// <summary>The name of an item where a value can be.</summary>
    public static ColumnUse OfRow(RangeItem item) => new(item, item.IsValue ? 0 : WholeRow);

    /// <summary>The index for a column that every table has, such as <c>ctid</c>.</summary>
    public const int SystemColumn = -2;

    /// <summary>The type to which <c>USING</c> converts it, when the other side has another one.</summary>
    public string? ConvertedTo { get; init; }

    /// <summary>The type of the value, or <see langword="null"/>.</summary>
    public string? Type => ConvertedTo ?? SystemType ?? (Index >= 0 ? Item.Output.Columns[Index].Type : null);

    /// <summary>The type of a <see cref="SystemColumn"/>.</summary>
    public string? SystemType { get; init; }
}

/// <summary>A name that expressions can use.</summary>
/// <param name="Name">The name.</param>
/// <param name="Use">What it means.</param>
internal sealed record VisibleColumn(string Name, ColumnUse Use);

/// <summary>What one item gives to the expressions of a query.</summary>
/// <param name="Item">The item.</param>
/// <param name="Name">The name before the dot, if it has one.</param>
/// <param name="Columns">Its columns.</param>
/// <param name="AreColumnsVisible">Whether a name alone can mean one of them. Inside a join, only the join says.</param>
internal sealed record VisibleItem(RangeItem Item, string? Name, ImmutableArray<VisibleColumn> Columns, bool AreColumnsVisible = true)
{
    /// <summary>The complete name of the relation, when it has no other one in the query.</summary>
    public QualifiedName? FullName { get; init; }
}

/// <summary>What the expressions of a query see.</summary>
/// <param name="outer">The query around it, if it can use its columns.</param>
/// <param name="tables">The queries of <c>WITH</c>.</param>
internal sealed class QueryScope(QueryScope? outer, ImmutableDictionary<string, CommonTable> tables)
{
    /// <summary>The query around.</summary>
    public QueryScope? Outer { get; } = outer;

    /// <summary>The queries of <c>WITH</c>, by name.</summary>
    public ImmutableDictionary<string, CommonTable> Tables { get; set; } = tables;

    /// <summary>What is after <c>FROM</c>.</summary>
    public ImmutableArray<VisibleItem> Items { get; set; } = [];

    /// <summary>The scopes from this one to the outermost.</summary>
    public IEnumerable<QueryScope> Chain()
    {
        for (var scope = this; scope is not null; scope = scope.Outer)
        {
            yield return scope;
        }
    }
}

/// <summary>A query of <c>WITH</c>.</summary>
internal sealed class CommonTable(CommonTableExpr node)
{
    /// <summary>What says it.</summary>
    public CommonTableExpr Node { get; } = node;

    /// <summary>What it sees, once known.</summary>
    public QueryScope? Scope { get; set; }

    /// <summary>Its columns, once known.</summary>
    public QueryOutput? Output { get; set; }

    /// <summary>Whether someone is reading it: then it is used inside itself.</summary>
    public bool IsBeingRead { get; set; }
}
