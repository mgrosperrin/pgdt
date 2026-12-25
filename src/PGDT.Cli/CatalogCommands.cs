using System.Collections.Immutable;
using System.Runtime.InteropServices;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Database;

namespace PGDT.Cli;

/// <summary><c>pgdt catalog extract</c> and <c>pgdt version</c>.</summary>
internal sealed partial class CommandLineTool
{
    /// <summary>PGDT0029: an extension to describe that the database does not have.</summary>
    public static readonly DiagnosticDescriptor MissingExtension = new("PGDT0029", DiagnosticSeverity.Error);

    private static readonly CommandOption ExtensionName = new("--extension", "<name>", CliMessages.HelpOptionExtension());
    private static readonly CommandOption Pack = new("--output-file", "<path>", CliMessages.HelpOptionPack());

    private ExitCode ExtractCatalog(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        var (values, _, cancellationToken) = invocation;
        var problems = new DiagnosticBag();
        var pack = TryReadPasswords(invocation, problems, 1, out var passwords) ? ReadAsync().GetAwaiter().GetResult() : null;
        diagnostics = problems.ToImmutable();
        if (pack is null)
        {
            return ExitCode.ToolFailure;
        }

        var path = Path.GetFullPath(values[Pack], _currentDirectory);
        using var stream = new MemoryStream();
        CatalogPackFormat.Write(pack, stream);
        var code = WriteFile(stream.ToArray(), path, ref diagnostics);
        if (code == ExitCode.Success)
        {
            invocation.Result.Json = writer =>
            {
                writer.WriteStartObject("pack");
                writer.WriteString("path", Show(path));
                writer.WriteString("extension", pack.Info.Extension);
                writer.WriteString("version", pack.Info.ExtensionVersion);
                writer.WriteNumber("postgresVersion", pack.Info.PostgresVersion);
                writer.WriteString("serverVersion", pack.Info.ServerVersion);
                writer.WriteEndObject();
            };
        }

        return code;

        async Task<CatalogPack?> ReadAsync()
        {
            await using var database = DatabaseConnection.Create(values.GetValueOrDefault(Connection), passwords[0], _environment, problems, UsesTokens(values));
            await using var connection = database is null ? null : await database.OpenAsync(problems, cancellationToken);
            if (connection is null)
            {
                return null;
            }

            try
            {
                return await CatalogPackExtractor.ExtractExtensionAsync(connection, values[ExtensionName], cancellationToken);
            }
            catch (ArgumentException)
            {
                problems.Add(new(MissingExtension, null, CliMessages.PGDT0029(database!.Description, values[ExtensionName])));
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested && DatabaseConnection.IsFailure(exception))
            {
                problems.Add(database!.Failure(exception));
            }

            return null;
        }
    }

    private ExitCode ShowVersion(Invocation invocation, out ImmutableArray<Diagnostic> diagnostics)
    {
        diagnostics = [];
        invocation.Result.Text = () => ToolVersion + "\n";
        invocation.Result.Json = writer =>
        {
            writer.WriteString("version", ToolVersion);
            writer.WriteString("runtime", RuntimeInformation.FrameworkDescription);
            writer.WriteString("runtimeIdentifier", RuntimeInformation.RuntimeIdentifier);
            writer.WriteStartArray("postgresVersions");
            foreach (var version in CatalogPacks.Versions)
            {
                writer.WriteNumberValue(version);
            }

            writer.WriteEndArray();
        };
        return ExitCode.Success;
    }
}
