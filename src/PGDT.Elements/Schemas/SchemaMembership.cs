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
public sealed class SchemaMembership : IElementFacet, IReferenceResolver, IElementValidator
{
    /// <summary>PGDT2005: a schema that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownSchema = new("PGDT2005", DiagnosticSeverity.Error);

    /// <summary>PGDT3019: an object in a schema of a referenced Package.</summary>
    public static readonly DiagnosticDescriptor SchemaOfPackage = new("PGDT3019", DiagnosticSeverity.Error);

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

    /// <inheritdoc />
    /// <remarks>
    /// Each schema of a database has one owner (ADR 0011): the names of two projects cannot meet, and a project can say
    /// which schemas are its own when it drops what it does not have.
    /// </remarks>
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (element is { Provider: null, ImpliedBy: null } && element.Id.Name.Parts is [var schema, _]
            && context.Model.Find(SchemaKind.IdOf(schema)) is { Provider: { } provider, ImpliedBy: null } owned)
        {
            context.Diagnostics.Add(new(SchemaOfPackage, element.Origin, SchemaMessages.PGDT3019(element.Id, owned.Id, provider.Name)));
        }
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
