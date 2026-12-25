using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>What <c>CREATE INDEX</c> has in common with the constraints that have an index.</summary>
internal static class IndexDefinition
{
    /// <summary>The method, such as <c>btree</c>. Not said for a primary key or a unique constraint, which have no choice.</summary>
    public static readonly ElementProperty<string?> Method = ElementProperty.Text("method", IndexMessages.IndexPropertyMethod());

    /// <summary>The columns and the expressions, in order: see <see cref="IndexKey"/>.</summary>
    public static readonly ElementProperty<ImmutableArray<PropertyValue>> Keys = ElementProperty.List("keys", IndexMessages.IndexPropertyKeys());

    /// <summary>The columns that are in the index only to be read from it.</summary>
    public static readonly ElementProperty<ImmutableArray<ElementId>> Included = ElementProperty.ReferenceList("included", IndexMessages.IndexPropertyIncluded());

    /// <summary>The condition on the rows that are in the index.</summary>
    public static readonly ElementProperty<string?> Predicate = ElementProperty.Sql("predicate", IndexMessages.IndexPropertyPredicate());

    /// <summary>What is after <c>WITH</c>, such as <c>fillfactor</c>.</summary>
    public static readonly ElementProperty<ImmutableSortedDictionary<string, PropertyValue>> Storage = ElementProperty.Map("storage", IndexMessages.IndexPropertyStorage());

    /// <summary>
    /// Where the server puts the index. PGDT never creates a tablespace, and a project that does not say one accepts any.
    /// The reader says nothing for <see cref="UsualTablespace"/>.
    /// </summary>
    public static readonly ElementProperty<string?> Tablespace =
        ElementProperty.Text("tablespace", IndexMessages.IndexPropertyTablespace(), absence: PropertyAbsence.Unmanaged);

    /// <summary>Whether replicas find the rows of the table with it (<c>REPLICA IDENTITY USING INDEX</c>).</summary>
    public static readonly ElementProperty<bool> IsReplicaIdentity = ElementProperty.Flag("isReplicaIdentity", IndexMessages.IndexPropertyReplicaIdentity());

    /// <summary>PGDT2048: a replica identity without its index.</summary>
    public static readonly DiagnosticDescriptor NoReplicaIndex = new("PGDT2048", DiagnosticSeverity.Error);

    /// <summary>PGDT2049: an index that can find several rows, or none.</summary>
    public static readonly DiagnosticDescriptor WrongReplicaIndex = new("PGDT2049", DiagnosticSeverity.Error);

    /// <summary>The tablespace that every server uses unless told otherwise.</summary>
    public const string UsualTablespace = "pg_default";

    /// <summary>PGDT1034: something that the method cannot do.</summary>
    public static readonly DiagnosticDescriptor NotForMethod = new("PGDT1034", DiagnosticSeverity.Error);

    /// <summary>PGDT1035: a storage parameter that the method does not have.</summary>
    public static readonly DiagnosticDescriptor UnknownParameter = new("PGDT1035", DiagnosticSeverity.Error);

    /// <summary>PGDT1037: more than a name in <c>INCLUDE</c>.</summary>
    public static readonly DiagnosticDescriptor NotOnlyName = new("PGDT1037", DiagnosticSeverity.Error);

    /// <summary>The columns of <c>INCLUDE</c>. Only their last names count until they are resolved. <see cref="Check"/> reports an expression.</summary>
    public static ImmutableArray<ElementId> IncludedOf(QualifiedName table, IEnumerable<Node> included) =>
        [.. included.Select(node => node.NodeCase == Node.NodeOneofCase.String ? node.String.Sval : node.IndexElem.Name).Where(name => name.Length > 0).Select(name => ColumnKind.IdOf(table, name))];

    /// <summary>Sets <see cref="Storage"/>.</summary>
    public static void SetStorage(ElementBuilder element, string method, IEnumerable<Node> options) =>
        element.Set(Storage, StorageParameters.ToValue(StorageParameters.Normalize(method, StorageParameters.Read(options))).Entries);

    /// <summary>Whether <c>LIKE</c> and generated names have to look at the keys instead of the columns.</summary>
    public static ImmutableArray<IndexKey> KeysOf(Element element) => IndexKey.Read(element.Get(Keys));

    /// <summary>The storage parameters.</summary>
    public static ImmutableSortedDictionary<string, string> StorageOf(Element element) => StorageParameters.FromValue(new PropertyValue.Map(element.Get(Storage)));

    /// <summary>What comes after the keys, in the order of <c>CREATE INDEX</c> and of constraints.</summary>
    /// <param name="element">An index or a constraint.</param>
    /// <param name="tablespace">The key words before the name of the tablespace.</param>
    public static string OptionsToSql(Element element, string tablespace) => string.Concat(
        StorageOf(element) is { IsEmpty: false } storage ? $" WITH ({StorageParameters.ToSql(storage)})" : "",
        element.Get(Tablespace) is { } name ? $" {tablespace} {SqlIdentifier.Quote(name)}" : "");

    /// <summary><c>INCLUDE</c>, when there is something to include.</summary>
    public static string IncludedToSql(Element element) =>
        element.Get(Included) is { IsEmpty: false } columns ? $" INCLUDE ({string.Join(", ", columns.Select(column => SqlIdentifier.Quote(column.Name.Name)))})" : "";

    /// <summary>Reports what the parser accepts and PostgreSQL does not.</summary>
    /// <param name="method">The method.</param>
    /// <param name="keys">The keys.</param>
    /// <param name="included">The columns of <c>INCLUDE</c>.</param>
    /// <param name="options">The storage parameters.</param>
    /// <param name="isUnique">Whether it is <c>UNIQUE</c>.</param>
    /// <param name="isExclusion">Whether it is an exclusion constraint.</param>
    /// <param name="element">Where to report.</param>
    /// <param name="statement">The statement.</param>
    /// <param name="context">Its context.</param>
    public static void Check(
        string method, IReadOnlyCollection<IndexElem> keys, IReadOnlyCollection<Node> included, IReadOnlyCollection<Node> options, bool isUnique, bool isExclusion,
        ElementBuilder element, ParsedStatement statement, BindingContext context)
    {
        if (IndexMethod.Find(method) is { } known)
        {
            foreach (var (isRefused, clause) in new[]
            {
                (isUnique && !known.CanBeUnique, "UNIQUE"),
                (isExclusion && !known.CanExclude, "EXCLUDE"),
                (keys.Count > 1 && !known.HasSeveralKeys, "(a, b)"),
                (included.Count > 0 && !known.CanInclude, "INCLUDE"),
                (!known.IsOrdered && keys.Any(key => key.Ordering != SortByDir.SortbyDefault), "ASC / DESC"),
                (!known.IsOrdered && keys.Any(key => key.NullsOrdering != SortByNulls.Default), "NULLS FIRST / LAST"),
            })
            {
                if (isRefused)
                {
                    Report(NotForMethod, IndexMessages.PGDT1034(method, clause));
                }
            }
        }

        foreach (var item in included.Where(node => node.NodeCase == Node.NodeOneofCase.IndexElem).Select(node => node.IndexElem))
        {
            var clause = item.Expr is not null ? PostgresSqlParser.Instance.Deparse(item.Expr.Unwrap()!)
                : item.Collation.Count > 0 ? "COLLATE"
                : item.Opclass.Count > 0 ? new QualifiedName([.. item.Opclass.Select(part => part.String.Sval)]).ToString()
                : item.Ordering != SortByDir.SortbyDefault ? "ASC / DESC"
                : item.NullsOrdering != SortByNulls.Default ? "NULLS FIRST / LAST"
                : null;
            if (clause is not null)
            {
                Report(NotOnlyName, IndexMessages.PGDT1037(clause));
            }
        }

        CheckStorage(method, options, element, statement, context);

        void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));
    }

    /// <summary>Reports the storage parameters that a method does not have.</summary>
    public static void CheckStorage(string method, IReadOnlyCollection<Node> options, ElementBuilder element, ParsedStatement statement, BindingContext context)
    {
        // toast.autovacuum_enabled is not autovacuum_enabled.
        foreach (var name in options.GroupBy(option => option.DefElem.Defnamespace).SelectMany(group => StatementOptions.Read(group, statement, context).Values).Select(option => option.Defnamespace.Length == 0 ? option.Defname : $"{option.Defnamespace}.{option.Defname}"))
        {
            if (StorageParameters.Has(method, name) == false)
            {
                context.Diagnostics.Add(new(UnknownParameter, element.Origin, IndexMessages.PGDT1035(method, name)));
            }
        }
    }

    /// <summary>Writes new names in the keys and in the condition. References already have them.</summary>
    /// <param name="element">An index, or a constraint that has one.</param>
    /// <param name="table">The old name of its table.</param>
    /// <param name="names">What has another name.</param>
    public static void RewriteNames(ElementBuilder element, QualifiedName table, RenamedNames names)
    {
        var sql = new SqlNames(names, table);
        element.Set(Predicate, sql.InExpression(element.Get(Predicate)));
        element.Set(Keys, RewriteKeys(element.Get(Keys), sql));
    }

    /// <summary>Writes new names in keys.</summary>
    public static ImmutableArray<PropertyValue> RewriteKeys(ImmutableArray<PropertyValue> keys, SqlNames sql) => [.. IndexKey.Read(keys).Select(key => (key with
    {
        Expression = sql.InExpression(key.Expression),
        Collation = sql.InName("collation", key.Collation),
        OperatorClass = sql.InName("operator-class", key.OperatorClass),
        Operator = sql.InName("operator", key.Operator),
    }).ToValue())];
}
