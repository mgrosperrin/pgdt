using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Options;

namespace PGDT.Elements.Tests;

/// <summary>The names that PostgreSQL gives to what a script does not name.</summary>
[IntegrationTest]
public class GeneratedNameTests(PostgresFixture postgres)
{
    [Theory, PostgresVersionData]
    public async Task The_sequences_of_serial_columns_have_the_names_of_postgresql(int version)
    {
        // Around the limit of 63 bytes, with characters of 1 to 4 bytes.
        string[] letters = ["a", "é", "€", "😀"];
        int[] lengths = [1, 13, 14, 15, 27, 28, 29, 30, 57, 58, 59, 63];
        var names = letters.SelectMany(letter => lengths.Select(length => Fill(letter, length))).ToArray();
        List<string> tables = [.. names.SelectMany((name, index) => new[]
        {
            Table($"s{index}", name, "id"), Table($"s{index}", "t", name), Table($"s{index}", name, names[(index + 5) % names.Length]),
        }.Distinct())];

        // The name is taken, twice.
        tables.Add("CREATE TABLE s1.u_id_seq (); CREATE TABLE s1.u_id_seq1 (); CREATE TABLE s1.u (id serial);");
        string[] script = [.. names.Select((_, index) => $"CREATE SCHEMA s{index};"), .. DistinctNames(tables)];

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync(string.Join('\n', script), TestContext.Current.CancellationToken);
        var expected = await database.ScalarAsync<string>("""
            SELECT string_agg(format('%s.%s', n.nspname, c.relname), E'\n' ORDER BY n.nspname COLLATE "C", c.relname COLLATE "C")
            FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace WHERE c.relkind = 'S'
            """, TestContext.Current.CancellationToken);

        var result = SchemaAndExtensionTests.Compile(new ProjectOptions { PostgresVersion = version }, string.Join('\n', script));

        result.Diagnostics.Select(diagnostic => diagnostic.Code).Should().BeEmpty();
        var found = result.Model.Elements.Where(element => element.Id.Kind == "sequence").Select(element => string.Join('.', element.Id.Name.Parts)).ToArray();
        found.Length.Should().BeGreaterThan(90);
        found.Should().BeEquivalentTo(expected!.Split('\n'));

        static string Table(string schema, string table, string column) => $"CREATE TABLE {schema}.\"{table}\" (\"{column}\" serial);";
        static IEnumerable<string> DistinctNames(IEnumerable<string> statements) => statements.DistinctBy(statement => statement[..statement.IndexOf('(', StringComparison.Ordinal)]);
    }

    [Theory, PostgresVersionData]
    public async Task Constraints_have_the_names_of_postgresql(int version)
    {
        string[] letters = ["a", "é", "€"];
        int[] lengths = [1, 20, 26, 27, 28, 29, 30, 56, 57, 58, 59, 63];
        List<string> tables = ["CREATE TABLE names.other (id int PRIMARY KEY, a int, b int, UNIQUE (a, b));"];
        foreach (var (letter, length) in from letter in letters from length in lengths where length > 1 || letter == "a" select (letter, length))
        {
            var (table, column, second) = (Fill(letter, length), Fill("c", 64 - length), Fill("d", length));
            tables.Add($"""
                CREATE TABLE names."{table}" (
                    id int PRIMARY KEY, "{column}" int UNIQUE CHECK ("{column}" > 0) REFERENCES names.other, "{second}" int, UNIQUE ("{column}", "{second}"),
                    CHECK ("{column}" > "{second}"), CHECK ("{column}" < 5), CHECK (true), FOREIGN KEY ("{column}", "{second}") REFERENCES names.other (a, b));
                """);
        }

        // Several without a name, names that others have, and a check on a whole row.
        tables.AddRange(
        [
            "CREATE TABLE names.many (CONSTRAINT many_a_check1 CHECK (a > 4), a int CHECK (a > 0) CHECK (a > 1), b int, CHECK (a > 2), CHECK (a > b), CHECK (b > a), CHECK (a > b AND a > 3), CHECK (a > 5));",
            "CREATE TABLE names.taken_pkey (a int); CREATE TABLE names.taken (a int PRIMARY KEY, b int UNIQUE, c int); CREATE TABLE names.x (taken_b_key int, CONSTRAINT x_taken_b_key_key CHECK (taken_b_key > 0), UNIQUE (taken_b_key));",
            "CREATE TABLE names.row (a int, b int, CHECK (\"row\" IS NOT NULL), CHECK (\"row\".a > 0), CHECK (a > 0 AND a < 9), CHECK (now() IS NOT NULL));",
            "CREATE TABLE names.foreign_keys (a int REFERENCES names.other REFERENCES names.taken, b int, FOREIGN KEY (a) REFERENCES names.other, FOREIGN KEY (b, a) REFERENCES names.other (b, a));",
        ]);
        var script = "CREATE SCHEMA names;\n" + string.Join('\n', tables);

        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync(script, TestContext.Current.CancellationToken);
        var expected = await database.ScalarAsync<string>("""
            SELECT string_agg(format('%s.%s', t.relname, c.conname), E'\n')
            FROM pg_constraint c JOIN pg_class t ON t.oid = c.conrelid
            WHERE t.relnamespace = 'names'::regnamespace AND c.contype IN ('p', 'u', 'c', 'f')
            """, TestContext.Current.CancellationToken);

        var result = SchemaAndExtensionTests.Compile(new ProjectOptions { PostgresVersion = version }, script);

        result.Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info).Select(diagnostic => diagnostic.Code).Should().BeEmpty();
        var found = result.Model.Elements.SelectMany(table => table.Children.Where(child => child.Id.Kind == "constraint").Select(child => $"{table.Id.Name.Name}.{child.Id.Name.Name}")).ToArray();
        found.Length.Should().BeGreaterThan(300);
        found.Should().BeEquivalentTo(expected!.Split('\n'));
    }

    [Theory, PostgresVersionData]
    public async Task Indexes_have_the_names_of_postgresql(int version)
    {
        string[] letters = ["a", "é", "€"];
        int[] lengths = [1, 20, 28, 29, 30, 57, 58, 59, 63];
        List<string> statements = ["CREATE SCHEMA names;"];
        foreach (var (letter, length) in from letter in letters from length in lengths where length > 1 || letter == "a" select (letter, length))
        {
            var (table, column, second) = (Fill(letter, length), Fill("c", 64 - length), Fill("d", length));
            statements.Add($"""
                CREATE TABLE names."{table}" ("{column}" int, "{second}" text, r int4range, EXCLUDE ("{column}" WITH =, "{second}" WITH =), EXCLUDE USING gist (r WITH &&));
                CREATE INDEX ON names."{table}" ("{column}"); CREATE INDEX ON names."{table}" ("{second}"); CREATE INDEX ON names."{table}" ("{column}", "{second}");
                CREATE INDEX ON names."{table}" (lower("{second}"), "{column}"); CREATE INDEX ON names."{table}" ("{column}") INCLUDE ("{second}");
                """);
        }

        // What an expression is called, the same column twice, and names that others have.
        statements.Add("""
            CREATE TABLE names.t (a int, b text, c timestamp, j jsonb, n int[], "Up per" text);
            CREATE INDEX ON names.t ((a + 1)); CREATE INDEX ON names.t ((a + 1), (a + 2), a); CREATE INDEX ON names.t (lower(b), upper(b), lower(b)); CREATE INDEX ON names.t (a, a);
            CREATE INDEX ON names.t ((a::text)); CREATE INDEX ON names.t ((b::varchar(3))); CREATE INDEX ON names.t (CAST(a AS bigint)); CREATE INDEX ON names.t (((a + 1)::int8));
            CREATE INDEX ON names.t ((n[1])); CREATE INDEX ON names.t ((CASE WHEN a > 0 THEN b END)); CREATE INDEX ON names.t ((CASE WHEN a > 0 THEN 1 ELSE a END)); CREATE INDEX ON names.t (coalesce(b, ''));
            CREATE INDEX ON names.t (greatest(a, 1)); CREATE INDEX ON names.t (least(a, 1)); CREATE INDEX ON names.t (nullif(a, 1)); CREATE INDEX ON names.t ((a IS NULL)); CREATE INDEX ON names.t ((ARRAY[a]));
            CREATE INDEX ON names.t ((j ->> 'x')); CREATE INDEX ON names.t (date_trunc('day', c)); CREATE INDEX ON names.t (extract(year FROM c)); CREATE INDEX ON names.t ((b COLLATE "C"));
            CREATE INDEX ON names.t (trim(b)); CREATE INDEX ON names.t (substring(b, 1, 2)); CREATE INDEX ON names.t (position('a' IN b)); CREATE INDEX ON names.t ((c AT TIME ZONE 'UTC')); CREATE INDEX ON names.t ("Up per");
            CREATE INDEX ON names.t ((a > 0 AND a < 5)); CREATE INDEX ON names.t ((a IN (1, 2))); CREATE INDEX ON names.t ((b LIKE 'a%')); CREATE INDEX ON names.t (pg_catalog.md5(b)); CREATE INDEX ON names.t ((true));
            CREATE TABLE names.u (a int); CREATE TABLE names.u_a_idx (); CREATE SEQUENCE names.u_a_idx1; CREATE INDEX ON names.u (a); CREATE INDEX ON names.u (a);
            """);
        var script = string.Join('\n', statements);
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: TestContext.Current.CancellationToken);
        await database.ExecuteAsync(script, TestContext.Current.CancellationToken);
        var expected = await database.ScalarAsync<string>("""
            SELECT string_agg(format('%s.%s', t.relname, c.relname), E'\n')
            FROM pg_index i JOIN pg_class c ON c.oid = i.indexrelid JOIN pg_class t ON t.oid = i.indrelid WHERE t.relnamespace = 'names'::regnamespace
            """, TestContext.Current.CancellationToken);

        var result = SchemaAndExtensionTests.Compile(new ProjectOptions { PostgresVersion = version }, script);

        result.Diagnostics.Where(diagnostic => diagnostic.Severity != DiagnosticSeverity.Info).Select(diagnostic => diagnostic.Code).Should().BeEmpty();
        var found = result.Model.Elements.SelectMany(table => table.Children.Where(child => child.Id.Kind is "index" or "constraint").Select(child => $"{table.Id.Name.Name}.{child.Id.Name.Name}")).ToArray();
        found.Length.Should().BeGreaterThan(200);
        found.Should().BeEquivalentTo(expected!.Split('\n'));
    }

    private static string Fill(string letter, int bytes)
    {
        var size = System.Text.Encoding.UTF8.GetByteCount(letter);
        return string.Concat(Enumerable.Repeat(letter, bytes / size)) + (bytes % size).ToString(CultureInfo.InvariantCulture)[..Math.Min(1, bytes % size)];
    }
}
