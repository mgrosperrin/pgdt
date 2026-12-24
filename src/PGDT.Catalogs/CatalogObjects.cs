using System.Collections.Immutable;
using System.Text.Json.Serialization;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>A sort of type.</summary>
public enum CatalogTypeKind
{
    /// <summary>A type with its own functions, such as <c>int4</c>.</summary>
    Base,

    /// <summary>An array of another type.</summary>
    Array,

    /// <summary>The type of the rows of a relation, or made with <c>CREATE TYPE ... AS (...)</c>.</summary>
    Composite,

    /// <summary>A type with a constraint.</summary>
    Domain,

    /// <summary>A list of values.</summary>
    Enum,

    /// <summary>For the arguments and results of functions only, such as <c>anyelement</c>.</summary>
    Pseudo,

    /// <summary>A range.</summary>
    Range,

    /// <summary>Several ranges.</summary>
    Multirange,
}

/// <summary>A type.</summary>
public sealed record CatalogType
{
    /// <summary>The name in <c>pg_type</c>: <c>int4</c>, <c>_int4</c> for its array.</summary>
    public required QualifiedName Name { get; init; }

    /// <summary>The sort of type.</summary>
    public CatalogTypeKind Kind { get; init; }

    /// <summary>The category that decides between implicit conversions, such as <c>N</c> for numbers.</summary>
    public required char Category { get; init; }

    /// <summary>Whether it is the preferred type of its category.</summary>
    public bool IsPreferred { get; init; }

    /// <summary>What it contains: the items of an array, the bounds of a range, the ranges of a multirange.</summary>
    public QualifiedName? Element { get; init; }

    /// <summary>The type under a domain.</summary>
    public QualifiedName? Base { get; init; }

    /// <summary>The array of this type, when there is one.</summary>
    public QualifiedName? Array { get; init; }

    /// <summary>For a <see cref="CatalogTypeKind.Base"/> type, whether a text always gives the same value.</summary>
    public CatalogVolatility InputVolatility { get; init; }

    /// <summary>For a <see cref="CatalogTypeKind.Base"/> type, whether a value always gives the same text.</summary>
    public CatalogVolatility OutputVolatility { get; init; }
}

/// <summary>A sort of routine.</summary>
public enum CatalogRoutineKind
{
    /// <summary>A function.</summary>
    Function,

    /// <summary>A procedure.</summary>
    Procedure,

    /// <summary>An aggregate.</summary>
    Aggregate,

    /// <summary>A window function.</summary>
    Window,
}

/// <summary>What an argument is for.</summary>
public enum CatalogArgumentMode
{
    /// <summary>Given by the caller.</summary>
    In,

    /// <summary>Returned.</summary>
    Out,

    /// <summary>Both.</summary>
    InOut,

    /// <summary>Any number of values.</summary>
    Variadic,

    /// <summary>A column of the returned table.</summary>
    Table,
}

/// <summary>Whether a function always gives the same result.</summary>
public enum CatalogVolatility
{
    /// <summary>Always the same for the same arguments.</summary>
    Immutable,

    /// <summary>The same inside one query.</summary>
    Stable,

    /// <summary>Can change at any time.</summary>
    Volatile,
}

/// <summary>Whether a function can run in a parallel query.</summary>
public enum CatalogParallelSafety
{
    /// <summary>Yes.</summary>
    Safe,

    /// <summary>Only in the main process.</summary>
    Restricted,

    /// <summary>No.</summary>
    Unsafe,
}

/// <summary>An argument of a routine, or a column of what it returns.</summary>
public sealed record CatalogArgument
{
    /// <summary>The type. For <see cref="CatalogArgumentMode.Variadic"/>, the array.</summary>
    public required QualifiedName Type { get; init; }

    /// <summary>The name, or <see langword="null"/>.</summary>
    public string? Name { get; init; }

    /// <summary>What it is for.</summary>
    public CatalogArgumentMode Mode { get; init; }
}

/// <summary>A function, a procedure or an aggregate.</summary>
public sealed record CatalogRoutine
{
    /// <summary>The name.</summary>
    public required QualifiedName Name { get; init; }

    /// <summary>The sort of routine.</summary>
    public CatalogRoutineKind Kind { get; init; }

    /// <summary>The arguments of all modes, in order.</summary>
    public ImmutableArray<CatalogArgument> Arguments { get; init => field = value.IsDefault ? [] : value; } = [];

    /// <summary>How many of the last input arguments can be left out.</summary>
    public int DefaultCount { get; init; }

    /// <summary>For an ordered-set aggregate, how many arguments come before <c>WITHIN GROUP</c>; otherwise null.</summary>
    public int? DirectArgumentCount { get; init; }

    /// <summary>The type of the result, or <see langword="null"/> for a procedure without output.</summary>
    public QualifiedName? Returns { get; init; }

    /// <summary>Whether it returns rows.</summary>
    public bool ReturnsSet { get; init; }

    /// <summary>Whether it always gives the same result.</summary>
    public CatalogVolatility Volatility { get; init; }

    /// <summary>Whether it gives NULL as soon as an argument is NULL.</summary>
    public bool IsStrict { get; init; }

    /// <summary>Whether it can run in a parallel query.</summary>
    public CatalogParallelSafety Parallel { get; init; }

    /// <summary>
    /// The arguments that a call gives. <c>CALL</c> also has a place for each output argument of a procedure.
    /// </summary>
    [JsonIgnore]
    public IEnumerable<CatalogArgument> CallArguments => Arguments.Where(argument => argument.Mode switch
    {
        CatalogArgumentMode.Out => Kind == CatalogRoutineKind.Procedure,
        CatalogArgumentMode.Table => false,
        _ => true,
    });

    /// <summary>Whether a call with this many arguments is possible.</summary>
    public bool AcceptsArgumentCount(int count)
    {
        var inputs = CallArguments.ToArray();
        var isVariadic = inputs.Length > 0 && inputs[^1].Mode == CatalogArgumentMode.Variadic;

        // A variadic argument needs at least one value, unless it has a default.
        return count >= inputs.Length - DefaultCount && (isVariadic || count <= inputs.Length);
    }
}

/// <summary>An operator.</summary>
public sealed record CatalogOperator
{
    /// <summary>The name.</summary>
    public required QualifiedName Name { get; init; }

    /// <summary>The type on its left, or <see langword="null"/> when it has none.</summary>
    public QualifiedName? Left { get; init; }

    /// <summary>The type on its right.</summary>
    public required QualifiedName Right { get; init; }

    /// <summary>The type of the result.</summary>
    public required QualifiedName Result { get; init; }

    /// <summary>Whether it always gives the same result.</summary>
    public CatalogVolatility Volatility { get; init; }
}

/// <summary>When PostgreSQL uses a cast.</summary>
public enum CatalogCastContext
{
    /// <summary>Anywhere.</summary>
    Implicit,

    /// <summary>When a value is stored in a column.</summary>
    Assignment,

    /// <summary>Only when it is written.</summary>
    Explicit,
}

/// <summary>A conversion between two types.</summary>
public sealed record CatalogCast
{
    /// <summary>The type to convert.</summary>
    public required QualifiedName Source { get; init; }

    /// <summary>The type to get.</summary>
    public required QualifiedName Target { get; init; }

    /// <summary>When it is used.</summary>
    public CatalogCastContext Context { get; init; }

    /// <summary>Whether it always gives the same result.</summary>
    public CatalogVolatility Volatility { get; init; }
}

/// <summary>A column.</summary>
public sealed record CatalogColumn
{
    /// <summary>The name.</summary>
    public required string Name { get; init; }

    /// <summary>The type.</summary>
    public required QualifiedName Type { get; init; }

    /// <summary>Whether it refuses NULL.</summary>
    public bool IsNotNull { get; init; }
}

/// <summary>A sort of relation.</summary>
public enum CatalogRelationKind
{
    /// <summary>A table.</summary>
    Table,

    /// <summary>A view.</summary>
    View,

    /// <summary>A composite type.</summary>
    CompositeType,

    /// <summary>A sequence. Its columns are the ones that a query can read.</summary>
    Sequence,

    /// <summary>An index, without its columns: a name of the same set, which <c>'...'::regclass</c> can mean.</summary>
    Index,
}

/// <summary>Something with a name of the set that tables and views share.</summary>
public sealed record CatalogRelation
{
    /// <summary>The name.</summary>
    public required QualifiedName Name { get; init; }

    /// <summary>The sort of relation.</summary>
    public CatalogRelationKind Kind { get; init; }

    /// <summary>The columns, in order, without the system columns that every table has.</summary>
    public ImmutableArray<CatalogColumn> Columns { get; init => field = value.IsDefault ? [] : value; } = [];
}

/// <summary>What an index needs to know about a type.</summary>
public sealed record CatalogOperatorClass
{
    /// <summary>The name.</summary>
    public required QualifiedName Name { get; init; }

    /// <summary>The method of the index.</summary>
    public required string AccessMethod { get; init; }

    /// <summary>The type of the column.</summary>
    public required QualifiedName Type { get; init; }

    /// <summary>Whether an index uses it unless told otherwise.</summary>
    public bool IsDefault { get; init; }
}
