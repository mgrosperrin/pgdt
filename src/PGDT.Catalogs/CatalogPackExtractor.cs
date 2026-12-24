using System.Collections.Immutable;
using System.Data.Common;
using System.Globalization;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs;

/// <summary>Makes a pack from a live server.</summary>
/// <remarks>
/// The database must be new: everything in the system schemas goes into the pack of PostgreSQL itself. For an
/// extension, it must be installed there, in any schema. The result does not depend on that schema, nor on the settings
/// or the locales of the server.
/// </remarks>
public static class CatalogPackExtractor
{
    // Objects with an oid from here on come from initdb or later, such as the collations of the operating system.
    private const int FirstOidOfInitdb = 12000;

    // What belongs to each extension: its members, and what exists because of them, such as the array of a type.
    private const string Members = """
        WITH RECURSIVE member (class, object, extension) AS (
            SELECT classid, objid, refobjid FROM pg_catalog.pg_depend
            WHERE refclassid = 'pg_catalog.pg_extension'::regclass AND deptype = 'e'
            UNION
            SELECT d.classid, d.objid, m.extension FROM pg_catalog.pg_depend d
            JOIN member m ON d.refclassid = m.class AND d.refobjid = m.object
            WHERE d.deptype = 'i' AND d.classid <> 'pg_catalog.pg_rewrite'::regclass
        )
        """;

    /// <summary>Reads PostgreSQL itself.</summary>
    public static Task<CatalogPack> ExtractPostgreSqlAsync(DbConnection connection, CancellationToken cancellationToken = default) =>
        new Reader(connection, null, cancellationToken).ReadAsync();

    /// <summary>Reads an extension that is installed in the database.</summary>
    /// <exception cref="ArgumentException">The extension is not installed.</exception>
    public static Task<CatalogPack> ExtractExtensionAsync(DbConnection connection, string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        return new Reader(connection, name, cancellationToken).ReadAsync();
    }

    private sealed record InstalledExtension(string Name, string Schema, string Version, bool IsRelocatable, string? FixedSchema,
        ImmutableArray<string> Requires, ImmutableArray<string> Versions);

    private sealed class Reader(DbConnection connection, string? extension, CancellationToken cancellationToken)
    {
        private readonly Dictionary<long, InstalledExtension> _extensions = [];
        private readonly Dictionary<long, QualifiedName> _types = [];

        public async Task<CatalogPack> ReadAsync()
        {
            // The same snapshot for all queries, and no name found through the search path of the user.
            await using var transaction = await connection.BeginTransactionAsync(System.Data.IsolationLevel.RepeatableRead, cancellationToken);
            await ExecuteAsync("SET TRANSACTION READ ONLY");
            await ExecuteAsync("SET LOCAL search_path = pg_catalog");

            foreach (var item in await QueryAsync(
                """
                SELECT e.oid::bigint, e.extname, n.nspname, e.extversion, e.extrelocatable, v.schema, coalesce(v.requires, '{}')::text[],
                       ARRAY(SELECT a.version FROM pg_catalog.pg_available_extension_versions a WHERE a.name = e.extname)
                FROM pg_catalog.pg_extension e
                JOIN pg_catalog.pg_namespace n ON n.oid = e.extnamespace
                LEFT JOIN pg_catalog.pg_available_extension_versions v ON v.name = e.extname AND v.version = e.extversion
                """,
                row => (Oid: row.GetInt64(0), Extension: new InstalledExtension(
                    row.GetString(1), row.GetString(2), row.GetString(3), row.GetBoolean(4), Text(row, 5), [.. row.GetFieldValue<string[]>(6)],
                    [.. row.GetFieldValue<string[]>(7)]))))
            {
                _extensions.Add(item.Oid, item.Extension);
            }

            var installed = extension is null ? null : _extensions.Values.FirstOrDefault(item => item.Name == extension)
                ?? throw new ArgumentException($"The extension {extension} is not installed in this database.");

            foreach (var (oid, name) in await QueryAsync(
                $"""
                {Members}
                SELECT t.oid::bigint, n.nspname, t.typname, m.extension::bigint
                FROM pg_catalog.pg_type t
                JOIN pg_catalog.pg_namespace n ON n.oid = t.typnamespace
                LEFT JOIN member m ON m.class = 'pg_catalog.pg_type'::regclass AND m.object = t.oid
                """,
                row => (row.GetInt64(0), Name(row, 1))))
            {
                _types.Add(oid, name);
            }

            var version = (await QueryAsync("SELECT pg_catalog.current_setting('server_version_num')::int", row => row.GetInt32(0)))[0];
            var content = new CatalogPackContent
            {
                Info = new()
                {
                    PostgresVersion = version / 10000,
                    ServerVersion = string.Create(CultureInfo.InvariantCulture, $"{version / 10000}.{version % 10000}"),
                    Extension = installed?.Name,
                    ExtensionVersion = installed?.Version,
                    AvailableVersions = [.. (installed?.Versions ?? []).Order(StringComparer.Ordinal)],
                    FixedSchema = installed?.FixedSchema,
                    IsRelocatable = installed?.IsRelocatable ?? false,
                    Requires = [.. (installed?.Requires ?? []).Order(StringComparer.Ordinal)],
                },
                Types = await ReadTypesAsync(),
                Routines = await ReadRoutinesAsync(),
                Operators = await ReadOperatorsAsync(),
                Casts = await ReadCastsAsync(),
                Relations = await ReadRelationsAsync(),
                OperatorClasses = await ReadOperatorClassesAsync(),
                Names = await ReadNamesAsync(),
            };
            await transaction.RollbackAsync(cancellationToken);
            return new(content);
        }

        // A type that CatalogPack finds from its relation is left out.
        private Task<ImmutableArray<CatalogType>> ReadTypesAsync() => SelectAsync(
            "pg_type", "typnamespace",
            """
            t.typtype::text, t.typcategory::text, t.typispreferred, t.typelem::bigint, t.typbasetype::bigint, t.typarray::bigint,
            r.rngsubtype::bigint, mr.rngtypid::bigint, EXISTS (SELECT FROM pg_catalog.pg_type e WHERE e.typarray = t.oid),
            i.provolatile::text, o.provolatile::text
            """,
            """
            LEFT JOIN pg_catalog.pg_range r ON r.rngtypid = t.oid
            LEFT JOIN pg_catalog.pg_range mr ON mr.rngmultitypid = t.oid
            LEFT JOIN pg_catalog.pg_type e ON e.typarray = t.oid
            LEFT JOIN pg_catalog.pg_proc i ON i.oid = t.typinput AND t.typtype = 'b' AND e.oid IS NULL
            LEFT JOIN pg_catalog.pg_proc o ON o.oid = t.typoutput AND t.typtype = 'b' AND e.oid IS NULL
            LEFT JOIN pg_catalog.pg_class c ON c.oid = coalesce(nullif(t.typrelid, 0), e.typrelid)
            """,
            "t.typisdefined AND (c.oid IS NULL OR c.relnamespace <> t.typnamespace OR t.typname <> CASE WHEN t.typrelid = 0 THEN '_' ELSE '' END || c.relname)",
            row => new CatalogType
            {
                Name = Name(row, 0),
                Kind = row.GetBoolean(11) ? CatalogTypeKind.Array : row.GetString(3) switch
                {
                    "c" => CatalogTypeKind.Composite,
                    "d" => CatalogTypeKind.Domain,
                    "e" => CatalogTypeKind.Enum,
                    "p" => CatalogTypeKind.Pseudo,
                    "r" => CatalogTypeKind.Range,
                    "m" => CatalogTypeKind.Multirange,
                    _ => CatalogTypeKind.Base,
                },
                Category = row.GetString(4)[0],
                IsPreferred = row.GetBoolean(5),
                Element = Type(row, 6) ?? Type(row, 9) ?? Type(row, 10),
                Base = Type(row, 7),
                Array = Type(row, 8),
                InputVolatility = Volatility(row, 12),
                OutputVolatility = Volatility(row, 13),
            });

        private Task<ImmutableArray<CatalogRoutine>> ReadRoutinesAsync() => SelectAsync(
            "pg_proc", "pronamespace",
            """
            t.prokind::text, coalesce(t.proallargtypes, t.proargtypes::oid[])::bigint[], coalesce(t.proargmodes, '{}')::text[],
            coalesce(t.proargnames, '{}')::text[], t.pronargdefaults::int, t.prorettype::bigint, t.proretset, t.provolatile::text,
            t.proisstrict, t.proparallel::text, CASE WHEN a.aggkind <> 'n' THEN a.aggnumdirectargs::int END
            """,
            "LEFT JOIN pg_catalog.pg_aggregate a ON a.aggfnoid = t.oid",
            "true",
            row =>
            {
                var kind = row.GetString(3) switch
                {
                    "p" => CatalogRoutineKind.Procedure,
                    "a" => CatalogRoutineKind.Aggregate,
                    "w" => CatalogRoutineKind.Window,
                    _ => CatalogRoutineKind.Function,
                };
                var (types, modes, names) = (row.GetFieldValue<long[]>(4), row.GetFieldValue<string[]>(5), row.GetFieldValue<string[]>(6));
                var returns = _types[row.GetInt64(8)];
                return new CatalogRoutine
                {
                    Name = Name(row, 0),
                    Kind = kind,
                    Arguments = [.. types.Select((type, index) => new CatalogArgument
                    {
                        Type = _types[type],
                        Name = index < names.Length && names[index].Length > 0 ? names[index] : null,
                        Mode = index >= modes.Length ? CatalogArgumentMode.In : modes[index] switch
                        {
                            "o" => CatalogArgumentMode.Out,
                            "b" => CatalogArgumentMode.InOut,
                            "v" => CatalogArgumentMode.Variadic,
                            "t" => CatalogArgumentMode.Table,
                            _ => CatalogArgumentMode.In,
                        },
                    })],
                    DefaultCount = row.GetInt32(7),
                    Returns = kind == CatalogRoutineKind.Procedure && returns.Name == "void" ? null : returns,
                    ReturnsSet = row.GetBoolean(9),
                    Volatility = Volatility(row, 10),
                    IsStrict = row.GetBoolean(11),
                    Parallel = row.GetString(12) switch
                    {
                        "s" => CatalogParallelSafety.Safe,
                        "r" => CatalogParallelSafety.Restricted,
                        _ => CatalogParallelSafety.Unsafe,
                    },
                    DirectArgumentCount = row.IsDBNull(13) ? null : row.GetInt32(13),
                };
            });

        private Task<ImmutableArray<CatalogOperator>> ReadOperatorsAsync() => SelectAsync(
            "pg_operator", "oprnamespace", "t.oprleft::bigint, t.oprright::bigint, t.oprresult::bigint, p.provolatile::text",
            "LEFT JOIN pg_catalog.pg_proc p ON p.oid = t.oprcode", "t.oprresult <> 0",
            row => new CatalogOperator
            {
                Name = Name(row, 0),
                Left = Type(row, 3),
                Right = _types[row.GetInt64(4)],
                Result = _types[row.GetInt64(5)],
                Volatility = Volatility(row, 6),
            });

        private Task<ImmutableArray<CatalogCast>> ReadCastsAsync() => SelectAsync(
            "pg_cast", null,
            """
            t.castsource::bigint, t.casttarget::bigint, t.castcontext::text,
            CASE t.castmethod WHEN 'f' THEN f.provolatile::text WHEN 'i' THEN greatest(o.provolatile::text, i.provolatile::text) END
            """,
            """
            LEFT JOIN pg_catalog.pg_proc f ON f.oid = t.castfunc
            JOIN pg_catalog.pg_type cs ON cs.oid = t.castsource
            JOIN pg_catalog.pg_proc o ON o.oid = cs.typoutput
            JOIN pg_catalog.pg_type ct ON ct.oid = t.casttarget
            JOIN pg_catalog.pg_proc i ON i.oid = ct.typinput
            """,
            "true",
            row => new CatalogCast
            {
                Source = _types[row.GetInt64(3)],
                Target = _types[row.GetInt64(4)],
                Context = row.GetString(5) switch
                {
                    "i" => CatalogCastContext.Implicit,
                    "a" => CatalogCastContext.Assignment,
                    _ => CatalogCastContext.Explicit,
                },
                Volatility = Volatility(row, 6),
            });

        private async Task<ImmutableArray<CatalogRelation>> ReadRelationsAsync()
        {
            var columns = (await SelectAsync(
                "pg_class", "relnamespace", "t.oid::bigint, a.attname, a.atttypid::bigint, a.attnotnull, a.attnum::int",
                "JOIN pg_catalog.pg_attribute a ON a.attrelid = t.oid AND a.attnum > 0 AND NOT a.attisdropped", "t.relkind NOT IN ('i', 'I')",
                row => (
                    Relation: row.GetInt64(3),
                    Number: row.GetInt32(7),
                    Column: new CatalogColumn { Name = row.GetString(4), Type = _types[row.GetInt64(5)], IsNotNull = row.GetBoolean(6) })))
                .ToLookup(item => item.Relation);
            return await SelectAsync(
                "pg_class", "relnamespace", "t.oid::bigint, t.relkind::text", "", "t.relkind IN ('r', 'p', 'f', 'v', 'm', 'c', 'S', 'i', 'I')",
                row => new CatalogRelation
                {
                    Name = Name(row, 0),
                    Kind = row.GetString(4) switch
                    {
                        "v" or "m" => CatalogRelationKind.View,
                        "c" => CatalogRelationKind.CompositeType,
                        "S" => CatalogRelationKind.Sequence,
                        "i" or "I" => CatalogRelationKind.Index,
                        _ => CatalogRelationKind.Table,
                    },
                    Columns = [.. columns[row.GetInt64(3)].OrderBy(item => item.Number).Select(item => item.Column)],
                });
        }

        private Task<ImmutableArray<CatalogOperatorClass>> ReadOperatorClassesAsync() => SelectAsync(
            "pg_opclass", "opcnamespace", "a.amname, t.opcintype::bigint, t.opcdefault", "JOIN pg_catalog.pg_am a ON a.oid = t.opcmethod", "true",
            row => new CatalogOperatorClass
            {
                Name = Name(row, 0),
                AccessMethod = row.GetString(3),
                Type = _types[row.GetInt64(4)],
                IsDefault = row.GetBoolean(5),
            });

        private async Task<ImmutableSortedDictionary<CatalogNameKind, ImmutableArray<QualifiedName>>> ReadNamesAsync()
        {
            var names = ImmutableSortedDictionary.CreateBuilder<CatalogNameKind, ImmutableArray<QualifiedName>>();
            await AddAsync(CatalogNameKind.Schema, "pg_namespace", null, "nspname", extension is null ? "t.nspname IN ('pg_catalog', 'information_schema', 'pg_toast', 'public')" : "true");
            await AddAsync(CatalogNameKind.Collation, "pg_collation", "collnamespace", "collname", extension is null ? Builtin : "true");
            await AddAsync(CatalogNameKind.OperatorFamily, "pg_opfamily", "opfnamespace", "opfname", "true");
            await AddAsync(CatalogNameKind.IndexAccessMethod, "pg_am", null, "amname", "t.amtype = 'i'");
            await AddAsync(CatalogNameKind.TableAccessMethod, "pg_am", null, "amname", "t.amtype = 't'");
            await AddAsync(CatalogNameKind.Language, "pg_language", null, "lanname", "true");
            await AddAsync(CatalogNameKind.TextSearchConfiguration, "pg_ts_config", "cfgnamespace", "cfgname", "true");
            await AddAsync(CatalogNameKind.TextSearchDictionary, "pg_ts_dict", "dictnamespace", "dictname", "true");
            await AddAsync(CatalogNameKind.TextSearchParser, "pg_ts_parser", "prsnamespace", "prsname", "true");
            await AddAsync(CatalogNameKind.TextSearchTemplate, "pg_ts_template", "tmplnamespace", "tmplname", "true");
            await AddAsync(CatalogNameKind.ForeignDataWrapper, "pg_foreign_data_wrapper", null, "fdwname", "true");
            if (extension is null)
            {
                await AddAsync(CatalogNameKind.Role, "pg_authid", null, "rolname", $"{Builtin} AND t.rolname LIKE 'pg\\_%'", "pg_roles");
                await AddAsync(CatalogNameKind.Tablespace, "pg_tablespace", null, "spcname", "t.spcname LIKE 'pg\\_%'");

                // Some parameters are hidden, and some old names still work.
                Add(CatalogNameKind.Parameter, await QueryAsync(
                    """
                    SELECT name FROM pg_catalog.pg_settings WHERE name NOT LIKE '%.%'
                    UNION
                    SELECT name FROM unnest(ARRAY['is_superuser', 'role', 'seed', 'session_authorization',
                        'force_parallel_mode', 'sort_mem', 'ssl_ecdh_curve', 'vacuum_mem']) name
                    WHERE pg_catalog.current_setting(name, true) IS NOT NULL
                    """,
                    row => Unqualified(row.GetString(0).ToLowerInvariant())));
            }

            return names.ToImmutable();

            async Task AddAsync(CatalogNameKind kind, string catalog, string? schemaColumn, string nameColumn, string filter, string? view = null) =>
                Add(kind, await SelectAsync(
                    catalog, schemaColumn, $"t.{nameColumn}", "", filter, row => schemaColumn is null ? Unqualified(row.GetString(3)) : Name(row, 0), nameColumn, view));

            void Add(CatalogNameKind kind, IEnumerable<QualifiedName> found)
            {
                ImmutableArray<QualifiedName> sorted = [.. found.Distinct().Order()];
                if (!sorted.IsEmpty)
                {
                    names.Add(kind, sorted);
                }
            }
        }

        private static string Builtin => string.Create(CultureInfo.InvariantCulture, $"t.oid < {FirstOidOfInitdb}");

        /// <summary>
        /// The rows of a system catalog, called <c>t</c>, that belong to what is read. The first columns are the schema,
        /// the name and the extension.
        /// </summary>
        private async Task<ImmutableArray<T>> SelectAsync<T>(
            string catalog, string? schemaColumn, string columns, string joins, string filter, Func<DbDataReader, T> read, string? nameColumn = null, string? view = null)
        {
            nameColumn ??= catalog switch
            {
                "pg_type" => "typname",
                "pg_proc" => "proname",
                "pg_operator" => "oprname",
                "pg_class" => "relname",
                "pg_opclass" => "opcname",
                _ => null,
            };
            var scope = extension is not null ? "me.extname = @extension"
                : schemaColumn is not null ? "n.nspname IN ('pg_catalog', 'information_schema')"
                : "true";
            return [.. await QueryAsync(
                $"""
                {Members}
                SELECT {(schemaColumn is null ? "'pg_catalog'" : "n.nspname")}, {(nameColumn is null ? "''" : "t." + nameColumn)}, m.extension::bigint, {columns}
                FROM pg_catalog.{view ?? catalog} t
                {(schemaColumn is null ? "" : $"JOIN pg_catalog.pg_namespace n ON n.oid = t.{schemaColumn}")}
                LEFT JOIN member m ON m.class = 'pg_catalog.{catalog}'::regclass AND m.object = t.oid
                LEFT JOIN pg_catalog.pg_extension me ON me.oid = m.extension
                {joins}
                WHERE {scope} AND {filter}
                """,
                read)];
        }

        /// <summary>The name in three columns: schema, name, extension that owns the object.</summary>
        private QualifiedName Name(DbDataReader row, int column)
        {
            var schema = row.GetString(column);
            if (!row.IsDBNull(column + 2) && _extensions[row.GetInt64(column + 2)] is var owner
                && owner.Schema == schema && owner.FixedSchema is null && schema != CatalogPack.SystemSchema)
            {
                schema = CatalogPackFormat.OwnSchema + (owner.Name == extension ? "" : owner.Name);
            }

            return new(schema, row.GetString(column + 1));
        }

        private static CatalogVolatility Volatility(DbDataReader row, int column) => Text(row, column) switch
        {
            null or "i" => CatalogVolatility.Immutable,
            "s" => CatalogVolatility.Stable,
            _ => CatalogVolatility.Volatile,
        };

        private QualifiedName? Type(DbDataReader row, int column) =>
            row.IsDBNull(column) || row.GetInt64(column) == 0 ? null : _types[row.GetInt64(column)];

        private static QualifiedName Unqualified(string name) => new(CatalogPack.SystemSchema, name);

        private static string? Text(DbDataReader row, int column) => row.IsDBNull(column) ? null : row.GetString(column);

        private async Task ExecuteAsync(string sql)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        private async Task<List<T>> QueryAsync<T>(string sql, Func<DbDataReader, T> read)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            if (sql.Contains("@extension", StringComparison.Ordinal))
            {
                var parameter = command.CreateParameter();
                parameter.ParameterName = "extension";
                parameter.Value = extension;
                command.Parameters.Add(parameter);
            }

            var rows = new List<T>();
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add(read(reader));
            }

            return rows;
        }
    }
}
