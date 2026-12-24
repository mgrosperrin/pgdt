using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>Calls the PL/pgSQL parser, and works around what it cannot read.</summary>
/// <remarks>
/// libpg_query compiles the function without a catalog, and gives up on a type name qualified by a schema, on
/// <c>VARIADIC</c> parameters and on <c>%TYPE</c> parameters. The routine it receives is therefore a copy, in which
/// those types have temporary names. The lines of the body stay the same.
/// </remarks>
internal static partial class PlpgsqlReader
{
    public static PlpgsqlParseResult Parse(ParsedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        if (statement.Statement is not CreateFunctionStmt routine
            || FindOption(routine, "as") is not { } bodyOption
            || !IsPlpgsql(routine))
        {
            throw new ArgumentException("The statement is not a routine with a PL/pgSQL body.", nameof(statement));
        }

        var types = new TemporaryTypeNames();
        var copy = routine.Clone();
        ReplaceSignatureTypes(copy, types);
        var bodyText = FindOption(copy, "as")!.Arg.List.Items[0].String;
        bodyText.Sval = ReplaceDeclaredTypes(bodyText.Sval, types);

        var source = statement.Script.Source;
        var body = FindBody(statement, bodyOption.Location);
        var result = new PlpgsqlParseResult(source, body, types.Originals);

        if (!Parser.DeparseNode(copy).TryGetValue(out var sql, out var error)
            || !Parser.ParsePlpgsqlFunctions(sql).TryGetValue(out var functions, out error))
        {
            var message = types.Restore(error.Message ?? "");
            return IsLimit(message)
                ? new(source, body, types.Originals) { UnsupportedReason = message }
                : new(source, body, types.Originals)
                {
                    Error = new(SqlSyntaxErrorKind.Syntax, message, LocateError(result, error, body)),
                };
        }

        return new(source, body, types.Originals) { Function = functions[0] };
    }

    private static DefElem? FindOption(CreateFunctionStmt routine, string name) => routine.Options
        .Select(option => option.DefElem)
        .FirstOrDefault(option => option is not null && option.Defname == name);

    private static bool IsPlpgsql(CreateFunctionStmt routine) =>
        FindOption(routine, "language")?.Arg.String?.Sval is { } language
        && language.Equals("plpgsql", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// "Not implemented" is how libpg_query reports the parts of PostgreSQL it left out. The nesting limits are its
    /// own as well.
    /// </summary>
    private static bool IsLimit(string message) =>
        message.StartsWith("Not implemented", StringComparison.Ordinal)
        || message.StartsWith("stack depth limit", StringComparison.Ordinal)
        || message.StartsWith("memory exhausted", StringComparison.Ordinal);

    private static TextSpan LocateError(PlpgsqlParseResult result, Error error, TextSpan body)
    {
        var match = NearLine().Match(error.Context ?? "");
        return match.Success
            && int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var line)
                ? result.GetLineSpan(line)
                : body;
    }

    [GeneratedRegex("""near line ([0-9]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex NearLine();

    /// <summary>The characters of the body, without the quotes around it.</summary>
    private static TextSpan FindBody(ParsedStatement statement, int optionLocation)
    {
        var tokens = statement.Script.Tokens;
        var index = statement.GetTokenSpan(optionLocation) is { } keyword ? tokens.IndexAt(keyword.Start) : tokens.Count;
        while (index < tokens.Count && tokens[index].Kind != SqlTokenKind.StringLiteral)
        {
            index++;
        }

        if (index == tokens.Count)
        {
            return statement.Span;
        }

        var span = tokens[index].Span;
        var literal = tokens.TextOf(index);
        if (literal[0] == '$')
        {
            var delimiter = literal[1..].IndexOf('$') + 2;
            return TextSpan.FromBounds(span.Start + delimiter, span.End - delimiter);
        }

        var quote = literal.IndexOf('\'') + 1;
        return TextSpan.FromBounds(span.Start + quote, span.End - 1);
    }

    private static void ReplaceSignatureTypes(CreateFunctionStmt routine, TemporaryTypeNames types)
    {
        foreach (var parameter in routine.Parameters.Select(node => node.FunctionParameter))
        {
            // Defaults do not matter to the body, and may contain anything.
            parameter.Defexpr = null;
            ReplaceType(parameter.ArgType);
            if (parameter.Mode == FunctionParameterMode.FuncParamVariadic)
            {
                parameter.Mode = FunctionParameterMode.FuncParamIn;
            }
        }

        ReplaceType(routine.ReturnType);

        void ReplaceType(TypeName? type)
        {
            if (type is null || (!type.PctType && (type.Names.Count < 2 || type.Names[0].String.Sval == "pg_catalog")))
            {
                return;
            }

            var original = PgIdentifier.Quote([.. type.Names.Select(name => name.String.Sval)])
                + (type.PctType ? "%TYPE" : "");
            type.PctType = false;
            type.Names.Clear();
            type.Names.Add(new Node { String = new PgSqlParser.String { Sval = types.Add(original) } });
        }
    }

    /// <summary>Replaces the qualified type names of <c>DECLARE</c> sections and cursor parameters.</summary>
    private static string ReplaceDeclaredTypes(string body, TemporaryTypeNames types)
    {
        var tokens = SqlScanner.Scan(SourceText.From(body));
        var replaced = new StringBuilder(body.Length);
        var copied = 0;
        var isDeclaring = false;

        for (var index = Next(-1); index < tokens.Count; index = Next(index))
        {
            if (tokens.IsWord(index, "declare"))
            {
                isDeclaring = true;
            }
            else if (!isDeclaring)
            {
                continue;
            }
            else if (tokens.IsWord(index, "begin"))
            {
                isDeclaring = false;
            }
            else
            {
                index = ReadDeclaration(index);
            }
        }

        return replaced.Append(tokens.Source.Text, copied, tokens.Source.Length - copied).ToString();

        int Next(int index) => QualifiedName.NextSignificant(tokens, index);

        // Reads "name ... ;" and returns the index of the semicolon.
        int ReadDeclaration(int name)
        {
            var index = Next(name);
            index = tokens.IsWord(index, "constant") ? Next(index) : index;

            var cursor = tokens.IsWord(index, "no") ? Next(index) : index;
            cursor = tokens.IsWord(cursor, "scroll") ? Next(cursor) : cursor;
            if (tokens.IsWord(cursor, "cursor"))
            {
                index = Next(cursor);
                if (tokens.IsSymbol(index, "("))
                {
                    ReadCursorParameters(index);
                }
            }
            else if (!tokens.IsWord(index, "alias"))
            {
                ReplaceTypeAt(index);
            }

            while (index < tokens.Count && !tokens.IsSymbol(index, ";"))
            {
                index = Next(index);
            }

            return index;
        }

        void ReadCursorParameters(int open)
        {
            var depth = 0;
            for (var index = open; index < tokens.Count; index = Next(index))
            {
                if (tokens.IsSymbol(index, ")") && --depth == 0)
                {
                    return;
                }

                depth += tokens.IsSymbol(index, "(") ? 1 : 0;
                if (depth == 1 && (tokens.IsSymbol(index, "(") || tokens.IsSymbol(index, ",")))
                {
                    ReplaceTypeAt(Next(Next(index)));
                }
            }
        }

        void ReplaceTypeAt(int first)
        {
            if (first >= tokens.Count || !QualifiedName.IsNamePart(tokens[first].Kind))
            {
                return;
            }

            var last = QualifiedName.LastToken(tokens, first);
            var percent = Next(last);
            if (tokens.IsSymbol(percent, "%"))
            {
                // The parser reads name%TYPE and name%ROWTYPE, but not an array of them.
                var keyword = Next(percent);
                var suffix = Next(keyword);
                if (!tokens.IsSymbol(suffix, "[") && !tokens.IsWord(suffix, "array"))
                {
                    return;
                }

                last = keyword;
            }
            else if (last == first || tokens.IsWord(first, "pg_catalog"))
            {
                return;
            }

            var span = TextSpan.FromBounds(tokens[first].Span.Start, tokens[last].Span.End);
            var original = tokens.Source.GetText(span);
            replaced.Append(tokens.Source.Text, copied, span.Start - copied).Append(types.Add(original));

            // Error positions are line numbers: keep the lines of a name written on several.
            replaced.Append('\n', original.Count(character => character == '\n'));
            copied = span.End;
        }
    }

    private sealed class TemporaryTypeNames
    {
        private const string Prefix = "pgdt_type_";

        public Dictionary<string, string> Originals { get; } = new(StringComparer.Ordinal);

        public string Add(string original)
        {
            var name = Prefix + Originals.Count.ToString(CultureInfo.InvariantCulture);
            Originals.Add(name, original);
            return name;
        }

        public string Restore(string message) => message.Contains(Prefix, StringComparison.Ordinal)
            ? Originals.Reverse().Aggregate(
                message, (text, pair) => text.Replace(pair.Key, pair.Value, StringComparison.Ordinal))
            : message;
    }
}
