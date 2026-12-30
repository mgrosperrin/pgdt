using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;

namespace PGDT.Elements.Indexes;

/// <summary>Finds what an index uses, or the index of a constraint, and removes what PostgreSQL does not write because it is usual.</summary>
internal sealed class IndexResolver(ElementBuilder element, ResolutionContext context)
{
    /// <summary>PGDT2027: an operator class that does not exist for the method.</summary>
    public static readonly DiagnosticDescriptor UnknownOperatorClass = new("PGDT2027", DiagnosticSeverity.Error);

    /// <summary>PGDT2028: a type without a usual operator class for the method.</summary>
    public static readonly DiagnosticDescriptor NoOperatorClass = new("PGDT2028", DiagnosticSeverity.Error);

    /// <summary>PGDT2029: an operator class for another type.</summary>
    public static readonly DiagnosticDescriptor WrongOperatorClass = new("PGDT2029", DiagnosticSeverity.Error);

    /// <summary>PGDT2026: an index method that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownMethod = new("PGDT2026", DiagnosticSeverity.Error);

    private readonly ProjectCatalog _catalog = new(element, context);
    private readonly OperatorClasses _operatorClasses = new(new ProjectCatalog(element, context), context.Options.SearchPath);
    private readonly ExpressionResolver _expressions = new(element, context.Parent!.Id, context, mustBeImmutable: true);
    private readonly ElementId _table = context.Parent!.Id;
    private readonly ScriptPlaces _places = ScriptPlaces.Take(element);

    /// <summary>Does the work.</summary>
    public void Resolve()
    {
        ResolveIncluded();
        if (element.Get(IndexDefinition.Method) is { } method)
        {
            if (_catalog.Contains(CatalogNameKind.IndexAccessMethod, new(method)) == false)
            {
                Report(UnknownMethod, IndexMessages.PGDT2026(method));
                return;
            }

            element.Set(IndexDefinition.Keys, Resolve(element.Get(IndexDefinition.Keys), method));
        }

        // A key of a constraint has no operator class of its own.
        var keyMethod = IndexMethod.OfKey(element.Get(ConstraintKind.IsWithoutOverlaps));
        foreach (var column in element.Get(ConstraintKind.Columns))
        {
            if (context.Symbols.Find(column)?.Get(ColumnKind.Type) is { } type && _operatorClasses.FindUsual(keyMethod, type) is { Class: null, IsCertain: true })
            {
                Report(NoOperatorClass, IndexMessages.PGDT2028(type, keyMethod));
            }
        }

        if (element.Get(IndexDefinition.Predicate) is { } predicate)
        {
            // PostgreSQL forgets a condition that is always true.
            element.Set(IndexDefinition.Predicate, ExpressionResolver.IsTrue(predicate) ? null : _expressions.Resolve(predicate, _places.Of(IndexDefinition.Predicate.Name, () => SqlTree.ParseNode(predicate))));
        }

        // Needs the columns of the keys.
        ResolveReplicaIdentity();
    }

    /// <summary>The key of a partitioned table, which has the rules of the key of an index.</summary>
    public ImmutableArray<PropertyValue> Resolve(ImmutableArray<PropertyValue> keys, string method) => [.. IndexKey.Read(keys).Select((key, position) => Resolve(key, position, method).ToValue())];

    /// <summary>The table names its index, which can be the one of a constraint.</summary>
    private void ResolveReplicaIdentity()
    {
        if (context.Parent!.Get(TableKind.ReplicaIndex) != element.Id.Name.Name)
        {
            return;
        }

        element.Set(IndexDefinition.IsReplicaIdentity, true);
        var isKey = element.Get(ConstraintKind.Type) is ConstraintKind.PrimaryKey or ConstraintKind.Unique;
        var columns = isKey ? element.Get(ConstraintKind.Columns) : [.. IndexDefinition.KeysOf(element.Build()).Select(key => key.Column).OfType<ElementId>()];
        if (!(isKey || (element.Get(IndexKind.IsUnique) && columns.Length == IndexDefinition.KeysOf(element.Build()).Length))
            || element.Get(IndexDefinition.Predicate) is not null || element.Get(ConstraintKind.IsDeferrable)
            || (element.Get(ConstraintKind.Type) != ConstraintKind.PrimaryKey && columns.Any(column => context.Parent.Children.FirstOrDefault(child => child.Id.Equals(column)) is { } found && !ColumnKind.RefusesNull(found, context.Parent))))
        {
            Report(IndexDefinition.WrongReplicaIndex, IndexMessages.PGDT2049(element.Id.Name.Name, _table));
        }
    }

    /// <summary>Finds the columns of <c>INCLUDE</c>, for a key that has no other choice.</summary>
    public void ResolveIncluded() =>
        element.Set(IndexDefinition.Included, [.. element.Get(IndexDefinition.Included).Select(column => FindColumn(column)?.Id ?? column)]);

    /// <summary>The key with complete names. The server leaves out the schema of what PostgreSQL has itself.</summary>
    public static IndexKey WithSchemas(IndexKey key)
    {
        return key with { Collation = Complete(key.Collation), OperatorClass = Complete(key.OperatorClass) };

        static string? Complete(string? text) => text is null ? null
            : QualifiedName.Parse(text) is { Parts.Length: 1 } name ? new QualifiedName(CatalogPack.SystemSchema, name.Name).ToString() : text;
    }

    private IndexKey Resolve(IndexKey key, int position, string method)
    {
        // (a::int) is a when a is an integer, and (t) is the row of the table t when no column has this name.
        if (key.Expression is not null && _expressions.FindBareColumn(key.Expression) is { } bare)
        {
            key = key with { Column = bare, Expression = null };
        }
        else if (key.Column is { } written && written.Name.Name == _table.Name.Name && context.Symbols.Find(written) is null)
        {
            key = key with { Column = null, Expression = SqlIdentifier.Quote(written.Name.Name) };
        }

        key = key with { Operator = key.Operator is null ? null : ResolveOperator(key.Operator, key.Expression ?? SqlIdentifier.Quote(key.Column!.Name.Name)) };
        if (key.Column is null)
        {
            var expression = key.Expression!;
            return ResolveOperatorClass(key, method, null) with
            {
                Expression = _expressions.Resolve(expression, _places.Of(IndexKey.PartOf(position), () => SqlTree.ParseNode(expression))),
                Collation = key.Collation is null ? null : _expressions.FindCollation(key.Collation).ToString(),
            };
        }

        if (FindColumn(key.Column) is not { } column)
        {
            return key;
        }

        var type = column.Get(ColumnKind.Type)!;
        var collation = key.Collation is null ? null : _expressions.FindCollation(key.Collation).ToString();
        if (collation is not null)
        {
            _expressions.CheckCollation(type);
            collation = collation == CollationOf(column) ? null : collation;
        }

        return ResolveOperatorClass(key, method, type) with { Column = column.Id, Collation = collation };
    }

    /// <summary>The collation that a column has when nothing else is said.</summary>
    private string CollationOf(Element column) =>
        (column.Get(ColumnKind.Collation) is { } written ? _expressions.FindCollation(written) : _expressions.CollationOf(column.Get(ColumnKind.Type)!)).ToString();

    private IndexKey ResolveOperatorClass(IndexKey key, string method, string? type)
    {
        var usual = type is null ? new(null, IsCertain: false) : _operatorClasses.FindUsual(method, type);
        if (key.OperatorClass is null)
        {
            if (usual is { Class: null, IsCertain: true })
            {
                Report(NoOperatorClass, IndexMessages.PGDT2028(type!, method));
            }

            return key;
        }

        var name = QualifiedName.Parse(key.OperatorClass);
        var answer = _operatorClasses.Find(method, name);
        _catalog.Use(answer);
        if (!answer.IsFound)
        {
            if (answer.IsAbsent)
            {
                Report(UnknownOperatorClass, IndexMessages.PGDT2027(name, method));
            }

            return key with { OperatorClass = name.ToString() };
        }

        var found = answer.Items[0];
        if (type is not null && _operatorClasses.Accepts(found, type) == false)
        {
            Report(WrongOperatorClass, IndexMessages.PGDT2029(name, type));
        }

        // With parameters, PostgreSQL always writes it.
        return key.Parameters.IsEmpty && found.Name.Equals(usual.Class) ? key with { OperatorClass = null }
            : key with { OperatorClass = found.Name.ToString(), IsOperatorClassChosen = usual.Class is not null || answer.Items.All(item => !item.IsDefault) };
    }

    /// <summary>As in expressions: those of PostgreSQL need no schema.</summary>
    private string ResolveOperator(string written, string key)
    {
        var dot = written.LastIndexOf('.');
        var name = _expressions.FindOperator(dot > 0 ? QualifiedName.Parse(written[..dot]).Append(written[(dot + 1)..]) : new(written), key);
        return name.Qualifier is { } schema && schema.Name != CatalogPack.SystemSchema ? $"{schema}.{name.Name}" : name.Name;
    }

    private Element? FindColumn(ElementId written)
    {
        var id = ColumnKind.IdOf(_table.Name, written.Name.Name);
        if (context.Symbols.Find(id) is not { } column)
        {
            Report(ExpressionResolver.UnknownColumn, ExpressionMessages.PGDT2012(id.Name.Name, _table));
            return null;
        }

        // PostgreSQL drops the index with any of its columns.
        context.AddDependency(element.Id, id, DependencyKind.Automatic, location: element.Origin);
        return column;
    }

    private void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));
}
