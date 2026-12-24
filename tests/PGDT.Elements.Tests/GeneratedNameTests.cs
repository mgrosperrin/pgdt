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

    private static string Fill(string letter, int bytes)
    {
        var size = System.Text.Encoding.UTF8.GetByteCount(letter);
        return string.Concat(Enumerable.Repeat(letter, bytes / size)) + (bytes % size).ToString(CultureInfo.InvariantCulture)[..Math.Min(1, bytes % size)];
    }
}
