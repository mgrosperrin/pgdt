using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs.Tests;

[UnitTest]
public class CatalogPackTests
{
    private static readonly string[] Public = ["public"];

    public static TheoryData<int> Versions => [.. CatalogPacks.Versions];

    [Fact]
    public void Every_version_has_a_pack_and_the_extensions_of_the_official_image()
    {
        CatalogPacks.Versions.Should().Equal(15, 16, 17, 18, 19);
        CatalogPacks.Extensions(18).Should().Contain(["btree_gist", "citext", "hstore", "pg_trgm", "pgcrypto", "postgres_fdw", "uuid-ossp", "vector"]);
        foreach (var version in CatalogPacks.Versions)
        {
            CatalogPacks.PostgreSql(version).Info.PostgresVersion.Should().Be(version);
            foreach (var extension in CatalogPacks.Extensions(version))
            {
                CatalogPacks.Extension(version, extension)!.Info.Extension.Should().Be(extension);
            }
        }
    }

    [Theory, MemberData(nameof(Versions))]
    public void Types_have_their_kind_and_their_relations(int version)
    {
        var catalog = CatalogPacks.PostgreSql(version);

        Type("int4").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Base, Category = 'N', IsPreferred = false, Array = Name("_int4") });
        Type("text").IsPreferred.Should().BeTrue();
        Type("_int4").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Array, Element = Name("int4") });
        Type("int4range").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Range, Element = Name("int4") });
        Type("int4multirange").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Multirange, Element = Name("int4range") });
        Type("anyelement").Kind.Should().Be(CatalogTypeKind.Pseudo);
        Type("pg_class").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Composite, Array = Name("_pg_class") });
        Type("_pg_class").Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Array, Element = Name("pg_class") });
        catalog.FindTypes(new("information_schema", "sql_identifier")).Items.Single()
            .Should().BeEquivalentTo(new { Kind = CatalogTypeKind.Domain, Base = Name("name") });

        CatalogType Type(string name) => catalog.ResolveType(new(name), Public).Items.Should().ContainSingle().Subject;
    }

    [Theory, MemberData(nameof(Versions))]
    public void Routines_have_their_overloads_and_their_calls(int version)
    {
        var catalog = CatalogPacks.PostgreSql(version);

        Call("now", 0).Should().ContainSingle().Which.Should().BeEquivalentTo(new { Returns = Name("timestamptz"), Volatility = CatalogVolatility.Stable });
        Call("now", 1).Should().BeEmpty();
        Call("array_agg", 1).Should().HaveCount(2).And.OnlyContain(routine => routine.Kind == CatalogRoutineKind.Aggregate);
        Call("row_number", 0).Should().ContainSingle().Which.Kind.Should().Be(CatalogRoutineKind.Window);
        Call("concat", 0).Should().BeEmpty();
        Call("concat", 5).Should().ContainSingle();
        Call("make_interval", 0).Should().ContainSingle().Which.DefaultCount.Should().Be(7);
        Call("make_interval", 8).Should().BeEmpty();
        Call("percentile_cont", 2).Should().OnlyContain(routine => routine.DirectArgumentCount == 1);
        Call("lower", 1).Should().Contain(routine => routine.Returns!.Name == "text" && routine.IsStrict);
        var settings = Call("pg_show_all_settings", 0).Should().ContainSingle().Subject;
        settings.ReturnsSet.Should().BeTrue();
        settings.Arguments.Should().Contain(argument => argument.Name == "short_desc" && argument.Mode == CatalogArgumentMode.Out);

        IEnumerable<CatalogRoutine> Call(string name, int count) => catalog.ResolveRoutines(new(name), Public, count).Items;
    }

    [Theory, MemberData(nameof(Versions))]
    public void Operators_casts_relations_and_names_are_there(int version)
    {
        var catalog = CatalogPacks.PostgreSql(version);

        catalog.ResolveOperators(new("||"), Public).Items.Should().Contain(@operator => @operator.Left == Name("text") && @operator.Right == Name("anynonarray"));
        catalog.ResolveOperators(new("-"), Public).Items.Should().Contain(@operator => @operator.Left == null);
        catalog.FindCasts(Name("int4"), Name("regclass")).Items.Single().Context.Should().Be(CatalogCastContext.Implicit);
        catalog.FindCasts(Name("int8"), Name("int4")).Items.Single().Context.Should().Be(CatalogCastContext.Assignment);
        catalog.FindCasts(Name("int4"), Name("bool")).Items.Single().Context.Should().Be(CatalogCastContext.Explicit);
        catalog.FindCasts(Name("bool"), Name("date")).Should().BeEquivalentTo(new { IsFound = false, IsAbsent = false });

        var relation = catalog.ResolveRelation(new("pg_class"), Public).Items.Single();
        relation.Columns.Single(column => column.Name == "relname").Should().Be(new CatalogColumn { Name = "relname", Type = Name("name"), IsNotNull = true });
        relation.Columns[0].Name.Should().Be("oid");
        catalog.FindRelations(new("information_schema", "tables")).Items.Single().Kind.Should().Be(CatalogRelationKind.View);
        catalog.FindOperatorClasses(Name("int4_ops")).Items.Should().Contain(item => item.AccessMethod == "btree" && item.IsDefault)
            .And.Contain(item => item.AccessMethod == "hash");
        catalog.FindDefaultOperatorClass("btree", Name("text")).Items.Should().ContainSingle().Which.Name.Should().Be(Name("text_ops"));
        catalog.FindDefaultOperatorClass("btree", Name("varchar")).IsAbsent.Should().BeFalse();
        catalog.ResolveRelation(new("pg_class_oid_index"), Public).Items.Should().ContainSingle().Which.Kind.Should().Be(CatalogRelationKind.Index);
        catalog.ResolveType(new("pg_class_oid_index"), Public).IsAbsent.Should().BeTrue();
    }

    [Theory]
    [InlineData(CatalogNameKind.Schema, "information_schema", true)]
    [InlineData(CatalogNameKind.Schema, "public", true)]
    [InlineData(CatalogNameKind.Schema, "pg_temp", true)]
    [InlineData(CatalogNameKind.Schema, "app", false)]
    [InlineData(CatalogNameKind.Language, "plpgsql", true)]
    [InlineData(CatalogNameKind.Language, "plpython3u", false)]
    [InlineData(CatalogNameKind.IndexAccessMethod, "brin", true)]
    [InlineData(CatalogNameKind.TableAccessMethod, "heap", true)]
    [InlineData(CatalogNameKind.TableAccessMethod, "brin", false)]
    [InlineData(CatalogNameKind.Role, "pg_monitor", true)]
    [InlineData(CatalogNameKind.Role, "pg_unknown", false)]
    [InlineData(CatalogNameKind.Role, "alice", null)]
    [InlineData(CatalogNameKind.Tablespace, "pg_default", true)]
    [InlineData(CatalogNameKind.Tablespace, "fast", null)]
    [InlineData(CatalogNameKind.Collation, "pg_catalog.C", true)]
    [InlineData(CatalogNameKind.Collation, "pg_catalog.\"fr-x-icu\"", null)]
    [InlineData(CatalogNameKind.Collation, "app.french", false)]
    [InlineData(CatalogNameKind.TextSearchConfiguration, "french", null)]
    [InlineData(CatalogNameKind.OperatorFamily, "pg_catalog.integer_ops", true)]
    [InlineData(CatalogNameKind.TextSearchConfiguration, "pg_catalog.french", true)]
    [InlineData(CatalogNameKind.Parameter, "Work_Mem", true)]
    [InlineData(CatalogNameKind.Parameter, "role", true)]
    [InlineData(CatalogNameKind.Parameter, "sort_mem", true)]
    [InlineData(CatalogNameKind.Parameter, "wrk_mem", false)]
    [InlineData(CatalogNameKind.Parameter, "app.user", null)]
    public void A_name_exists_or_not_or_nobody_knows(CatalogNameKind kind, string name, bool? expected)
    {
        // The case of a parameter does not matter, so its name may not be folded yet.
        var parsed = kind == CatalogNameKind.Collation ? QualifiedName.Parse(name.Replace(".C", ".\"C\"", StringComparison.Ordinal))
            : name.Contains('.', StringComparison.Ordinal) ? QualifiedName.Parse(name)
            : new(name);

        CatalogPacks.PostgreSql(18).Contains(kind, parsed).Should().Be(expected);
    }

    [Fact]
    public void Names_are_looked_for_in_the_search_path()
    {
        var catalog = CatalogPacks.PostgreSql(18);

        catalog.ResolveName(CatalogNameKind.TextSearchConfiguration, new("english"), Public).Items.Should().Equal(Name("english"));
        catalog.ResolveName(CatalogNameKind.TextSearchConfiguration, new("klingon"), Public).IsAbsent.Should().BeTrue();
        catalog.ResolveName(CatalogNameKind.Collation, new("C"), Public).Items.Should().Equal(Name("C"));
        catalog.ResolveName(CatalogNameKind.Collation, new("fr_FR"), Public).Should().BeEquivalentTo(new { IsFound = false, IsAbsent = false });
        catalog.ResolveName(CatalogNameKind.Language, new("sql"), Public).IsFound.Should().BeTrue();
    }

    [Fact]
    public void A_conversion_can_be_written_as_a_call()
    {
        var catalog = CatalogPacks.PostgreSql(18);

        catalog.ResolveRoutines(new("uuid"), Public, 1).Should().BeEquivalentTo(new { IsFound = false, IsAbsent = false });
        catalog.ResolveRoutines(new("uuid"), Public, 2).IsAbsent.Should().BeTrue();
        catalog.ResolveRoutines(new("nothing"), Public, 1).IsAbsent.Should().BeTrue();
    }

    [Fact]
    public void A_call_has_a_place_for_the_output_of_a_procedure_only()
    {
        ImmutableArray<CatalogArgument> arguments = [new() { Type = Name("int4") }, new() { Type = Name("int4"), Mode = CatalogArgumentMode.Out }];
        var function = new CatalogRoutine { Name = new("app", "f"), Arguments = arguments };
        var procedure = function with { Kind = CatalogRoutineKind.Procedure };

        (function.AcceptsArgumentCount(1), function.AcceptsArgumentCount(2)).Should().Be((true, false));
        (procedure.AcceptsArgumentCount(1), procedure.AcceptsArgumentCount(2)).Should().Be((false, true));
    }

    [Fact]
    public void Versions_are_different()
    {
        CatalogPacks.PostgreSql(15).ResolveRoutines(new("uuidv7"), Public).IsAbsent.Should().BeTrue();
        CatalogPacks.PostgreSql(18).ResolveRoutines(new("uuidv7"), Public).IsFound.Should().BeTrue();
    }

    [Fact]
    public void An_extension_is_in_the_schema_of_the_user()
    {
        var pack = CatalogPacks.Extension(18, "pg_trgm", "ext")!;

        pack.Info.AvailableVersions.Should().Contain(["1.5", "1.6"]);
        pack.FindOperators(new("ext", "%")).Items.Should().ContainSingle().Which.Left.Should().Be(Name("text"));
        pack.FindOperatorClasses(new("ext", "gin_trgm_ops")).IsFound.Should().BeTrue();
        pack.FindOperators(new("public", "%")).IsAbsent.Should().BeTrue();
        CatalogPacks.Extension(18, "pg_trgm")!.FindRoutines(new("public", "similarity")).IsFound.Should().BeTrue();
        CatalogPacks.Extension(18, "unknown").Should().BeNull();
        CatalogPacks.Extension(18, "postgresql").Should().BeNull();
    }

    [Fact]
    public void An_answer_says_which_extensions_bring_the_items()
    {
        var catalog = new CompositeCatalog([CatalogPacks.PostgreSql(18), CatalogPacks.Extension(18, "citext", "ext")!, UnknownCatalog.ForExtension("mine")]);

        catalog.FindTypes(Name("text")).Extensions.Should().BeEmpty();
        catalog.FindTypes(new("ext", "citext")).Extensions.Should().Equal("citext");
        // Only the extension that PGDT does not know can have it.
        catalog.FindTypes(new("ext", "other")).Extensions.Should().Equal("mine");
    }

    [Fact]
    public void An_extension_can_need_another_one_from_another_schema()
    {
        var pack = CatalogPacks.Extension(18, "earthdistance", "geo", new Dictionary<string, string> { ["cube"] = "math" })!;

        pack.Info.Requires.Should().Equal("cube");
        pack.FindTypes(new("geo", "earth")).Items.Single().Base.Should().Be(new QualifiedName("math", "cube"));
    }

    [Fact]
    public void An_extension_can_have_only_one_schema()
    {
        var pack = CatalogPacks.Extension(18, "plpgsql", "ext")!;

        pack.Info.FixedSchema.Should().Be("pg_catalog");
        pack.FindRoutines(Name("plpgsql_call_handler")).IsFound.Should().BeTrue();
    }

    [Fact]
    public void Only_a_complete_catalog_says_that_a_name_is_absent()
    {
        var known = new CompositeCatalog(CatalogPacks.PostgreSql(18), CatalogPacks.Extension(18, "hstore")!);
        var partial = new CompositeCatalog(CatalogPacks.PostgreSql(18), UnknownCatalog.Instance);

        known.ResolveType(new("hstore"), Public).IsFound.Should().BeTrue();
        known.ResolveOperators(new("->"), Public).Items.Select(@operator => @operator.Name.Parts[0]).Distinct().Should().Equal("pg_catalog", "public");
        known.ResolveType(new("geometry"), Public).IsAbsent.Should().BeTrue();
        partial.ResolveType(new("geometry"), Public).Should().BeEquivalentTo(new { IsAbsent = false, IsFound = false, IsComplete = false });
        partial.ResolveType(new("int4"), Public).Should().BeEquivalentTo(new { IsFound = true, IsComplete = false });
        known.Contains(CatalogNameKind.Schema, new("x")).Should().BeFalse();
        partial.Contains(CatalogNameKind.Schema, new("x")).Should().BeNull();
        partial.Contains(CatalogNameKind.Schema, new("pg_catalog")).Should().BeTrue();
    }

    [Fact]
    public void The_search_path_decides_which_type_a_name_means()
    {
        var catalog = new CompositeCatalog(CatalogPacks.Extension(18, "citext", "a")!, CatalogPacks.Extension(18, "citext", "b")!);

        catalog.ResolveType(new("citext"), ["b", "a"]).Items.Should().ContainSingle().Which.Name.Parts[0].Should().Be("b");
        catalog.ResolveType(new("a", "citext"), ["b"]).Items.Should().ContainSingle().Which.Name.Parts[0].Should().Be("a");
        catalog.ResolveType(new("citext"), ["c"]).IsAbsent.Should().BeTrue();
    }

    [Theory]
    [InlineData("integer", "int4", "integer")]
    [InlineData("double precision", "float8", "double precision")]
    [InlineData("decimal", "numeric", "numeric")]
    [InlineData("timestamp with time zone", "timestamptz", "timestamp with time zone")]
    [InlineData("char", "bpchar", "character")]
    [InlineData("national character varying", "varchar", "character varying")]
    public void Names_of_the_sql_standard_are_known(string sql, string expected, string display)
    {
        SqlTypeNames.FromSql(sql).Should().Be(Name(expected));
        SqlTypeNames.ToDisplay(Name(expected)).Should().Be(display);
    }

    [Fact]
    public void Serial_is_not_a_type()
    {
        CatalogPacks.PostgreSql(18).ResolveType(new("serial"), Public).IsAbsent.Should().BeTrue();
        SqlTypeNames.SerialBaseType("serial").Should().Be(Name("int4"));
        SqlTypeNames.SerialBaseType("bigserial").Should().Be(Name("int8"));
        SqlTypeNames.SerialBaseType("int4").Should().BeNull();
    }

    [Fact]
    public void Packs_are_written_in_one_way()
    {
        foreach (var file in Directory.EnumerateFiles(PacksFolder(), "*.json", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            using var output = new MemoryStream();

            // Names keep their marks, so that they are written again as they were.
            CatalogPackFormat.Write(CatalogPackFormat.ReadForEditing(new MemoryStream(bytes)), output);

            Encoding.UTF8.GetString(output.ToArray()).Should().Be(Encoding.UTF8.GetString(bytes), file);
        }
    }

    [Fact]
    public void A_name_with_a_dot_is_written_whole()
    {
        var pack = new CatalogPack(new()
        {
            Info = new() { PostgresVersion = 18, ServerVersion = "18.0" },
            Types = [new() { Name = Name("a.b"), Category = 'U', Base = new("s", "c.d") }],
        });
        using var stream = new MemoryStream();
        CatalogPackFormat.Write(pack, stream);

        CatalogPackFormat.Read(new MemoryStream(stream.ToArray())).FindTypes(Name("a.b")).Items.Should().ContainSingle()
            .Which.Base.Should().Be(new QualifiedName("s", "c.d"));
    }

    [Fact]
    public void Packs_are_small_and_fast_to_load()
    {
        foreach (var version in CatalogPacks.Versions)
        {
            var bytes = File.ReadAllBytes(Path.Combine(PacksFolder(), $"{version}", "postgresql.json"));
            using var compressed = new MemoryStream();
            using (var gzip = new GZipStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
            {
                gzip.Write(bytes);
            }

            compressed.Length.Should().BeLessThan(1_500_000);

            // Other programs may use the processor: the budget is kept when one attempt keeps it.
            var attempts = Enumerable.Range(0, 100).Select(_ =>
            {
                var watch = Stopwatch.StartNew();
                CatalogPackFormat.Read(new MemoryStream(bytes)).FindTypes(Name("int4")).IsFound.Should().BeTrue();
                return watch.ElapsedMilliseconds;
            });
            attempts.Should().Contain(milliseconds => milliseconds < 100);
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"formatVersion":1,"content":{"info":{}}}""")]
    [InlineData("""{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":null}}}""")]
    [InlineData("""{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0","requires":[null]}}}""")]
    [InlineData("""{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0"},"types":[{"name":"a"}]}}""")]
    [InlineData("""{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0"},"types":[{"name":"a","category":""}]}}""")]
    [InlineData("""{"formatVersion":1,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0"},"types":[{"name":"a","category":"U","kind":"77"}]}}""")]
    [InlineData("""{"formatVersion":2,"content":{"info":{"postgresVersion":18,"serverVersion":"18.0"}}}""")]
    public void What_is_not_a_pack_is_refused(string text)
    {
        var read = () => CatalogPackFormat.Read(new MemoryStream(Encoding.UTF8.GetBytes(text)));

        read.Should().Throw<JsonException>();
    }

    private static QualifiedName Name(string name) => new("pg_catalog", name);

    private static string PacksFolder([System.Runtime.CompilerServices.CallerFilePath] string path = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path)!, "..", "..", "src", "PGDT.Catalogs", "packs"));
}
