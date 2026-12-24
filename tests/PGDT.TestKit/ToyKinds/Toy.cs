using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// Simplified element kinds. They prove that the contract of <c>PGDT.Core.Kinds</c> covers what real kinds need, and
/// let tests of the compiler, the comparison and the planner run without them.
/// </summary>
public static class Toy
{
    /// <summary>A warning.</summary>
    public static readonly DiagnosticDescriptor EmptyTable = new("PGDT9001", DiagnosticSeverity.Warning);

    /// <summary>An error.</summary>
    public static readonly DiagnosticDescriptor UnknownName = new("PGDT9002", DiagnosticSeverity.Error);

    /// <summary>An error about two statements.</summary>
    public static readonly DiagnosticDescriptor Conflict = new("PGDT9003", DiagnosticSeverity.Error);

    /// <summary>An error about a statement that no kind reads.</summary>
    public static readonly DiagnosticDescriptor Unsupported = new("PGDT9004", DiagnosticSeverity.Error);

    /// <summary>An error about two definitions.</summary>
    public static readonly DiagnosticDescriptor Duplicate = new("PGDT9005", DiagnosticSeverity.Error);

    /// <summary>An option that is true or false.</summary>
    public static readonly OptionDefinition<bool> DropColumns =
        OptionDefinition.Flag("dropColumnsNotInSource", OptionScope.Deployment, ToyMessages.ToyOptionDropColumns());

    /// <summary>An option that is a number.</summary>
    public static readonly OptionDefinition<int> LockTimeout =
        OptionDefinition.Number("lockTimeout", OptionScope.Deployment, ToyMessages.ToyOptionLockTimeout(), defaultValue: 30);

    /// <summary>An option with a few values.</summary>
    public static readonly OptionDefinition<ToyMode> Mode =
        OptionDefinition.Choice("largeTables", OptionScope.Deployment, ToyMessages.ToyOptionMode(), ToyMode.InPlace);

    /// <summary>An option that is a list.</summary>
    public static readonly OptionDefinition<System.Collections.Immutable.ImmutableArray<string>> Schemas =
        OptionDefinition.TextList("includeSchemas", OptionScope.Comparison, ToyMessages.ToyOptionSchemas());

    /// <summary>The names that tables, views and sequences share.</summary>
    public const string Relation = "toy-relation";

    /// <summary>The id of a table.</summary>
    public static ElementId Table(params string[] name) => new(ToyTableKind.KindId, new([.. name]));

    /// <summary>The id of a column.</summary>
    public static ElementId Column(ElementId table, string name) => new(ToyColumnKind.KindId, table.Name.Append(name));

    /// <summary>The one way in which toy kinds write a type.</summary>
    internal static string TypeText(TypeName type)
    {
        var text = PostgresSqlParser.Instance.Deparse(type);
        return text == "int" ? "integer" : text;
    }

    internal static Message UnknownNameMessage(QualifiedName name) => ToyMessages.PGDT9002(name);

    internal static Message ConflictMessage(string property, ElementId element) => ToyMessages.PGDT9003(property, element);

    internal static QualifiedName NameOf(RangeVar range) =>
        range.Schemaname.Length > 0 ? new(range.Schemaname, range.Relname) : new(range.Relname);

    /// <summary>The first name that nothing has, with a number at the end if needed.</summary>
    internal static QualifiedName FreeName(QualifiedName qualifier, string name, string scope, NamingContext context) => Enumerable.Range(0, int.MaxValue)
        .Select(number => qualifier.Append(number == 0 ? name : string.Create(CultureInfo.InvariantCulture, $"{name}{number}")))
        .First(candidate => !context.IsUsed(scope, candidate));

    /// <summary>The element that a name means, or an error.</summary>
    internal static ElementId? Find(QualifiedName name, ElementBuilder element, ResolutionContext context, string scope)
    {
        var found = context.Find(name, scope);
        if (found.IsEmpty)
        {
            context.Diagnostics.Add(new(UnknownName, element.Origin, UnknownNameMessage(name)));
            return null;
        }

        return found[0];
    }

    internal static TextSpan NameSpan(ParsedStatement statement, int location) => statement.GetNameSpan(location) ?? statement.Span;
}

/// <summary>The values of <see cref="Toy.Mode"/>.</summary>
public enum ToyMode
{
    /// <summary>The first value.</summary>
    InPlace,

    /// <summary>The second value.</summary>
    Copy,
}
