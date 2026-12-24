using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Schemas;

/// <summary>
/// Every object in a schema needs this schema. The name of a top-level element with two parts starts with its schema,
/// so no kind has to say it.
/// </summary>
public sealed class SchemaMembership : IElementFacet, IReferenceResolver
{
    /// <summary>PGDT2005: a schema that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownSchema = new("PGDT2005", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [];

    /// <inheritdoc />
    public bool AppliesTo(IElementKind kind)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return kind.ParentKinds.IsEmpty;
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element.Id.Name.Parts is not [var schema, _])
        {
            return;
        }

        if (SchemaKind.IsReserved(schema))
        {
            context.Diagnostics.Add(new(SchemaKind.ReservedName, element.Origin, SchemaMessages.PGDT2007(new QualifiedName(schema))));
            return;
        }

        AddDependency(element, schema, context);
    }

    /// <summary>Records that an element needs a schema, of the project or of PostgreSQL, or reports that there is none.</summary>
    internal static void AddDependency(ElementBuilder element, string schema, ResolutionContext context)
    {
        var id = SchemaKind.IdOf(schema);
        if (context.Symbols.Find(id) is { } found)
        {
            // An extension can create the schema that it uses.
            if (!element.Id.Equals(found.ImpliedBy))
            {
                context.AddDependency(element.Id, id, location: element.Origin);
            }
        }
        else if (context.Services.Get<ICatalog>().Contains(CatalogNameKind.Schema, id.Name) == false)
        {
            context.Diagnostics.Add(new(UnknownSchema, element.Origin, SchemaMessages.PGDT2005(id)));
        }
    }
}
