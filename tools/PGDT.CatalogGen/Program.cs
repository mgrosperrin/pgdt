// Writes the catalog packs of src/PGDT.Catalogs/packs from real servers (docs/agents/catalog-packs.md).
// Usage: dotnet run --project tools/PGDT.CatalogGen -- <folder> [version ...]
using System.Globalization;
using Npgsql;
using PGDT.Catalogs;
using PGDT.Core.Options;
using Testcontainers.PostgreSql;

if (args.Length == 0)
{
    throw new ArgumentException("Give the folder of the packs, and the versions if not all.");
}

var folder = args[0];
var versions = args.Length > 1
    ? args[1..].Select(version => int.Parse(version, CultureInfo.InvariantCulture))
    : Enumerable.Range(ProjectOptions.MinimumPostgresVersion, ProjectOptions.MaximumPostgresVersion - ProjectOptions.MinimumPostgresVersion + 1);

// PostgreSQL and its contrib extensions come from the official image. An extension from another image is named here.
(string Image, List<string>? Extensions)[] images = [("postgres:{0}", null), ("pgvector/pgvector:pg{0}", ["vector"])];

await Parallel.ForEachAsync(versions, async (version, cancellationToken) =>
{
    var target = Path.Combine(folder, version.ToString(CultureInfo.InvariantCulture));
    Directory.CreateDirectory(target);
    foreach (var file in Directory.EnumerateFiles(target, "*.json"))
    {
        File.Delete(file);
    }

    foreach (var (image, extensions) in images)
    {
        await using var container = new PostgreSqlBuilder(string.Format(CultureInfo.InvariantCulture, image, version)).Build();
        await container.StartAsync(cancellationToken);
        await using var server = NpgsqlDataSource.Create(container.GetConnectionString());
        if (extensions is null)
        {
            await using var connection = await server.OpenConnectionAsync(cancellationToken);
            Write(await CatalogPackExtractor.ExtractPostgreSqlAsync(connection, cancellationToken), Path.Combine(target, "postgresql.json"));
        }

        foreach (var extension in extensions ?? await AvailableExtensionsAsync(server, cancellationToken))
        {
            // One database for each, so that extensions do not mix.
            await using (var create = server.CreateCommand($"CREATE DATABASE \"{extension}\""))
            {
                await create.ExecuteNonQueryAsync(cancellationToken);
            }

            await using var database = NpgsqlDataSource.Create(
                new NpgsqlConnectionStringBuilder(container.GetConnectionString()) { Database = extension });
            await using var connection = await database.OpenConnectionAsync(cancellationToken);
            await using (var install = new NpgsqlCommand($"CREATE EXTENSION IF NOT EXISTS \"{extension}\" CASCADE", connection))
            {
                await install.ExecuteNonQueryAsync(cancellationToken);
            }

            Write(await CatalogPackExtractor.ExtractExtensionAsync(connection, extension, cancellationToken), Path.Combine(target, extension + ".json"));
        }
    }
});

static void Write(CatalogPack pack, string path)
{
    using var file = File.Create(path);
    CatalogPackFormat.Write(pack, file);
}

static async Task<List<string>> AvailableExtensionsAsync(NpgsqlDataSource server, CancellationToken cancellationToken)
{
    var names = new List<string>();
    await using var command = server.CreateCommand("SELECT name FROM pg_catalog.pg_available_extensions ORDER BY name");
    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
    while (await reader.ReadAsync(cancellationToken))
    {
        names.Add(reader.GetString(0));
    }

    return names;
}
