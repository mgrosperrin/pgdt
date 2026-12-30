using System.Collections.Immutable;
using System.Data;
using System.Data.Common;
using System.Globalization;
using Npgsql;
using NpgsqlTypes;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;

namespace PGDT.Database;

/// <summary>What to read.</summary>
/// <param name="Schemas">Only the objects of these schemas; empty: of all of them.</param>
/// <param name="ExcludedSchemas">Not the objects of these schemas.</param>
public sealed record DatabaseReadOptions(ImmutableArray<string> Schemas, ImmutableArray<string> ExcludedSchemas)
{
    /// <summary>The whole database.</summary>
    public static DatabaseReadOptions All { get; } = new([], []);
}

/// <summary>The structure of a database at one moment.</summary>
/// <param name="Model">Its elements and their dependencies.</param>
/// <param name="PostgresVersion">The major version of the server.</param>
/// <param name="ServerVersion">Its full version.</param>
public sealed record DatabaseSnapshot(Model Model, int PostgresVersion, string ServerVersion);

/// <summary>
/// Reads the structure of a database. Everything comes from one snapshot, in a transaction that cannot write, with a
/// number of queries that does not depend on the number of objects (docs/agents/database-reader.md).
/// </summary>
public static class DatabaseReader
{
    /// <summary>PGDT0011: a version of PostgreSQL that PGDT does not know.</summary>
    public static readonly DiagnosticDescriptor UnsupportedServer = new("PGDT0011", DiagnosticSeverity.Error);

    /// <summary>PGDT0012: the server refused or stopped a query.</summary>
    public static readonly DiagnosticDescriptor CannotRead = new("PGDT0012", DiagnosticSeverity.Error);

    /// <summary>PGDT0013: a schema to read that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownSchema = new("PGDT0013", DiagnosticSeverity.Error);

    /// <summary>PGDT0014: objects that no element kind reads.</summary>
    public static readonly DiagnosticDescriptor UnreadObjects = new("PGDT0014", DiagnosticSeverity.Warning);

    /// <summary>Reads a database.</summary>
    /// <param name="database">Where it is.</param>
    /// <param name="kinds">The element kinds to read.</param>
    /// <param name="options">What to read.</param>
    /// <param name="diagnostics">Where to report what is wrong, and what the Model does not have.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    /// <returns><see langword="null"/> after an error.</returns>
    public static async Task<DatabaseSnapshot?> ReadAsync(
        DatabaseConnection database, ElementKindRegistry kinds, DatabaseReadOptions options, DiagnosticBag diagnostics, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(diagnostics);
        await using var connection = await database.OpenAsync(diagnostics, cancellationToken);
        if (connection is null)
        {
            return null;
        }

        try
        {
            var version = connection.PostgreSqlVersion;
            if (version.Major is < ProjectOptions.MinimumPostgresVersion or > ProjectOptions.MaximumPostgresVersion)
            {
                diagnostics.Add(new(UnsupportedServer, null, DatabaseMessages.PGDT0011(database.Description, version.ToString())));
                return null;
            }

            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var model = await new Reading(connection, version.Major, kinds, diagnostics, cancellationToken).ReadAsync(options, database.StatementTimeout);
            return model is null ? null : new(model, version.Major, version.ToString());
        }
        catch (Exception exception) when (!cancellationToken.IsCancellationRequested && DatabaseConnection.IsFailure(exception))
        {
            diagnostics.Add(database.Failure(exception));
            return null;
        }
    }

    private sealed class Reading(NpgsqlConnection connection, int version, ElementKindRegistry kinds, DiagnosticBag diagnostics, CancellationToken cancellationToken)
    {
        // The first oid of objects that a new database does not have.
        private const string FirstUserOid = "16384";

        // Objects that have no schema. A range type has a cast of its own, which is a part of it. A role without rights can read all of these.
        private const string ObjectsWithoutSchema = $"""
            SELECT 'pg_catalog.pg_publication'::pg_catalog.regclass, oid FROM pg_catalog.pg_publication
            UNION ALL SELECT 'pg_catalog.pg_event_trigger'::pg_catalog.regclass, oid FROM pg_catalog.pg_event_trigger
            UNION ALL SELECT 'pg_catalog.pg_foreign_data_wrapper'::pg_catalog.regclass, oid FROM pg_catalog.pg_foreign_data_wrapper
            UNION ALL SELECT 'pg_catalog.pg_foreign_server'::pg_catalog.regclass, oid FROM pg_catalog.pg_foreign_server
            UNION ALL SELECT 'pg_catalog.pg_user_mapping'::pg_catalog.regclass, umid FROM pg_catalog.pg_user_mappings
            UNION ALL SELECT 'pg_catalog.pg_default_acl'::pg_catalog.regclass, oid FROM pg_catalog.pg_default_acl WHERE defaclnamespace = 0
            UNION ALL SELECT 'pg_catalog.pg_cast'::pg_catalog.regclass, c.oid FROM pg_catalog.pg_cast c WHERE c.oid >= {FirstUserOid}
                AND NOT EXISTS (SELECT FROM pg_catalog.pg_depend d WHERE d.classid = 'pg_catalog.pg_cast'::pg_catalog.regclass AND d.objid = c.oid AND d.deptype = 'i')
            UNION ALL SELECT 'pg_catalog.pg_transform'::pg_catalog.regclass, oid FROM pg_catalog.pg_transform
            UNION ALL SELECT 'pg_catalog.pg_language'::pg_catalog.regclass, oid FROM pg_catalog.pg_language WHERE oid >= {FirstUserOid}
            UNION ALL SELECT 'pg_catalog.pg_am'::pg_catalog.regclass, oid FROM pg_catalog.pg_am WHERE oid >= {FirstUserOid}
            UNION ALL SELECT 'pg_catalog.pg_subscription'::pg_catalog.regclass, s.oid
            FROM pg_catalog.pg_subscription s JOIN pg_catalog.pg_database d ON d.oid = s.subdbid AND d.datname = pg_catalog.current_database()
            """;

        // The oid of pg_namespace, the same everywhere.
        private const uint SchemaCatalog = 2615;
        private const uint RelationCatalog = 1259;
        private const uint ConstraintCatalog = 2606;
        private const uint TriggerCatalog = 2620;
        private const uint PolicyCatalog = 3256;

        private readonly Dictionary<CatalogAddress, CatalogAddress> _owners = [];
        private readonly ModelBuilder _builder = new();

        public async Task<Model?> ReadAsync(DatabaseReadOptions options, TimeSpan timeout)
        {
            var limit = ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture);
            List<(uint Oid, string Name)> schemas = [];
            await RunAsync(
            [
                (Command("SET TRANSACTION READ ONLY"), null),

                (Command($"SET LOCAL statement_timeout = {limit}"), null),

                // Names in the text of expressions then have their schema, whatever the settings of the database.
                (Command("SET LOCAL search_path = ''"), null),

                // The schemas of temporary objects also start with pg_.
                (Command("""
                    SELECT oid, nspname FROM pg_catalog.pg_namespace
                    WHERE NOT pg_catalog.starts_with(nspname::text, 'pg_') AND nspname <> 'information_schema'
                    """), row => schemas.Add((row.GetFieldValue<uint>(0), row.GetString(1)))),
                (Command("SELECT classid, objid, refclassid, refobjid FROM pg_catalog.pg_depend WHERE deptype = 'e'"),
                    row => _owners[Address(row, 0)] = Address(row, 2)),
            ]);

            // A mistake in a name would give an empty Model, which looks like a database to fill.
            string[] unknown = [.. options.Schemas.Concat(options.ExcludedSchemas).Except(schemas.Select(schema => schema.Name))];
            if (unknown.Length > 0)
            {
                diagnostics.AddRange(unknown.Select(name => new Diagnostic(UnknownSchema, null, DatabaseMessages.PGDT0013(name))));
                return null;
            }

            var members = _owners.Keys.ToHashSet();
            var selected = schemas
                .Where(schema => (options.Schemas.IsEmpty || options.Schemas.Contains(schema.Name)) && !options.ExcludedSchemas.Contains(schema.Name))
                .Select(schema => schema.Oid)
                .ToArray();
            var context = new CatalogReadContext(version, _builder);
            List<(CatalogAddress Dependent, CatalogAddress DependsOn, char Type)> edges = [];
            List<CatalogAddress> others = [];
            HashSet<CatalogAddress> derived = [];
            await RunAsync(
            [
                .. Order(kinds).SelectMany(reader => reader.Queries).Where(query => query.AppliesTo(version))
                    .Select(query => (
                        Command(query.Sql, new NpgsqlParameter<uint[]> { TypedValue = selected, NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Oid }),
                        (Action<DbDataReader>?)(row =>
                        {
                            if (!members.Contains(Address(row, 0)))
                            {
                                query.ReadRow(row, context);
                            }
                        }))),
                (Command($"""
                    -- The query of a view makes its columns: what they need, the view needs.
                    SELECT d.classid, d.objid, d.refclassid, d.refobjid, CASE WHEN c.relkind IN ('v', 'm') THEN 0 ELSE d.objsubid END, d.refobjsubid, d.deptype
                    FROM pg_catalog.pg_depend d
                    LEFT JOIN pg_catalog.pg_class c ON d.classid = 'pg_catalog.pg_class'::pg_catalog.regclass AND c.oid = d.objid AND d.objsubid > 0
                    WHERE d.deptype IN ('n', 'a', 'i') AND d.objid >= {FirstUserOid}
                    UNION ALL
                    SELECT 'pg_catalog.pg_attrdef'::pg_catalog.regclass, oid, 'pg_catalog.pg_class'::pg_catalog.regclass, adrelid, 0, adnum, 'i'
                    FROM pg_catalog.pg_attrdef
                    UNION ALL
                    -- Since PostgreSQL 18, a column that refuses NULL has a constraint.
                    SELECT 'pg_catalog.pg_constraint'::pg_catalog.regclass, oid, 'pg_catalog.pg_class'::pg_catalog.regclass, conrelid, 0, conkey[1], 'i'
                    FROM pg_catalog.pg_constraint WHERE contype = 'n' AND conrelid <> 0
                    UNION ALL
                    -- Since PostgreSQL 17, a domain too.
                    SELECT 'pg_catalog.pg_constraint'::pg_catalog.regclass, oid, 'pg_catalog.pg_type'::pg_catalog.regclass, contypid, 0, 0, 'i'
                    FROM pg_catalog.pg_constraint WHERE contype = 'n' AND contypid <> 0
                    UNION ALL
                    -- What a table gets from another one is a part of it. A foreign key also has a copy for each partition that it refers to.
                    SELECT 'pg_catalog.pg_constraint'::pg_catalog.regclass, c.oid,
                           CASE WHEN p.oid IS NULL THEN 'pg_catalog.pg_class' ELSE 'pg_catalog.pg_constraint' END::pg_catalog.regclass, coalesce(p.oid, c.conrelid), 0, 0, 'd'
                    FROM pg_catalog.pg_constraint c
                    LEFT JOIN pg_catalog.pg_constraint p ON p.oid = c.conparentid AND p.conrelid = c.conrelid
                    WHERE c.conrelid <> 0 AND (c.conparentid <> 0 OR c.coninhcount > 0)
                    UNION ALL
                    SELECT 'pg_catalog.pg_trigger'::pg_catalog.regclass, oid, 'pg_catalog.pg_class'::pg_catalog.regclass, tgrelid, 0, 0, 'd'
                    FROM pg_catalog.pg_trigger WHERE tgparentid <> 0 AND NOT tgisinternal
                    UNION ALL
                    SELECT 'pg_catalog.pg_class'::pg_catalog.regclass, i.indexrelid, 'pg_catalog.pg_class'::pg_catalog.regclass, i.indrelid, 0, 0, 'd'
                    FROM pg_catalog.pg_index i JOIN pg_catalog.pg_class c ON c.oid = i.indexrelid AND c.relispartition
                    """),
                    row =>
                    {
                        var (dependent, dependsOn) = (Address(row, 0) with { SubId = row.GetInt32(4) }, Address(row, 2) with { SubId = row.GetInt32(5) });
                        if (row.GetChar(6) is 'i' or 'd')
                        {
                            if (row.GetChar(6) == 'd')
                            {
                                derived.Add(dependent);
                            }

                            _owners.TryAdd(dependent, dependsOn);
                        }
                        else
                        {
                            edges.Add((dependent, dependsOn, row.GetChar(6)));
                        }
                    }),
                (Command(ObjectsWithoutSchema), row => others.Add(Address(row, 0))),
            ]);
            diagnostics.AddRange(context.Diagnostics.ToImmutable());

            // Someone who asks for a few schemas does not ask for the rest.
            var unread = others.Where(address => options.Schemas.IsEmpty && Find(address, context) is null && !members.Contains(address)).ToHashSet();
            var read = selected.ToHashSet();
            foreach (var (dependent, dependsOn, type) in edges)
            {
                if (derived.Contains(dependent with { SubId = 0 }))
                {
                    // The table that it comes from needs the same, and takes it along.
                    continue;
                }

                var (from, to) = (Find(dependent, context), Find(dependsOn, context));
                if (from is not null && to is not null && !context.IsPartOf(from, to))
                {
                    _builder.Add(new(from.Id, to.Id, type == 'a' ? DependencyKind.Automatic : DependencyKind.Normal, IsBreakable(dependent, dependsOn, type)));
                }
                else if (from is null && (dependsOn.ClassId == SchemaCatalog ? read.Contains(dependsOn.ObjectId) : type == 'a' && IsElement(dependsOn)))
                {
                    // It is in a schema, or only exists with an element, as an index does with its table.
                    unread.Add(dependent with { SubId = 0 });
                }
            }

            await ReportAsync(unread);
            return _builder.Build();

            // What a deployment adds at the end: a policy, a foreign key, a trigger with a referenced table, and the column that owns a sequence.
            static bool IsBreakable(CatalogAddress dependent, CatalogAddress dependsOn, char type) => dependent.ClassId switch
            {
                PolicyCatalog => true,
                ConstraintCatalog or TriggerCatalog => dependsOn.ClassId is RelationCatalog or ConstraintCatalog,
                RelationCatalog => type == 'a' && dependsOn is { ClassId: RelationCatalog, SubId: > 0 },
                _ => false,
            };

            bool IsElement(CatalogAddress address) => (context.Find(address) ?? context.Find(address with { SubId = 0 })) is not null;
        }

        /// <summary>
        /// The element of an object, or the one that it is a part of: the table of a row type, the view of a rule, the
        /// column of a default value, the extension of a member.
        /// </summary>
        private ElementBuilder? Find(CatalogAddress address, CatalogReadContext context)
        {
            // An owner has another class or an older oid, but a damaged catalog must not make this endless.
            for (var steps = 0; steps < 10; steps++)
            {
                if ((context.Find(address) ?? context.Find(address with { SubId = 0 })) is { } element)
                {
                    return element;
                }

                if (!_owners.TryGetValue(address, out var owner) && !_owners.TryGetValue(address with { SubId = 0 }, out owner))
                {
                    return null;
                }

                address = owner;
            }

            return null;
        }

        /// <summary>Says what the Model does not have, because nothing is ignored silently.</summary>
        private async Task ReportAsync(HashSet<CatalogAddress> unread)
        {
            if (unread.Count == 0)
            {
                return;
            }

            await RunAsync(
            [
                // This function does not see the snapshot: an object that is gone has no identity.
                (Command("""
                    SELECT i.type, pg_catalog.count(*), pg_catalog.min(i.identity COLLATE "C")
                    FROM ROWS FROM (pg_catalog.unnest($1), pg_catalog.unnest($2)) AS o (class, object),
                         pg_catalog.pg_identify_object(o.class, o.object, 0) AS i
                    WHERE i.identity IS NOT NULL GROUP BY i.type ORDER BY i.type COLLATE "C"
                    """,
                    Oids(unread.Select(address => address.ClassId)), Oids(unread.Select(address => address.ObjectId))),
                    row => diagnostics.Add(new(UnreadObjects, null, DatabaseMessages.PGDT0014(row.GetString(0), row.GetInt64(1), row.GetString(2))))),
            ]);

            static NpgsqlParameter Oids(IEnumerable<uint> oids) =>
                new NpgsqlParameter<uint[]> { TypedValue = [.. oids], NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Oid };
        }

        /// <summary>Runs commands in one round trip.</summary>
        private async Task RunAsync(IReadOnlyList<(NpgsqlBatchCommand Command, Action<DbDataReader>? ReadRow)> commands)
        {
            await using var batch = new NpgsqlBatch(connection);
            foreach (var (command, _) in commands)
            {
                batch.BatchCommands.Add(command);
            }

            await using var reader = await batch.ExecuteReaderAsync(cancellationToken);

            // A command that gives no rows, such as SET, has no result to go through.
            foreach (var readRow in commands.Select(item => item.ReadRow).OfType<Action<DbDataReader>>())
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    readRow(reader);
                }

                await reader.NextResultAsync(cancellationToken);
            }
        }

        private static NpgsqlBatchCommand Command(string sql, params ReadOnlySpan<NpgsqlParameter> parameters)
        {
            var command = new NpgsqlBatchCommand(sql);
            foreach (var parameter in parameters)
            {
                command.Parameters.Add(parameter);
            }

            return command;
        }

        /// <summary>Parents before their children, then facets.</summary>
        private static IEnumerable<ICatalogReader> Order(ElementKindRegistry kinds)
        {
            HashSet<string> done = [];
            List<ICatalogReader> readers = [];
            foreach (var kind in kinds.Kinds)
            {
                Visit(kind);
            }

            return readers.Concat(kinds.Facets.OfType<ICatalogReader>());

            void Visit(IElementKind kind)
            {
                if (done.Add(kind.Id))
                {
                    foreach (var parent in kind.ParentKinds)
                    {
                        Visit(kinds.Get(parent));
                    }

                    if (kind is ICatalogReader reader)
                    {
                        readers.Add(reader);
                    }
                }
            }
        }

        private static CatalogAddress Address(DbDataReader row, int column) => new(row.GetFieldValue<uint>(column), row.GetFieldValue<uint>(column + 1));
    }
}
