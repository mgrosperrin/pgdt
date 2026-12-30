using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Routines;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements;

/// <summary>
/// The list of options of <c>CREATE COLLATION</c>, <c>CREATE AGGREGATE</c> and others, read as PostgreSQL reads it: the
/// grammar accepts any name and any sort of value.
/// </summary>
internal sealed class ObjectDefinition
{
    /// <summary>PGDT1062: options that PostgreSQL does not accept together, or at all.</summary>
    public static readonly DiagnosticDescriptor WrongOption = new("PGDT1062", DiagnosticSeverity.Error);

    private readonly ImmutableDictionary<string, DefElem> _options;
    private readonly ParsedStatement _statement;
    private readonly BindingContext _context;
    private readonly ElementBuilder _element;
    private readonly Message _kind;

    /// <summary>Reads the options, and reports those that do not exist or that are there twice.</summary>
    /// <param name="options">The options.</param>
    /// <param name="known">Their possible names.</param>
    /// <param name="element">What they define.</param>
    /// <param name="kind">Its kind, for messages.</param>
    /// <param name="statement">What has the options.</param>
    /// <param name="context">Where to report.</param>
    public ObjectDefinition(IEnumerable<Node> options, ImmutableArray<string> known, ElementBuilder element, Message kind, ParsedStatement statement, BindingContext context)
    {
        (_element, _kind, _statement, _context) = (element, kind, statement, context);
        _options = StatementOptions.Read(options, statement, context);
        foreach (var option in _options.Values.Where(option => !known.Contains(option.Defname)).OrderBy(option => option.Location))
        {
            Report(ElementMessages.ReasonUnknownOption(option.Defname), option);
        }
    }

    /// <summary>The option with a name, or <see langword="null"/>.</summary>
    public DefElem? this[string name] => _options.GetValueOrDefault(name);

    /// <summary>Whether an option is there.</summary>
    public bool Has(string name) => _options.ContainsKey(name);

    /// <summary>Says why the object cannot be created.</summary>
    /// <param name="reason">A sentence.</param>
    /// <param name="option">The option that is wrong, or <see langword="null"/> for the whole statement.</param>
    public void Report(Message reason, DefElem? option = null)
    {
        var span = option is { Location: >= 0 } ? _statement.GetTokenSpan(option.Location) : null;
        _context.Diagnostics.Add(new(WrongOption, span is null ? _element.Origin : _context.Locate(span.Value), ElementMessages.PGDT1062(_element.Id, _kind, reason)));
    }

    /// <summary>Reports an option that is not there, and says whether it is.</summary>
    public bool Require(string name)
    {
        if (!Has(name))
        {
            Report(ElementMessages.ReasonMissingOption(name));
        }

        return Has(name);
    }

    /// <summary>The value of an option as a text (<c>defGetString</c>).</summary>
    public string? Text(string name)
    {
        if (this[name] is not { } option)
        {
            return null;
        }

        var text = TextOf(option.Arg);
        if (text is null)
        {
            Report(ElementMessages.ReasonOptionWithoutValue(name), option);
        }

        return text;
    }

    /// <summary>The value of an option as a name (<c>defGetQualifiedName</c>).</summary>
    public QualifiedName? Name(string name)
    {
        if (this[name] is not { } option)
        {
            return null;
        }

        ImmutableArray<string> parts = option.Arg switch
        {
            { TypeName: { } type } => [.. type.Names.Select(part => part.String.Sval)],
            { List: { } list } => [.. list.Items.Select(part => part.String?.Sval ?? "")],
            { String: { } text } => [text.Sval],
            _ => [],
        };

        // The parser accepts an empty text here, which is the name of nothing.
        if (parts.IsEmpty || parts.Contains(""))
        {
            Report(ElementMessages.ReasonOptionWithoutValue(name), option);
            return null;
        }

        return new(parts);
    }

    /// <summary>The value of an option as a type (<c>defGetTypeName</c>).</summary>
    public string? Type(string name)
    {
        switch (this[name])
        {
            case null:
                return null;
            case { Arg: { TypeName: { } type } }:
                return RoutineDefinition.WithoutLength(type);
            case { Arg: { String: { Sval.Length: > 0 } text } }:
                return SqlIdentifier.Quote(text.Sval);
            case var option:
                Report(ElementMessages.ReasonOptionWithoutValue(name), option);
                return null;
        }
    }

    /// <summary>The value of an option as a truth value (<c>defGetBoolean</c>).</summary>
    public bool? Flag(string name)
    {
        switch (this[name])
        {
            case null:
                return null;
            case { Arg: null }:
                return true;
            case { Arg: { Integer: { } number } } when number.Ival is 0 or 1:
                return number.Ival == 1;
            case var option:
                switch (TextOf(option.Arg)?.ToLowerInvariant())
                {
                    case "true" or "on":
                        return true;
                    case "false" or "off":
                        return false;
                    default:
                        Report(ElementMessages.ReasonOptionNotFlag(name), option);
                        return null;
                }
        }
    }

    /// <summary>A value as PostgreSQL writes it into a text.</summary>
    public static string? TextOf(Node? value) => value switch
    {
        { Integer: { } number } => number.Ival.ToString(CultureInfo.InvariantCulture),
        { Float: { } number } => number.Fval,
        { Boolean: { } flag } => flag.Boolval ? "true" : "false",
        { String: { } text } => text.Sval,
        { TypeName: { } type } => string.Join('.', type.Names.Select(part => part.String.Sval)),
        { List: { } list } => string.Join('.', list.Items.Select(part => part.String?.Sval)),
        { AStar: not null } => "*",
        _ => null,
    };
}
