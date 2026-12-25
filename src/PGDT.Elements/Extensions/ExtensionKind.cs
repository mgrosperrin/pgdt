using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Elements.Schemas;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Extensions;

/// <summary>Extensions. Their objects are not elements: they come from a Catalog pack.</summary>
public sealed class ExtensionKind : ICatalogSource, IStatementBinder, IImplicitElementSource, IReferenceResolver, IElementValidator, ICatalogReader, IPropertyComparer, IRiskAssessor, IElementPlanner
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "extension";

    /// <summary>The schema of its objects. Always known once names are resolved, whether the script says it or not.</summary>
    public static readonly ElementProperty<ElementId?> Schema = ElementProperty.Reference("schema", ExtensionMessages.ExtensionPropertySchema());

    /// <summary>The version, when the script asks for one; otherwise the server chooses, and any version is right.</summary>
    public static readonly ElementProperty<string?> Version =
        ElementProperty.Text("version", ExtensionMessages.ExtensionPropertyVersion(), absence: PropertyAbsence.Unmanaged);

    /// <summary><c>CASCADE</c>: only says how to create it.</summary>
    public static readonly ElementProperty<bool> InstallsRequired =
        ElementProperty.Flag("installsRequired", ExtensionMessages.ExtensionPropertyInstallsRequired(), PropertyComparison.NotCompared);

    /// <summary>PGDT3001: no pack.</summary>
    public static readonly DiagnosticDescriptor NotReferenced = new("PGDT3001", DiagnosticSeverity.Error);

    /// <summary>PGDT3002: another version than the one of the pack.</summary>
    public static readonly DiagnosticDescriptor OtherVersion = new("PGDT3002", DiagnosticSeverity.Warning);

    /// <summary>PGDT3003: an extension that it needs is not there.</summary>
    public static readonly DiagnosticDescriptor MissingRequirement = new("PGDT3003", DiagnosticSeverity.Error);

    /// <summary>PGDT3004: the extension chooses its schema.</summary>
    public static readonly DiagnosticDescriptor WrongSchema = new("PGDT3004", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => ExtensionMessages.ExtensionDisplayName();

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Schema, Version, InstallsRequired, SchemaKind.HasOwnComment];

    /// <inheritdoc />
    public string DocumentationPage => "objects/schemas-extensions.md";

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements =>
        [StatementShape.Of<CreateExtensionStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectExtension)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(ExtensionKind), "extensions.sql", (row, context) =>
            context.Define(IdOf(row.GetString(2)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Schema, SchemaKind.IdOf(row.GetString(3)))
                .Set(Version, row.GetString(4))
                .Set(SchemaKind.HasOwnComment, row.GetBoolean(6))
                .Comment = row.IsDBNull(5) ? null : row.GetString(5)),
    ];

    /// <inheritdoc />
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context) =>
        SchemaKind.CompareComment(definition, source, target);

    /// <summary>The id of an extension.</summary>
    public static ElementId IdOf(string name) => new(KindId, new(name));

    /// <inheritdoc />
    public bool IsInNewDatabase(ElementId id) => id.Name.Name == CatalogPacks.DefaultExtension;

    /// <inheritdoc />
    public bool IsAsCreated(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return !element.Get(SchemaKind.HasOwnComment);
    }

    /// <inheritdoc />
    public IEnumerable<DifferenceRisk> AssessRisks(Difference difference, ComparisonContext context) =>
        difference?.Kind switch
        {
            DifferenceKind.Create => [new(RiskKind.Privileges, ExtensionMessages.RiskCreateExtension(difference.Id))],
            DifferenceKind.Drop => [new(RiskKind.DataLoss, ExtensionMessages.RiskDropExtension(difference.Id))],
            _ => [],
        };

    /// <inheritdoc />
    /// <remarks>
    /// PostgreSQL does not drop an extension that something uses, and PGDT never says CASCADE. Only its own tables, and
    /// what is in them, go with it.
    /// </remarks>
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        var name = SqlIdentifier.Quote(id.Name.Name);
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP EXTENSION {name}", ExtensionMessages.PlanDropExtension(id))
            {
                DataLoss = ExtensionMessages.LossDropExtension(id),
                DataLossCondition = $"""
                    EXISTS (SELECT FROM pg_catalog.pg_depend d
                        JOIN pg_catalog.pg_extension e ON e.oid = d.refobjid
                        JOIN pg_catalog.pg_class c ON c.oid = d.objid AND c.relkind IN ('r', 'p', 'm')
                        WHERE d.refclassid = 'pg_catalog.pg_extension'::pg_catalog.regclass AND d.classid = 'pg_catalog.pg_class'::pg_catalog.regclass
                            AND d.deptype = 'e' AND e.extname = {SqlLiteral.Quote(id.Name.Name)})
                    """.ReplaceLineEndings("\n"),
            };
            yield break;
        }

        var extension = difference.Source!;
        if (difference.Kind == DifferenceKind.Create)
        {
            var schema = extension.Get(Schema);

            // PostgreSQL creates the schema that an extension insists on, but only when the statement does not name it.
            var isImplied = schema is not null && context.Source.Find(schema)?.ImpliedBy is not null;
            string?[] parts =
            [
                $"CREATE EXTENSION {name}",
                schema is null || isImplied ? null : $"WITH SCHEMA {SqlIdentifier.Quote(schema.Name.Name)}",
                extension.Get(Version) is { } wanted ? $"VERSION {SqlLiteral.Quote(wanted)}" : null,
                extension.Get(InstallsRequired) ? "CASCADE" : null,
            ];
            yield return new(id, OperationKind.Create, string.Join(' ', parts.OfType<string>()), ExtensionMessages.PlanCreateExtension(id));
        }

        if (difference.Find(Version) is not null && extension.Get(Version) is { } version)
        {
            yield return new(id, OperationKind.Alter, $"ALTER EXTENSION {name} UPDATE TO {SqlLiteral.Quote(version)}", ExtensionMessages.PlanUpdateExtension(id, version));
        }

        if (difference.Find(Schema) is not null && extension.Get(Schema) is { } moved)
        {
            yield return new(id, OperationKind.Alter, $"ALTER EXTENSION {name} SET SCHEMA {SqlIdentifier.Quote(moved.Name.Name)}", ExtensionMessages.PlanMoveExtension(id, moved)) { ConcernsWholeDatabase = true };
        }

        if (difference.Find(ElementProperty.Comment) is not null || (difference.Kind == DifferenceKind.Create && extension.Get(SchemaKind.HasOwnComment)))
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON EXTENSION {name} IS {SqlLiteral.Quote(extension.Comment)}", ExtensionMessages.PlanCommentExtension(id));
        }
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var span = statement.GetNameSpanAfter("EXTENSION");
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(new(KindId, new(comment.Object.String.Sval)), span).Set(SchemaKind.HasOwnComment, true).Comment = comment.Comment;
            return;
        }

        var create = (CreateExtensionStmt)statement.Statement;
        var options = StatementOptions.Read(create.Options, statement, context);
        context.Define(IdOf(create.Extname), span)
            .Set(Schema, options.TryGetValue("schema", out var schema) ? SchemaKind.IdOf(schema.Arg.String.Sval) : null)
            .Set(Version, options.GetValueOrDefault("new_version")?.Arg.String.Sval)
            .Set(InstallsRequired, options.ContainsKey("cascade"));
    }

    /// <inheritdoc />
    public IEnumerable<ICatalog> GetCatalogs(ImmutableArray<Element> elements, ProjectOptions options, KindServices services)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(services);
        var extensions = services.Get<ReferencedExtensions>();
        var schemas = elements.DistinctBy(element => element.Id.Name.Name).ToDictionary(element => element.Id.Name.Name, element => SchemaOf(element.Id, element.Get(Schema), element.Get(InstallsRequired), options, extensions));

        // CASCADE installs what the scripts do not.
        var queue = new Queue<(string Name, ElementId? Schema)>(elements.Where(element => element.Get(InstallsRequired))
            .Select(element => (element.Id.Name.Name, element.Get(Schema))));
        while (queue.TryDequeue(out var extension))
        {
            foreach (var required in extensions.Find(extension.Name)?.Info.Requires ?? [])
            {
                if (schemas.TryAdd(required, SchemaOf(IdOf(required), extension.Schema, isCascade: true, options, extensions)))
                {
                    queue.Enqueue((required, extension.Schema));
                }
            }
        }

        // The catalog of a new database already has the default one.
        return schemas.Where(extension => extension.Key != CatalogPacks.DefaultExtension).Select(extension =>
            extensions.Find(extension.Key)?.Load(extension.Value, schemas) ?? (ICatalog)UnknownCatalog.ForExtension(extension.Key));
    }

    /// <inheritdoc />
    public IEnumerable<ElementBuilder> GetImplicitElements(Element element, NamingContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services.Get<ReferencedExtensions>().Find(element.Id.Name.Name)?.Info is not { } pack)
        {
            yield break;
        }

        // PostgreSQL creates the schema that an extension insists on.
        if (pack.FixedSchema is { } schema && context.Services.Get<ICatalog>().Contains(CatalogNameKind.Schema, new(schema)) == false)
        {
            yield return new(SchemaKind.IdOf(schema)) { ImpliedBy = element.Id };
        }

        if (element.Get(InstallsRequired))
        {
            foreach (var required in pack.Requires.Where(required => required != CatalogPacks.DefaultExtension))
            {
                yield return new ElementBuilder(IdOf(required)) { ImpliedBy = element.Id }.Set(Schema, element.Get(Schema)).Set(InstallsRequired, true);
            }
        }
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var extensions = context.Services.Get<ReferencedExtensions>();
        var written = element.Get(Schema)?.Name.Name;
        var schema = SchemaOf(element.Id, element.Get(Schema), element.Get(InstallsRequired), context.Options, extensions);
        if (written is not null && written != schema)
        {
            // PostgreSQL looks for it even when it ends up in another one.
            SchemaMembership.AddDependency(element, written, context);
        }

        element.Set(Schema, SchemaKind.IdOf(schema));
        SchemaMembership.AddDependency(element, schema, context);

        foreach (var required in extensions.Find(element.Id.Name.Name)?.Info.Requires ?? [])
        {
            var id = IdOf(required);
            if (context.Symbols.Find(id) is { } found)
            {
                if (!IsImpliedBy(found, element.Id, context.Symbols))
                {
                    context.AddDependency(element.Id, id, location: element.Origin);
                }
            }
            else if (required != CatalogPacks.DefaultExtension)
            {
                context.Diagnostics.Add(new(MissingRequirement, element.Origin, ExtensionMessages.PGDT3003(element.Id, id)));
            }
        }
    }

    /// <inheritdoc />
    public void Validate(Element element, ValidationContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        if (context.Services.Get<ReferencedExtensions>().Find(element.Id.Name.Name)?.Info is not { } pack)
        {
            context.Diagnostics.Add(new(NotReferenced, element.Origin, ExtensionMessages.PGDT3001(element.Id)));
            return;
        }

        if (element.Get(Version) is { } version && pack.ExtensionVersion is { } known && version != known)
        {
            context.Diagnostics.Add(new(OtherVersion, element.Origin, ExtensionMessages.PGDT3002(element.Id, known, version)));
        }

        if (pack.FixedSchema is { } schema && !SchemaKind.IdOf(schema).Equals(element.Get(Schema)))
        {
            context.Diagnostics.Add(new(WrongSchema, element.Origin, ExtensionMessages.PGDT3004(element.Id, SchemaKind.IdOf(schema))));
        }
    }

    /// <summary>With <c>CASCADE</c>, an extension that has its own schema ignores the one that is written.</summary>
    private static string SchemaOf(ElementId id, ElementId? written, bool isCascade, ProjectOptions options, ReferencedExtensions extensions)
    {
        var fixedSchema = extensions.Find(id.Name.Name)?.Info.FixedSchema;
        return (isCascade ? fixedSchema : null) ?? written?.Name.Name ?? fixedSchema ?? options.DefaultSchema;
    }

    private static bool IsImpliedBy(Element element, ElementId source, SymbolTable symbols)
    {
        for (var current = element; current?.ImpliedBy is { } origin; current = symbols.Find(origin))
        {
            if (origin.Equals(source))
            {
                return true;
            }
        }

        return false;
    }
}
