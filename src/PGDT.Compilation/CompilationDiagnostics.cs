using PGDT.Core.Diagnostics;

namespace PGDT.Compilation;

/// <summary>The Diagnostics of the compiler that do not belong to an element kind.</summary>
public static class CompilationDiagnostics
{
    /// <summary>PGDT0001: a file cannot be read.</summary>
    public static readonly DiagnosticDescriptor UnreadableFile = new("PGDT0001", DiagnosticSeverity.Error);

    /// <summary>PGDT0002: a file is not UTF-8.</summary>
    public static readonly DiagnosticDescriptor WrongEncoding = new("PGDT0002", DiagnosticSeverity.Error);

    /// <summary>PGDT1001: the grammar of PostgreSQL rejects the text.</summary>
    public static readonly DiagnosticDescriptor SyntaxError = new("PGDT1001", DiagnosticSeverity.Error);

    /// <summary>PGDT1002: a NUL character.</summary>
    public static readonly DiagnosticDescriptor NulCharacter = new("PGDT1002", DiagnosticSeverity.Error);

    /// <summary>PGDT1003: too deep for the parser.</summary>
    public static readonly DiagnosticDescriptor TooComplex = new("PGDT1003", DiagnosticSeverity.Error);

    /// <summary>PGDT1004: a command of psql.</summary>
    public static readonly DiagnosticDescriptor PsqlCommand = new("PGDT1004", DiagnosticSeverity.Error);

    /// <summary>PGDT1005: a statement that defines nothing, such as <c>INSERT</c>.</summary>
    public static readonly DiagnosticDescriptor NotADefinition = new("PGDT1005", DiagnosticSeverity.Error);

    /// <summary>PGDT1006: <c>DO</c>.</summary>
    public static readonly DiagnosticDescriptor DoBlock = new("PGDT1006", DiagnosticSeverity.Error);

    /// <summary>PGDT1007: <c>CREATE TABLE ... AS</c> or <c>SELECT INTO</c>.</summary>
    public static readonly DiagnosticDescriptor TableFromQuery = new("PGDT1007", DiagnosticSeverity.Error);

    /// <summary>PGDT1008: a temporary object.</summary>
    public static readonly DiagnosticDescriptor TemporaryObject = new("PGDT1008", DiagnosticSeverity.Error);

    /// <summary>PGDT1009: something that belongs to the server, such as a role.</summary>
    public static readonly DiagnosticDescriptor ServerObject = new("PGDT1009", DiagnosticSeverity.Error);

    /// <summary>PGDT1010: <c>BEGIN</c>, <c>COMMIT</c> and the like.</summary>
    public static readonly DiagnosticDescriptor TransactionControl = new("PGDT1010", DiagnosticSeverity.Error);

    /// <summary>PGDT1011: <c>SET search_path</c>.</summary>
    public static readonly DiagnosticDescriptor SetSearchPath = new("PGDT1011", DiagnosticSeverity.Error);

    /// <summary>PGDT1012: another <c>SET</c>, which has no effect.</summary>
    public static readonly DiagnosticDescriptor IgnoredSetting = new("PGDT1012", DiagnosticSeverity.Warning);

    /// <summary>PGDT1013: <c>DROP</c>.</summary>
    public static readonly DiagnosticDescriptor Drop = new("PGDT1013", DiagnosticSeverity.Error);

    /// <summary>PGDT1014: a new name or a new schema.</summary>
    public static readonly DiagnosticDescriptor Rename = new("PGDT1014", DiagnosticSeverity.Error);

    /// <summary>PGDT1015: an <c>ALTER</c> of what <c>CREATE</c> can say.</summary>
    public static readonly DiagnosticDescriptor Alter = new("PGDT1015", DiagnosticSeverity.Error);

    /// <summary>PGDT1016: a statement that no element kind reads.</summary>
    public static readonly DiagnosticDescriptor Unsupported = new("PGDT1016", DiagnosticSeverity.Error);

    /// <summary>PGDT1038: a base type, or a type without a definition.</summary>
    public static readonly DiagnosticDescriptor BaseType = new("PGDT1038", DiagnosticSeverity.Error);

    /// <summary>PGDT1044: a statement about what comes with an element, such as the type of the rows of a table.</summary>
    public static readonly DiagnosticDescriptor ComesWith = new("PGDT1044", DiagnosticSeverity.Error);

    /// <summary>PGDT2002: two definitions.</summary>
    public static readonly DiagnosticDescriptor Duplicate = new("PGDT2002", DiagnosticSeverity.Error);

    /// <summary>PGDT2003: a statement completes something that nothing defines.</summary>
    public static readonly DiagnosticDescriptor UnknownTarget = new("PGDT2003", DiagnosticSeverity.Error);

    /// <summary>PGDT2021: an element copies another one, which copies it.</summary>
    public static readonly DiagnosticDescriptor CopyOfItself = new("PGDT2021", DiagnosticSeverity.Error);

    /// <summary>PGDT2004: two statements disagree.</summary>
    public static readonly DiagnosticDescriptor Conflict = new("PGDT2004", DiagnosticSeverity.Error);

    /// <summary>PGDT2006: elements that need each other.</summary>
    public static readonly DiagnosticDescriptor DependencyCycle = new("PGDT2006", DiagnosticSeverity.Error);

    /// <summary>PGDT2008: something is defined in an object that cannot contain it.</summary>
    public static readonly DiagnosticDescriptor WrongParent = new("PGDT2008", DiagnosticSeverity.Error);

    /// <summary>PGDT3008: a referenced Package has what a script defines.</summary>
    public static readonly DiagnosticDescriptor AlreadyProvided = new("PGDT3008", DiagnosticSeverity.Error);

    /// <summary>PGDT3009: two referenced Packages have the same element.</summary>
    public static readonly DiagnosticDescriptor ProvidedTwice = new("PGDT3009", DiagnosticSeverity.Error);

    /// <summary>PGDT3010: a script changes what the project does not deploy.</summary>
    public static readonly DiagnosticDescriptor ExternalChange = new("PGDT3010", DiagnosticSeverity.Error);

    /// <summary>PGDT3011: a file is not a Package.</summary>
    public static readonly DiagnosticDescriptor InvalidPackage = new("PGDT3011", DiagnosticSeverity.Error);

    /// <summary>PGDT3012: a merged Package needs what the project does not know.</summary>
    public static readonly DiagnosticDescriptor MissingFromPackage = new("PGDT3012", DiagnosticSeverity.Error);

    /// <summary>PGDT3013: a name means two Packages.</summary>
    public static readonly DiagnosticDescriptor SamePackageName = new("PGDT3013", DiagnosticSeverity.Error);

    /// <summary>PGDT3014: a Package for a newer version of PostgreSQL.</summary>
    public static readonly DiagnosticDescriptor PackageOfNewerPostgres = new("PGDT3014", DiagnosticSeverity.Error);

    /// <summary>PGDT3015: a Package needs an extension that PGDT does not know.</summary>
    public static readonly DiagnosticDescriptor UnknownExtensionOfPackage = new("PGDT3015", DiagnosticSeverity.Warning);

    /// <summary>PGDT3016: a Catalog pack is not the one of the version that the project asks for.</summary>
    public static readonly DiagnosticDescriptor PackOfOtherExtensionVersion = new("PGDT3016", DiagnosticSeverity.Warning);
}
