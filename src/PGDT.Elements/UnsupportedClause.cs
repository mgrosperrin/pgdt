using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements;

/// <summary>Refuses what PGDT does not read yet: a part of a statement must never be lost without a word.</summary>
internal static class UnsupportedClause
{
    /// <summary>PGDT1021: a clause that PGDT does not support yet.</summary>
    public static readonly DiagnosticDescriptor Unsupported = new("PGDT1021", DiagnosticSeverity.Error);

    /// <summary>PGDT1026: a clause that the PostgreSQL version of the project does not have.</summary>
    public static readonly DiagnosticDescriptor NewerVersion = new("PGDT1026", DiagnosticSeverity.Error);

    /// <summary>Reports a clause that is newer than the PostgreSQL version of the project: the parser accepts it.</summary>
    /// <param name="version">The first version that has it.</param>
    /// <param name="clause">Its SQL key words.</param>
    /// <param name="location">Where it is, or a negative number when the parser does not say it.</param>
    /// <param name="statement">What has it.</param>
    /// <param name="context">Where to report.</param>
    public static void RequireVersion(int version, string clause, int location, ParsedStatement statement, BindingContext context)
    {
        if (context.Options.PostgresVersion < version)
        {
            var span = location < 0 ? null : statement.GetTokenSpan(location);
            context.Diagnostics.Add(new(NewerVersion, context.Locate(span ?? statement.Span), ElementMessages.PGDT1026(clause, version, context.Options.PostgresVersion)));
        }
    }

    /// <summary>Reports a clause.</summary>
    /// <param name="clause">Its SQL key words.</param>
    /// <param name="location">Where it is, or a negative number when the parser does not say it.</param>
    /// <param name="statement">What has it.</param>
    /// <param name="context">Where to report.</param>
    public static void Report(string clause, int location, ParsedStatement statement, BindingContext context)
    {
        var span = location < 0 ? null : statement.GetTokenSpan(location);
        context.Diagnostics.Add(new(Unsupported, context.Locate(span ?? statement.Span), ElementMessages.PGDT1021(clause)));
    }

    /// <summary>Reports <c>UNLOGGED</c>. Temporary objects are refused before.</summary>
    public static void CheckPersistence(RangeVar relation, ParsedStatement statement, BindingContext context)
    {
        if (relation.Relpersistence == "u")
        {
            Report("UNLOGGED", relation.Location, statement, context);
        }
    }
}
