using Azure.Core;
using Azure.Identity;

namespace PGDT.Cli;

/// <summary>The tokens of Microsoft Entra ID that Azure Database for PostgreSQL takes as passwords.</summary>
internal static class EntraToken
{
    private static readonly string[] Scopes = ["https://ossrdbms-aad.database.windows.net/.default"];

    /// <summary>
    /// What Azure offers, in this order: the environment, a workload identity, a managed identity, then the tools where the
    /// developer is signed in. Nothing opens a browser: a build has nobody in front of it.
    /// </summary>
    public static TokenCredential CreateCredential() => new DefaultAzureCredential(includeInteractiveCredentials: false);

    /// <summary>Gets a token.</summary>
    /// <exception cref="AuthenticationFailedException">Nobody is signed in, or Azure refuses.</exception>
    public static string Get(TokenCredential credential, CancellationToken cancellationToken) =>
        credential.GetToken(new TokenRequestContext(Scopes), cancellationToken).Token;
}
