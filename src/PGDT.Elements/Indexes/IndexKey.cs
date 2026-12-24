using System.Collections.Immutable;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>One thing that an index sorts or groups by: a column or an expression, and how.</summary>
/// <param name="Column">The column, or <see langword="null"/> for an expression. Only its last name counts until it is resolved.</param>
/// <param name="Expression">The expression.</param>
internal sealed record IndexKey(ElementId? Column, string? Expression)
{
    /// <summary>The collation, when it is not the one that the column or the expression has anyway.</summary>
    public string? Collation { get; init; }

    /// <summary>The operator class, when it is not the usual one of the type.</summary>
    public string? OperatorClass { get; init; }

    /// <summary>
    /// Whether a script names a class that is certainly not the usual one. The server never writes the usual one, and for
    /// some types nobody knows here which one it is.
    /// </summary>
    public bool IsOperatorClassChosen { get; init; }

    /// <summary>The parameters of the operator class.</summary>
    public ImmutableSortedDictionary<string, string> Parameters { get; init; } = StorageParameters.None;

    /// <summary>Whether the order is from the last to the first.</summary>
    public bool IsDescending { get; init; }

    /// <summary>Whether NULL comes first. In a descending order, it does unless told otherwise.</summary>
    public bool IsNullsFirst { get; init; }

    /// <summary>The operator of an exclusion constraint: <c>=</c>, or <c>app.=</c> when it is not one of PostgreSQL.</summary>
    public string? Operator { get; init; }

    /// <summary>The keys in the value of <see cref="IndexDefinition.Keys"/>.</summary>
    public static ImmutableArray<IndexKey> Read(ImmutableArray<PropertyValue> values) => [.. values.OfType<PropertyValue.Map>().Select(Read)];

    /// <summary>Reads a key of a script, or of what the server says.</summary>
    /// <param name="table">The table, as its columns are written.</param>
    /// <param name="element">The key.</param>
    /// <param name="exclusionOperator">For an exclusion constraint.</param>
    public static IndexKey Bind(QualifiedName table, IndexElem element, string? exclusionOperator = null)
    {
        var (column, expression, collation) = (element.Name.Length > 0 ? element.Name : null, element.Expr?.Unwrap(), NameOf(element.Collation));

        // (x COLLATE y) is x COLLATE y, and (x) is x.
        while (expression is CollateClause collate)
        {
            collation ??= NameOf(collate.Collname);
            expression = collate.Arg.Unwrap();
        }

        if (expression is ColumnRef reference && reference.Fields.All(field => field.String is not null)
            && (reference.Fields.Count == 1 || (reference.Fields.Count == 2 && reference.Fields[0].String.Sval == table.Name)))
        {
            (column, expression) = (reference.Fields[^1].String.Sval, null);
        }

        var isDescending = element.Ordering == SortByDir.SortbyDesc;
        return new(column is null ? null : ColumnKind.IdOf(table, column), expression is null ? null : PostgresSqlParser.Instance.Deparse(expression))
        {
            Collation = collation,
            OperatorClass = NameOf(element.Opclass),
            Parameters = StorageParameters.Read(element.Opclassopts),
            IsDescending = isDescending,
            IsNullsFirst = element.NullsOrdering == SortByNulls.Default ? isDescending : element.NullsOrdering == SortByNulls.First,
            Operator = exclusionOperator,
        };

        static string? NameOf(IReadOnlyCollection<Node> parts) => parts.Count == 0 ? null : new QualifiedName([.. parts.Select(part => part.String.Sval)]).ToString();
    }

    /// <summary>The value to store.</summary>
    public PropertyValue ToValue()
    {
        var entries = new Dictionary<string, PropertyValue>(StringComparer.Ordinal);
        Add("column", Column is null ? null : new PropertyValue.Reference(Column));
        Add("expression", Expression is null ? null : new PropertyValue.Sql(Expression));
        Add("collation", TextOf(Collation));
        Add("operatorClass", TextOf(OperatorClass));
        Add("isOperatorClassChosen", IsOperatorClassChosen ? new PropertyValue.Flag(true) : null);
        Add("parameters", Parameters.IsEmpty ? null : StorageParameters.ToValue(Parameters));
        Add("isDescending", IsDescending ? new PropertyValue.Flag(true) : null);
        Add("isNullsFirst", IsNullsFirst == IsDescending ? null : new PropertyValue.Flag(IsNullsFirst));
        Add("operator", TextOf(Operator));
        return new PropertyValue.Map(entries);

        void Add(string name, PropertyValue? value)
        {
            if (value is not null)
            {
                entries.Add(name, value);
            }
        }

        static PropertyValue.Text? TextOf(string? text) => text is null ? null : new(text);
    }

    /// <summary>The key as SQL.</summary>
    public string ToSql() => string.Concat(
        Column is null ? $"({Expression})" : SqlIdentifier.Quote(Column.Name.Name),
        Collation is null ? "" : $" COLLATE {QualifiedName.Parse(Collation).ToSql()}",
        OperatorClass is null ? "" : $" {QualifiedName.Parse(OperatorClass).ToSql()}",
        Parameters.IsEmpty ? "" : $" ({StorageParameters.ToSql(Parameters)})",
        IsDescending ? " DESC" : "",
        IsNullsFirst == IsDescending ? "" : IsNullsFirst ? " NULLS FIRST" : " NULLS LAST",
        Operator is null ? "" : $" WITH {OperatorToSql(Operator)}");

    private static IndexKey Read(PropertyValue.Map map)
    {
        var isDescending = map.Entries.ContainsKey("isDescending");
        return new((map.Entries.GetValueOrDefault("column") as PropertyValue.Reference)?.Value, (map.Entries.GetValueOrDefault("expression") as PropertyValue.Sql)?.Value)
        {
            Collation = Text("collation"),
            OperatorClass = Text("operatorClass"),
            IsOperatorClassChosen = map.Entries.ContainsKey("isOperatorClassChosen"),
            Parameters = StorageParameters.FromValue(map.Entries.GetValueOrDefault("parameters")),
            IsDescending = isDescending,
            IsNullsFirst = map.Entries.GetValueOrDefault("isNullsFirst") is PropertyValue.Flag flag ? flag.Value : isDescending,
            Operator = Text("operator"),
        };

        string? Text(string name) => (map.Entries.GetValueOrDefault(name) as PropertyValue.Text)?.Value;
    }

    private static string OperatorToSql(string name) => name.LastIndexOf('.') is > 0 and var dot
        ? $"OPERATOR({QualifiedName.Parse(name[..dot]).ToSql()}.{name[(dot + 1)..]})"
        : name;
}
