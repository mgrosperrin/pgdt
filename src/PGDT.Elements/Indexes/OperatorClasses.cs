using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Indexes;

/// <summary>Finds the operator classes of an index method, as PostgreSQL does (<c>ResolveOpClass</c>, <c>GetDefaultOpClass</c>).</summary>
internal sealed class OperatorClasses(ICatalog catalog, ImmutableArray<string> searchPath)
{
    // What PostgreSQL can read as another type without a change, when it looks for a class.
    private static readonly ImmutableArray<QualifiedName> CommonTypes = [.. new[] { "text", "varchar", "bpchar", "oid", "inet", "bit", "varbit", "bytea" }.Select(InSystemSchema)];

    /// <summary>What the usual class of a type is.</summary>
    /// <param name="Class">Its name, or <see langword="null"/> when there is none or when nobody knows.</param>
    /// <param name="IsCertain">Whether it is known.</param>
    public readonly record struct UsualClass(QualifiedName? Class, bool IsCertain);

    /// <summary>The class with a name, in the first schema of the search path that has one for the method.</summary>
    public CatalogAnswer<CatalogOperatorClass> Find(string method, QualifiedName name)
    {
        var isComplete = true;
        foreach (var candidate in name.Parts.Length > 1 ? [name] : searchPath.Prepend(CatalogPack.SystemSchema).Distinct(StringComparer.Ordinal).Select(schema => new QualifiedName(schema, name.Name)))
        {
            var answer = catalog.FindOperatorClasses(candidate);
            isComplete &= answer.IsComplete;
            if (answer.Items.FirstOrDefault(item => item.AccessMethod == method) is { } found)
            {
                return new([found], isComplete);
            }
        }

        return new([], isComplete);
    }

    /// <summary>The class that an index uses for a type when it does not say one.</summary>
    public UsualClass FindUsual(string method, string type)
    {
        if (TypeOf(type) is not { } found)
        {
            return default;
        }

        if (Usual(found.Name) is { } exact)
        {
            return new(exact, IsCertain: true);
        }

        // These become the other type without a change.
        QualifiedName? other = found.Kind switch
        {
            CatalogTypeKind.Array => InSystemSchema("anyarray"),
            CatalogTypeKind.Enum => InSystemSchema("anyenum"),
            CatalogTypeKind.Range => InSystemSchema("anyrange"),
            CatalogTypeKind.Multirange => InSystemSchema("anymultirange"),
            CatalogTypeKind.Composite => InSystemSchema("record"),
            CatalogTypeKind.Base when found.Name.Parts[0] == CatalogPack.SystemSchema => found.Name.Name switch
            {
                "varchar" => InSystemSchema("text"),
                "cidr" => InSystemSchema("inet"),
                var name when name.StartsWith("reg", StringComparison.Ordinal) => InSystemSchema("oid"),
                _ => null,
            },
            _ => null,
        };
        if (other is not null && Usual(other) is { } shared)
        {
            return new(shared, IsCertain: true);
        }

        // An extension that nobody described can add one.
        var isKnown = found.Kind == CatalogTypeKind.Base && found.Name.Parts[0] == CatalogPack.SystemSchema && found.Category != 'A'
            && catalog.FindOperatorClasses(new("pgdt", "none")).IsComplete
            && !CommonTypes.Any(common => Usual(common) is not null && IsImplicit(found.Name, common));
        return new(null, isKnown);

        QualifiedName? Usual(QualifiedName name) => catalog.FindDefaultOperatorClass(method, name) is { IsFound: true } answer ? answer.Items[0].Name : null;
    }

    /// <summary>Whether a class is for a type, or <see langword="null"/> when nobody knows.</summary>
    public bool? Accepts(CatalogOperatorClass operatorClass, string type)
    {
        if (TypeOf(type) is not { Kind: CatalogTypeKind.Base or CatalogTypeKind.Array } found || found.Name.Parts[0] != CatalogPack.SystemSchema || operatorClass.Type.Parts[0] != CatalogPack.SystemSchema)
        {
            return null;
        }

        var isArray = found.Kind == CatalogTypeKind.Array;
        return operatorClass.Type.Equals(found.Name) || (operatorClass.Type.Name == "anyarray" && isArray) ? true
            : isArray && operatorClass.Type.Name.StartsWith('_') ? null
            : found.Category == 'A' && !isArray ? null
            : IsImplicit(found.Name, operatorClass.Type) ? null
            : false;
    }

    private bool IsImplicit(QualifiedName from, QualifiedName to) => catalog.FindCasts(from, to).Items.Any(cast => cast.Context == CatalogCastContext.Implicit);

    private CatalogType? TypeOf(string type)
    {
        if (SqlTree.ParseNode($"NULL::{type}") is not TypeCast { TypeName: { } name })
        {
            return null;
        }

        var answer = catalog.ResolveType(new([.. name.Names.Select(part => part.String.Sval)]), searchPath);
        if (!answer.IsFound || name.ArrayBounds.Count == 0)
        {
            var result = answer.Items.FirstOrDefault();
            for (var steps = 0; steps < 100 && result is { Kind: CatalogTypeKind.Domain, Base: { } under }; steps++)
            {
                result = catalog.FindTypes(under).Items.FirstOrDefault();
            }

            return result;
        }

        return answer.Items[0].Array is { } array && catalog.FindTypes(array) is { IsFound: true } found
            ? found.Items[0]
            : new() { Name = answer.Items[0].Name.Qualifier!.Append("_" + answer.Items[0].Name.Name), Category = 'A', Kind = CatalogTypeKind.Array };
    }

    private static QualifiedName InSystemSchema(string name) => new(CatalogPack.SystemSchema, name);
}
