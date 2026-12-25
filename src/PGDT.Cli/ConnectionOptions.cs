using System.Collections.Immutable;
using Azure.Identity;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;

namespace PGDT.Cli;

/// <summary>How the commands prove who they are to a server.</summary>
internal sealed partial class CommandLineTool
{
    /// <summary>PGDT0026: no token.</summary>
    public static readonly DiagnosticDescriptor NoToken = new("PGDT0026", DiagnosticSeverity.Error);

    private static bool UsesTokens(IReadOnlyDictionary<CommandOption, string> values) => values.GetValueOrDefault(Authentication) == "entra";

    /// <summary>The passwords of the databases of a command, in order; <see langword="null"/> for one that comes from elsewhere.</summary>
    /// <param name="invocation">What the user asked for.</param>
    /// <param name="problems">Where to report what is wrong.</param>
    /// <param name="count">How many databases there are.</param>
    /// <param name="passwords">As many items as databases.</param>
    private bool TryReadPasswords(Invocation invocation, DiagnosticBag problems, int count, out ImmutableArray<string?> passwords)
    {
        var values = invocation.Values;
        passwords = [.. Enumerable.Repeat<string?>(null, count)];
        var isRead = values.ContainsKey(PasswordFromInput);
        Message? problem = values.GetValueOrDefault(Authentication, "password") is not ("password" or "entra") and var wrong ? CliMessages.UsageValue(Authentication.Name, wrong)
            : UsesTokens(values) && isRead ? CliMessages.UsageAuth()
            : null;
        if (problem is not null)
        {
            problems.Add(new(WrongArguments, null, CliMessages.PGDT0004(problem)));
            return false;
        }

        if (isRead)
        {
            passwords = [.. passwords.Select(_ => _input.ReadLine() ?? "")];
        }
        else if (UsesTokens(values) && count > 0)
        {
            try
            {
                var token = EntraToken.Get(_credential(), invocation.CancellationToken);
                passwords = [.. passwords.Select(_ => token)];
            }
            catch (AuthenticationFailedException exception)
            {
                problems.Add(new(NoToken, null, CliMessages.PGDT0026(exception.Message.ReplaceLineEndings(" ").TrimEnd('.'))));
                return false;
            }
        }

        return true;
    }
}
