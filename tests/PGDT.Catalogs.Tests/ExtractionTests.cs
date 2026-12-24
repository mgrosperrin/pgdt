using System.Text;
using Npgsql;
using PGDT.Core.Modeling;

namespace PGDT.Catalogs.Tests;

[IntegrationTest]
public class ExtractionTests(PostgresFixture postgres)
{
    [Theory, PostgresVersionData]
    public async Task The_pack_of_postgresql_is_what_the_server_has(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var connection = await database.OpenConnectionAsync(token);

        var pack = await CatalogPackExtractor.ExtractPostgreSqlAsync(connection, token);

        Text(pack).Should().Be(await PackFileAsync(version, "postgresql", token));
    }

    [Theory, PostgresVersionData]
    public async Task The_pack_of_an_extension_does_not_depend_on_its_schema(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await database.ExecuteAsync("CREATE SCHEMA one; CREATE TABLE one.unrelated (x int)", token);

        // All of them in one database, each in its own schema with a difficult name, unless it accepts only one. pgvector is not in the image.
        var extensions = CatalogPacks.Extensions(version).Where(name => name != "vector").ToArray();
        foreach (var name in extensions.Where(name => CatalogPacks.Extension(version, name)!.Info.FixedSchema is null))
        {
            await database.ExecuteAsync($"""CREATE SCHEMA "In.{name}"; CREATE EXTENSION "{name}" SCHEMA "In.{name}" """, token);
        }

        foreach (var name in extensions.Where(name => CatalogPacks.Extension(version, name)!.Info.FixedSchema is not null))
        {
            await database.ExecuteAsync($"""CREATE EXTENSION IF NOT EXISTS "{name}" """, token);
        }

        await using var connection = await database.OpenConnectionAsync(token);

        foreach (var name in extensions)
        {
            Text(await CatalogPackExtractor.ExtractExtensionAsync(connection, name, token)).Should().Be(await PackFileAsync(version, name, token), name);
        }

        var extract = () => CatalogPackExtractor.ExtractExtensionAsync(connection, "vector", token);
        await extract.Should().ThrowAsync<ArgumentException>();
    }

    [Theory, PostgresVersionData]
    public async Task Every_type_of_the_server_is_found_with_its_name_for_people(int version)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await postgres.CreateDatabaseAsync(version, cancellationToken: token);
        await using var connection = await database.OpenConnectionAsync(token);
        await using var command = new NpgsqlCommand(
            """
            SELECT n.nspname, t.typname, format_type(t.oid, NULL), e.oid IS NOT NULL
            FROM pg_type t JOIN pg_namespace n ON n.oid = t.typnamespace LEFT JOIN pg_type e ON e.typarray = t.oid
            WHERE n.nspname IN ('pg_catalog', 'information_schema')
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var count = 0;
        while (await reader.ReadAsync(token))
        {
            var name = new QualifiedName(reader.GetString(0), reader.GetString(1));
            var type = CatalogPacks.PostgreSql(version).FindTypes(name).Items.Should().ContainSingle(name.ToString()).Subject;
            var isArray = reader.GetBoolean(3);
            (type.Kind == CatalogTypeKind.Array).Should().Be(isArray, name.ToString());
            SqlTypeNames.ToDisplay(isArray ? type.Element! : name).Should().Be(reader.GetString(2).Replace("[]", "", StringComparison.Ordinal));
            count++;
        }

        count.Should().BeGreaterThan(500);
    }

    // The minor version of the server is written in the pack, and does not change anything else.
    private static string Text(CatalogPack pack)
    {
        using var stream = new MemoryStream();
        CatalogPackFormat.Write(pack, stream);
        return WithoutMinorVersion(Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static async Task<string> PackFileAsync(int version, string name, CancellationToken token)
    {
        await using var stream = CatalogPacks.Open(version, name)!;
        return WithoutMinorVersion(await new StreamReader(stream).ReadToEndAsync(token));
    }

    private static string WithoutMinorVersion(string text) =>
        System.Text.RegularExpressions.Regex.Replace(text, "\"serverVersion\":\"[^\"]*\"", "\"serverVersion\":\"\"");
}
