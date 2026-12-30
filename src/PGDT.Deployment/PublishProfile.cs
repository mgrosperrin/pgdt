using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Options;

namespace PGDT.Deployment;

/// <summary>
/// How to deploy to an environment: <c>docs/schemas/publish-profile.schema.json</c>. It never has a secret, so it can be
/// in the repository.
/// </summary>
/// <param name="Options">The options that it sets.</param>
/// <param name="Variables">The variables of the pre- and post-deployment scripts.</param>
/// <param name="ConnectionVariable">The environment variable that has the connection string of the Target.</param>
public sealed record PublishProfile(OptionSet Options, ImmutableSortedDictionary<string, string> Variables, string? ConnectionVariable = null)
{
    /// <summary>PGDT0017: a file that is not a Publish profile.</summary>
    public static readonly DiagnosticDescriptor Invalid = new("PGDT0017", DiagnosticSeverity.Error);

    private const string Schema = "$schema";
    private const string ConnectionName = "connection";
    private const string VariablesName = "variables";

    private static readonly JsonDocumentOptions ReaderOptions = new()
    {
        AllowDuplicateProperties = false,
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <summary>A profile that sets nothing.</summary>
    public static PublishProfile Empty { get; } = new(OptionSet.Default, ImmutableSortedDictionary<string, string>.Empty);

    /// <summary>What to tell the user about a profile that cannot be used.</summary>
    public static Diagnostic NotUsable(string path, Message reason) => new(Invalid, null, DeploymentMessages.PGDT0017(path, reason));

    /// <summary>Reads a profile.</summary>
    /// <param name="content">The bytes of the file.</param>
    /// <param name="path">What to call the file in Diagnostics.</param>
    /// <param name="options">The options that there are.</param>
    /// <param name="diagnostics">Where to report what is wrong.</param>
    /// <returns><see langword="null"/> after an error.</returns>
    public static PublishProfile? Read(ReadOnlyMemory<byte> content, string path, OptionRegistry options, DiagnosticBag diagnostics)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(diagnostics);
        var preamble = content.Span.StartsWith(Encoding.UTF8.Preamble) ? Encoding.UTF8.Preamble.Length : 0;
        try
        {
            using var document = JsonDocument.Parse(content[preamble..], ReaderOptions);
            var (profile, problem) = Read(document.RootElement, options);
            if (problem is null)
            {
                return profile;
            }

            diagnostics.Add(NotUsable(path, problem));
        }
        catch (JsonException exception)
        {
            diagnostics.Add(NotUsable(path, exception.LineNumber is { } line ? DeploymentMessages.ProfileNotJson((int)line + 1) : DeploymentMessages.ProfileTwice()));
        }

        catch (InvalidOperationException)
        {
            diagnostics.Add(NotUsable(path, DeploymentMessages.ProfileText()));
        }

        return null;
    }

    private static (PublishProfile Profile, Message? Problem) Read(JsonElement root, OptionRegistry options)
    {
        var profile = Empty;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return (profile, DeploymentMessages.ProfileNotObject());
        }

        foreach (var property in root.EnumerateObject())
        {
            switch (property.Name)
            {
                case Schema:
                    break;

                // A connection string has a = and can have a password. Its text is not in the message.
                case ConnectionName:
                    if (property.Value.ValueKind != JsonValueKind.String || property.Value.GetString() is not { } variable || !ScriptVariables.IsName(variable))
                    {
                        return (profile, DeploymentMessages.ProfileConnection());
                    }

                    profile = profile with { ConnectionVariable = variable };
                    break;

                case VariablesName:
                    if (property.Value.ValueKind != JsonValueKind.Object)
                    {
                        return (profile, DeploymentMessages.ProfileVariables());
                    }

                    foreach (var item in property.Value.EnumerateObject())
                    {
                        if (item.Value.ValueKind != JsonValueKind.String || !ScriptVariables.IsName(item.Name))
                        {
                            return (profile, DeploymentMessages.ProfileVariable(item.Name));
                        }

                        profile = profile with { Variables = profile.Variables.SetItem(item.Name, item.Value.GetString()!) };
                    }

                    break;

                // The names are in camelCase, as the JSON Schema says.
                case var name when options.Options.GetValueOrDefault(name) is { } option && option.Name == name:
                    if (profile.Options.WithJson(option, property.Value) is not { } changed)
                    {
                        return (profile, DeploymentMessages.ProfileValue(name, property.Value.GetRawText()));
                    }

                    profile = profile with { Options = changed };
                    break;

                default:
                    return (profile, DeploymentMessages.ProfileUnknown(property.Name));
            }
        }

        return (profile, null);
    }
}
