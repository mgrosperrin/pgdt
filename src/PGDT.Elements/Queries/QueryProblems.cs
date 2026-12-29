using PGDT.Core.Diagnostics;

namespace PGDT.Elements.Queries;

/// <summary>What is wrong in a query.</summary>
internal static class QueryProblems
{
    /// <summary>PGDT2035: a name that several tables of the query have.</summary>
    public static readonly DiagnosticDescriptor Ambiguous = new("PGDT2035", DiagnosticSeverity.Error);

    /// <summary>PGDT2036: a column that nothing in the query has.</summary>
    public static readonly DiagnosticDescriptor UnknownColumn = new("PGDT2036", DiagnosticSeverity.Error);

    /// <summary>PGDT2037: two tables with the same name in one query.</summary>
    public static readonly DiagnosticDescriptor RepeatedTable = new("PGDT2037", DiagnosticSeverity.Error);

    /// <summary>PGDT2038: two queries of a <c>UNION</c>, or two rows, with a different number of columns.</summary>
    public static readonly DiagnosticDescriptor DifferentCounts = new("PGDT2038", DiagnosticSeverity.Error);

    /// <summary>PGDT2039: more names than columns.</summary>
    public static readonly DiagnosticDescriptor TooManyAliases = new("PGDT2039", DiagnosticSeverity.Error);

    /// <summary>PGDT2040: two columns with the same name in a view.</summary>
    public static readonly DiagnosticDescriptor RepeatedColumn = new("PGDT2040", DiagnosticSeverity.Error);

    /// <summary>PGDT2041: an aggregate in a place where the rows are not grouped yet.</summary>
    public static readonly DiagnosticDescriptor EarlyAggregate = new("PGDT2041", DiagnosticSeverity.Error);

    /// <summary>PGDT2042: a place or a name that is not in the result.</summary>
    public static readonly DiagnosticDescriptor NotInOutput = new("PGDT2042", DiagnosticSeverity.Error);

    /// <summary>PGDT2043: a star without any table.</summary>
    public static readonly DiagnosticDescriptor NoTable = new("PGDT2043", DiagnosticSeverity.Error);

    /// <summary>PGDT2044: a statement that writes data inside a view.</summary>
    public static readonly DiagnosticDescriptor NotQuery = new("PGDT2044", DiagnosticSeverity.Error);

    /// <summary>PGDT2045: a table before a dot that the query does not read.</summary>
    public static readonly DiagnosticDescriptor UnknownTable = new("PGDT2045", DiagnosticSeverity.Error);

    /// <summary>PGDT2046: a function whose columns only the query can tell.</summary>
    public static readonly DiagnosticDescriptor NoColumns = new("PGDT2046", DiagnosticSeverity.Error);

    /// <summary>PGDT2047: a column of a view that is a row without a type.</summary>
    public static readonly DiagnosticDescriptor RecordColumn = new("PGDT2047", DiagnosticSeverity.Error);

    /// <summary>PGDT2061: another number of values than of columns.</summary>
    public static readonly DiagnosticDescriptor WrongValueCount = new("PGDT2061", DiagnosticSeverity.Error);

    /// <summary>PGDT2062: a number of parameter that the function does not have.</summary>
    public static readonly DiagnosticDescriptor UnknownParameter = new("PGDT2062", DiagnosticSeverity.Error);

    /// <summary>PGDT2063: a column that gets two values.</summary>
    public static readonly DiagnosticDescriptor RepeatedValue = new("PGDT2063", DiagnosticSeverity.Error);

    /// <summary>PGDT2071: a name that is a column and a variable of PL/pgSQL.</summary>
    public static readonly DiagnosticDescriptor ColumnOrVariable = new("PGDT2071", DiagnosticSeverity.Warning);
}
