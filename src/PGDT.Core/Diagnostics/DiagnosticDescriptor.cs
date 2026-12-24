namespace PGDT.Core.Diagnostics;

/// <summary>How serious a Diagnostic is.</summary>
public enum DiagnosticSeverity
{
    /// <summary>Something worth knowing.</summary>
    Info,

    /// <summary>Something that may be a mistake.</summary>
    Warning,

    /// <summary>Something that is certainly wrong: the command fails.</summary>
    Error,
}

/// <summary>What a Diagnostic is about: the thousands digit of its code.</summary>
public enum DiagnosticCategory
{
    /// <summary>PGDT0xxx: the tool itself, files.</summary>
    Tool = 0,

    /// <summary>PGDT1xxx: SQL syntax, unsupported statements.</summary>
    Syntax = 1,

    /// <summary>PGDT2xxx: names, references, meaning.</summary>
    Semantics = 2,

    /// <summary>PGDT3xxx: project, References, Package.</summary>
    Project = 3,

    /// <summary>PGDT4xxx: deployment, Data loss.</summary>
    Deployment = 4,

    /// <summary>PGDT5xxx: comparison, Unverifiable.</summary>
    Comparison = 5,

    /// <summary>PGDT9xxx: the tests of PGDT.</summary>
    Test = 9,
}

/// <summary>
/// A type of Diagnostic. Declare each one once, as a <c>public static readonly</c> field: <see cref="DiagnosticRegistry"/>
/// finds it. Its wording is the catalog message whose id is the code.
/// </summary>
public sealed class DiagnosticDescriptor
{
    private const string DocumentationRoot = "https://github.com/mgrosperrin/pgdt/blob/main/docs/user/diagnostics/";

    /// <summary>Creates a descriptor.</summary>
    /// <param name="code"><c>PGDT</c> and four digits. A code never changes meaning once released.</param>
    /// <param name="defaultSeverity">The severity unless the project changes it.</param>
    public DiagnosticDescriptor(string code, DiagnosticSeverity defaultSeverity)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (code.Length != 8 || !code.StartsWith("PGDT", StringComparison.Ordinal) || !code[4..].All(char.IsAsciiDigit)
            || !Enum.IsDefined((DiagnosticCategory)(code[4] - '0')))
        {
            throw new ArgumentException($"Not a Diagnostic code: {code}", nameof(code));
        }

        Code = code;
        DefaultSeverity = defaultSeverity;
    }

    /// <summary>The code.</summary>
    public string Code { get; }

    /// <summary>The severity unless the project changes it.</summary>
    public DiagnosticSeverity DefaultSeverity { get; }

    /// <summary>What the Diagnostic is about.</summary>
    public DiagnosticCategory Category => (DiagnosticCategory)(Code[4] - '0');

    /// <summary>The page that explains it.</summary>
    public Uri HelpLink => new($"{DocumentationRoot}{Code}.md");

    /// <inheritdoc />
    public override string ToString() => Code;
}
