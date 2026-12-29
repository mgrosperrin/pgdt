using System.Collections.Frozen;
using System.Collections.Immutable;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Tables;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>What the kinds of types have in common.</summary>
internal static class TypeNames
{
    /// <summary>The set of names that all types share, with those of the rows of tables.</summary>
    public const string Scope = "type";

    /// <summary>The page of the user documentation.</summary>
    public const string DocumentationPage = "objects/types.md";

    /// <summary>The target of a comment, which has a type where others have a name.</summary>
    public static ElementTarget TargetOf(TypeName type) => new(Scope, new([.. type.Names.Select(part => part.String.Sval)]));

    /// <summary>The name in a <c>CREATE</c> statement.</summary>
    public static QualifiedName Qualify(IEnumerable<Node> name, BindingContext context)
    {
        string[] parts = [.. name.Select(part => part.String.Sval)];
        return context.QualifyNew(parts.Length > 1 ? parts[^2] : null, parts[^1]);
    }

    /// <summary>The type in a text, or <see langword="null"/> when it is not one.</summary>
    public static TypeName? Parse(string type) => SqlTree.ParseNode($"NULL::{type}") is TypeCast { TypeName: { } name } ? name : null;

    /// <summary>The name of a type without its length, and whether it is an array of it.</summary>
    public static (QualifiedName? Name, bool IsArray) NameOf(string type) =>
        Parse(type) is { } name ? (new([.. name.Names.Select(part => part.String.Sval)]), name.ArrayBounds.Count > 0) : (null, false);

    /// <summary>The type of a Model that a resolved name means, and nothing for a table.</summary>
    public static Element? Find(Model model, QualifiedName? name)
    {
        return name is not { Parts.Length: 2 } ? null
            : ByName(name) ?? model.Elements.FirstOrDefault(element => element.Id.Kind == RangeTypeKind.KindId && RangeTypeKind.MultirangeNameOf(element).Equals(name));

        Element? ByName(QualifiedName id) => new[] { DomainKind.KindId, EnumKind.KindId, CompositeTypeKind.KindId, RangeTypeKind.KindId }
            .Select(kind => model.Find(new ElementId(kind, id))).FirstOrDefault(found => found is not null);
    }

    /// <summary>The columns of <c>information_schema</c> have domains that the SQL standard gives.</summary>
    private static readonly FrozenDictionary<string, string> SystemDomains = new Dictionary<string, string>
    {
        ["information_schema.cardinal_number"] = "integer",
        ["information_schema.character_data"] = "character varying",
        ["information_schema.sql_identifier"] = "name",
        ["information_schema.time_stamp"] = "timestamp(2) with time zone",
        ["information_schema.yes_or_no"] = "character varying(3)",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The type under a domain, or the type itself.</summary>
    /// <param name="type">A type, as it is in a resolved element.</param>
    /// <param name="model">What defines the domain.</param>
    public static string BaseOf(string type, Model model)
    {
        for (var steps = 0; steps < 100 && Domain(type) is { } domain; steps++)
        {
            type = domain.Get(DomainKind.Type)!;
        }

        return SystemDomains.GetValueOrDefault(type) ?? TypeNameNormalizer.Normalize(type);

        // Most types are not in a schema, and nothing has to look for them.
        Element? Domain(string name) => name.Contains('.', StringComparison.Ordinal) && NameOf(name) is { Name: { Parts.Length: 2 } id, IsArray: false } ? model.Find(DomainKind.IdOf(id)) : null;
    }

    /// <summary>Completes the types that an expression starts from: a value of a domain is compared as one of the type under it.</summary>
    public static ExpressionTypes WithDomains(ExpressionTypes types, ComparisonContext context)
    {
        // The casts are those of the database.
        return WithDomains(types, context.IsTargetProject ? context.Source : context.Target) with
        {
            RoutinesOf = name => Queries.QuerySources.Of(context.Target).Catalog.FindRoutines(name).Items,
            SourceRoutinesOf = name => Queries.QuerySources.Of(context.Source).Catalog.FindRoutines(name).Items,
        };
    }

    /// <summary>The same with the types of one Model.</summary>
    public static ExpressionTypes WithDomains(ExpressionTypes types, Model model)
    {
        return types with
        {
            BaseOf = type => BaseOf(type, model),
            RangeOf = type => RangeOf(type, model),
            AttributesOf = type => AttributesOf(type, model),
            IsEnum = type => IsEnum(type, model),
            RoutinesOf = name => Queries.QuerySources.Of(model).Catalog.FindRoutines(name).Items,
        };
    }

    /// <summary>Whether a type is an enumeration of a Model.</summary>
    public static bool IsEnum(string type, Model model) =>
        type.Contains('.', StringComparison.Ordinal) && NameOf(type) is { Name: { } name, IsArray: false } && model.Find(new ElementId(EnumKind.KindId, name)) is not null;

    private static ImmutableArray<(string Name, string Type)> AttributesOf(string type, Model model)
    {
        if (!type.Contains('.', StringComparison.Ordinal) || NameOf(type) is not { Name: { Parts.Length: 2 } name, IsArray: false })
        {
            return [];
        }

        // A table is the type of its rows.
        return model.Find(CompositeTypeKind.IdOf(name)) is { } composite ? Read(composite, AttributeKind.KindId, AttributeKind.Position, AttributeKind.Type)
            : Views.ViewDefinition.RowKinds.Select(kind => model.Find(new ElementId(kind, name))).FirstOrDefault(found => found is not null) is { } table ? Read(table, ColumnKind.KindId, ColumnKind.Position, ColumnKind.Type)
            : [];

        static ImmutableArray<(string Name, string Type)> Read(Element owner, string kind, ElementProperty<long?> position, ElementProperty<string?> type) =>
            [.. owner.Children.Where(child => child.Id.Kind == kind).OrderBy(child => child.Get(position)).Select(child => (child.Id.Name.Name, TypeNameNormalizer.Normalize(child.Get(type) ?? "unknown")))];
    }

    private static RangeContent? RangeOf(string type, Model model)
    {
        if (!type.Contains('.', StringComparison.Ordinal) || NameOf(type) is not { Name: { } name, IsArray: false } || Find(model, name) is not { Id.Kind: RangeTypeKind.KindId } range)
        {
            return null;
        }

        var isMultirange = !range.Id.Name.Equals(name);
        return new(isMultirange ? TypeNameNormalizer.Normalize(range.Id.Name.ToString()) : BaseOf(range.Get(RangeTypeKind.Subtype)!, model), isMultirange);
    }

    /// <summary>Resolves the type and the collation of what has values.</summary>
    public static void Resolve(ElementBuilder element, ElementProperty<string?> type, ElementProperty<string?> collation, ExpressionResolver values)
    {
        var resolved = values.ResolveStoredType(element.Get(type)!);
        element.Set(type, resolved);
        if (element.Get(collation) is { } written)
        {
            element.Set(collation, values.ResolveCollation(written, resolved));
            values.CheckCollation(resolved);
        }
    }

    /// <summary>Whether a type is another one, or an array of it.</summary>
    /// <param name="type">A type, as it is in a resolved element.</param>
    /// <param name="other">An element.</param>
    public static bool IsAbout(string type, Element other) => NameOf(type).Name is { } name
        && (name.Equals(other.Id.Name) || (other.Id.Kind == RangeTypeKind.KindId && name.Equals(RangeTypeKind.MultirangeNameOf(other))));

    /// <summary>Whether a collation is another element.</summary>
    /// <param name="collation">A collation, as it is in a resolved element.</param>
    /// <param name="other">An element.</param>
    public static bool IsCollation(string? collation, Element other) => collation is not null && other.Id.Kind == Collations.CollationKind.KindId && QualifiedName.Parse(collation).Equals(other.Id.Name);

    /// <summary>A name that the old version of a type can have for a while.</summary>
    public static QualifiedName FindFree(QualifiedName name, PlanningContext context)
    {
        var schema = name.Qualifier!;
        return schema.Append(GeneratedName.Find(name.Name, null, "pgdt", candidate => IsTaken(context.Source, schema.Append(candidate)) || IsTaken(context.Target, schema.Append(candidate))));

        static bool IsTaken(Model model, QualifiedName candidate) => model.Elements.Any(element => element.Id.Name.Equals(candidate)) || Find(model, candidate) is not null;
    }

    /// <summary>The usual way to replace a type: the old one gets another name, until nothing uses it.</summary>
    /// <param name="difference">The change.</param>
    /// <param name="statement"><c>TYPE</c> or <c>DOMAIN</c>.</param>
    /// <param name="context">The deployment.</param>
    public static ReplacedElement SetAside(Difference difference, string statement, PlanningContext context)
    {
        var current = difference.Target!;
        var name = FindFree(current.Id.Name, context);
        return new(current.ToBuilder().WithId(new(current.Id.Kind, name)).Build(),
        [
            new(difference.Id, OperationKind.Alter, $"ALTER {statement} {current.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(name.Name)}", TypeMessages.PlanSetAside(current.Id, name))
            {
                Reason = difference.Recreation ?? TypeMessages.ReasonReplaced(),
            },
        ]);
    }

    /// <summary>The columns of the Target that have values of a type, alone or inside others.</summary>
    /// <param name="type">A type of the Target.</param>
    /// <param name="context">The deployment.</param>
    /// <param name="onlyInside">Whether to leave out the columns of this very type, or of a domain on it.</param>
    public static ImmutableArray<Element> FindColumns(Element type, PlanningContext context, bool onlyInside = false)
    {
        var columns = ImmutableArray.CreateBuilder<Element>();
        var seen = new HashSet<ElementId> { type.Id };
        var next = new Queue<(Element Type, bool IsInside)>([(type, false)]);
        while (next.TryDequeue(out var item))
        {
            foreach (var id in context.Target.Dependencies.DependentsOf(item.Type.Id).Select(dependency => dependency.Dependent).Distinct())
            {
                if (context.Target.Find(id) is not { } dependent || TypeOf(dependent) is not { } written || !IsAbout(written, item.Type))
                {
                    continue;
                }

                var isInside = item.IsInside || dependent.Id.Kind is AttributeKind.KindId or RangeTypeKind.KindId || !NameOf(written).Name!.Equals(item.Type.Id.Name) || NameOf(written).IsArray;
                if (dependent.Id.Kind == Tables.ColumnKind.KindId)
                {
                    if (isInside || !onlyInside)
                    {
                        columns.Add(dependent);
                    }

                    // Other columns can have the rows of this table.
                    if (context.Target.ParentOf(id) is { } table && seen.Add(table.Id))
                    {
                        next.Enqueue((table, true));
                    }
                }
                else if (context.Target.Find(context.Target.TopLevelOf(id)) is { } around && seen.Add(around.Id))
                {
                    next.Enqueue((around, isInside));
                }
            }
        }

        return columns.ToImmutable();
    }

    /// <summary>The type of what has values: a column, an attribute, a domain, the bounds of a range.</summary>
    private static string? TypeOf(Element element) => element.Id.Kind switch
    {
        Tables.ColumnKind.KindId => element.Get(Tables.ColumnKind.Type),
        AttributeKind.KindId => element.Get(AttributeKind.Type),
        DomainKind.KindId => element.Get(DomainKind.Type),
        RangeTypeKind.KindId => element.Get(RangeTypeKind.Subtype),
        _ => null,
    };
}
