using System.Globalization;
using PGDT.Core.Options;

namespace PGDT.Elements.Tests;

/// <summary>The names that PostgreSQL gives to the sequences of serial columns.</summary>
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
        static string Fill(string letter, int bytes)
        {
            var size = System.Text.Encoding.UTF8.GetByteCount(letter);
            return string.Concat(Enumerable.Repeat(letter, bytes / size)) + (bytes % size).ToString(CultureInfo.InvariantCulture)[..Math.Min(1, bytes % size)];
        }
    }
}
