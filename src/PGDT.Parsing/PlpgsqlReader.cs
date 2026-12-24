using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>Calls the PL/pgSQL parser, and works around what it cannot read.</summary>
/// <remarks>
/// <para>
/// libpg_query compiles the routine without a catalog. It gives up on a type name qualified by a schema, on
/// <c>VARIADIC</c> parameters and on <c>%TYPE</c> parameters, and takes every type it does not know for a composite
/// one. The routine it receives is therefore a copy, in which those types have temporary names. The lines of the
/// body stay the same.
/// </para>
/// <para>
/// A temporary name is written so that the variable is either a record (<c>v pgdt_type_0</c>) or a scalar
/// (<c>v pgdt_type_0.x%TYPE</c>). A name alone does not tell a composite type from an enum, so the first attempt
/// takes all unknown types for records, and the second one those whose fields are used.
/// </para>
/// </remarks>
internal sealed partial class PlpgsqlReader
{
    private const string TemporaryPrefix = "pgdt_type_";

    // What the parser says when a record stands where only a scalar is allowed.
    private const string RecordInList = "record variable cannot be part of multiple-item INTO list";

    private readonly CreateFunctionStmt _routine;
    private readonly string _body;
    private readonly TokenList _tokens;
    private readonly Dictionary<string, bool> _unknownTypes = new(StringComparer.Ordinal);

    private PlpgsqlReader(CreateFunctionStmt routine)
    {
        _routine = routine;
        _body = FindOption(routine, "as")!.Arg.List.Items[0].String.Sval;
        _tokens = SqlScanner.Scan(SourceText.From(_body));
    }

    public static PlpgsqlParseResult Parse(ParsedStatement statement)
    {
        ArgumentNullException.ThrowIfNull(statement);
        if (statement.Statement is not CreateFunctionStmt routine
            || FindOption(routine, "as") is not { } bodyOption
            || !IsPlpgsql(routine))
        {
            throw new ArgumentException("The statement is not a routine with a PL/pgSQL body.", nameof(statement));
        }

        var reader = new PlpgsqlReader(routine);
        var body = new PlpgsqlBody(statement, bodyOption.Location, reader._body);
        var variables = new List<PlpgsqlVariable>();

        var guessScalars = false;
        var function = reader.TryParse(reader._tokens.Count, guessScalars, variables, out var error);
        if (error?.Message == RecordInList)
        {
            guessScalars = true;
            function = reader.TryParse(reader._tokens.Count, guessScalars, variables: null, out error);
        }

        var result = new PlpgsqlParseResult(body, [.. variables.Select(variable => variable with
        {
            TypeSpan = body.ToScript(variable.TypeSpan),
        })]);
        if (error is null)
        {
            return result with { Function = function };
        }

        // With a guess on every type, these errors may come from the guess.
        return IsLimit(error.Message) || (guessScalars && (error.Message == RecordInList || UnknownField().IsMatch(error.Message)))
            ? result with { UnsupportedReason = error.Message }
            : result with
            {
                Error = new(SqlSyntaxErrorKind.Syntax, error.Message, reader.LocateError(error, guessScalars, body)),
            };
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

    /// <summary>
    /// Parses the first tokens of the body. Adds the variables found to a list when there is one.
    /// </summary>
    private PlpgsqlFunction? TryParse(
        int count, bool guessScalars, List<PlpgsqlVariable>? variables, out ReaderError? error)
    {
        var types = new TemporaryTypeNames();
        var copy = _routine.Clone();
        ReplaceSignatureTypes(copy, types, guessScalars);
        FindOption(copy, "as")!.Arg.List.Items[0].String.Sval = ReplaceDeclaredTypes(types, guessScalars, count, variables);

        if (Parser.DeparseNode(copy).TryGetValue(out var sql, out var failure)
            && Parser.ParsePlpgsqlFunctions(sql).TryGetValue(out var functions, out failure))
        {
            error = null;
            return functions[0];
        }

        var line = NearLine().Match(failure.Context ?? "");
        error = new(
            types.Restore(failure.Message ?? ""),
            line.Success ? int.Parse(line.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 1);
        return null;
    }

    [GeneratedRegex("""near line ([0-9]{1,9})""", RegexOptions.CultureInvariant)]
    private static partial Regex NearLine();

    [GeneratedRegex("""^".+\..+" is not a known variable$""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex UnknownField();

    [GeneratedRegex("""( at or near "(?<token>.*)"$)|(^"(?<token>.*)" is not a known variable$)""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex BlamedToken();

    /// <summary>
    /// The parser only gives the line where the last complete statement started. It reads the body once, from start
    /// to end, so the shortest beginning of the body that gives the same error ends where the parser noticed it.
    /// </summary>
    private TextSpan LocateError(ReaderError error, bool guessScalars, PlpgsqlBody body)
    {
        if (_tokens.Count == 0 || error.Message.EndsWith("at end of input", StringComparison.Ordinal))
        {
            // Any beginning of a body gives this error.
            return body.GetLineSpan(error.Line);
        }

        var low = 0;
        var high = _tokens.Count - 1;
        while (low < high)
        {
            var middle = (low + high) / 2;
            TryParse(middle + 1, guessScalars, variables: null, out var other);
            if (other?.Message == error.Message)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        // An embedded query is checked once its end is known: the token to blame may come before.
        var blamed = low;
        if (BlamedToken().Match(error.Message) is { Success: true } match)
        {
            while (blamed >= 0 && !_tokens.TextOf(blamed).Equals(match.Groups["token"].Value, StringComparison.OrdinalIgnoreCase))
            {
                blamed--;
            }
        }

        return body.ToScript(_tokens[blamed < 0 ? low : blamed].Span);
    }

    private void ReplaceSignatureTypes(CreateFunctionStmt routine, TemporaryTypeNames types, bool guessScalars)
    {
        foreach (var parameter in routine.Parameters.Select(node => node.FunctionParameter))
        {
            // Defaults do not matter to the body, and may contain anything.
            parameter.Defexpr = null;
            ReplaceType(parameter.ArgType, parameter.Name);
            if (parameter.Mode == FunctionParameterMode.FuncParamVariadic)
            {
                parameter.Mode = FunctionParameterMode.FuncParamIn;
            }
        }

        ReplaceType(routine.ReturnType, variable: null);

        void ReplaceType(TypeName? type, string? variable)
        {
            if (type is null || !NeedsReplacement(type))
            {
                return;
            }

            // The name%TYPE form is not allowed here: any scalar the parser knows will do.
            var isScalar = type.PctType || type.ArrayBounds.Count > 0 || type.Typmods.Count > 0
                || (guessScalars && variable is not null && !UsesFieldsOf(variable));
            var original = PgIdentifier.Quote([.. type.Names.Select(name => name.String.Sval)]);
            type.PctType = false;
            type.ArrayBounds.Clear();
            type.Typmods.Clear();
            type.Names.Clear();
            type.Names.Add(new Node { String = new() { Sval = isScalar ? "text" : types.Add(original, isScalar: false) } });
        }

        bool NeedsReplacement(TypeName type) =>
            type.PctType
            || (type.Names.Count > 1
                ? type.Names[0].String.Sval != "pg_catalog"
                : (guessScalars || type.ArrayBounds.Count > 0) && IsUnknown(PgIdentifier.Quote(type.Names[0].String.Sval)));
    }

    /// <summary>Replaces the type names of <c>DECLARE</c> sections and cursor parameters.</summary>
    private string ReplaceDeclaredTypes(
        TemporaryTypeNames types, bool guessScalars, int count, List<PlpgsqlVariable>? variables)
    {
        var tokens = _tokens;
        var replaced = new StringBuilder(_body.Length);
        var copied = 0;
        var isDeclaring = false;

        for (var index = Next(-1); index < count; index = Next(index))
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

        var end = count == tokens.Count ? _body.Length : count == 0 ? 0 : tokens[count - 1].Span.End;
        return replaced.Append(_body, copied, end - copied).ToString();

        int Next(int index) => Math.Min(QualifiedName.NextSignificant(tokens, index), count);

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
                ReadType(name, index, variables);
            }

            while (index < count && !tokens.IsSymbol(index, ";"))
            {
                index = Next(index);
            }

            return index;
        }

        void ReadCursorParameters(int open)
        {
            var depth = 0;
            for (var index = open; index < count; index = Next(index))
            {
                if (tokens.IsSymbol(index, ")") && --depth == 0)
                {
                    return;
                }

                depth += tokens.IsSymbol(index, "(") ? 1 : 0;
                if (depth == 1 && (tokens.IsSymbol(index, "(") || tokens.IsSymbol(index, ",")))
                {
                    ReadType(Next(index), Next(Next(index)), found: null);
                }
            }
        }

        void ReadType(int variable, int first, List<PlpgsqlVariable>? found)
        {
            if (first >= count
                || !QualifiedName.IsNamePart(tokens[variable].Kind) || !QualifiedName.IsNamePart(tokens[first].Kind))
            {
                return;
            }

            var lastOfName = QualifiedName.LastToken(tokens, first);
            var last = lastOfName;
            var hasPercent = tokens.IsSymbol(Next(last), "%");
            last = hasPercent ? Next(Next(last)) : last;
            var hasModifier = !hasPercent && tokens.IsSymbol(Next(last), "(");
            last = hasModifier ? ClosingParenthesis(Next(last)) : last;
            var beforeArray = last;
            last = SkipArray(last);
            if (last >= count)
            {
                return;
            }

            var span = SpanOf(first, last);
            var name = NameOf(variable);
            found?.Add(new(name, tokens.Source.GetText(span), span));

            var isArray = last > beforeArray;
            var isQualified = lastOfName > first && !tokens.IsWord(first, "pg_catalog");
            if (hasPercent
                ? !isArray
                : !isQualified && !((guessScalars || isArray) && lastOfName == first
                    && IsUnknown(tokens.Source.GetText(SpanOf(first, lastOfName)))))
            {
                return;
            }

            var isScalar = isArray || hasModifier || (guessScalars && !UsesFieldsOf(name));
            var original = tokens.Source.GetText(span);
            replaced.Append(_body, copied, span.Start - copied).Append(types.Add(original, isScalar));

            // Error positions are line numbers: keep the lines of a name written on several.
            replaced.Append('\n', original.Count(character => character == '\n'));
            copied = span.End;
        }

        TextSpan SpanOf(int first, int last) => TextSpan.FromBounds(tokens[first].Span.Start, tokens[last].Span.End);

        int ClosingParenthesis(int open)
        {
            var index = open;
            while (index < count && !tokens.IsSymbol(index, ")"))
            {
                index = Next(index);
            }

            return index;
        }

        // Reads "[]", "[4]" as many times as there are, "ARRAY" and "ARRAY[4]".
        int SkipArray(int last)
        {
            last = tokens.IsWord(Next(last), "array") ? Next(last) : last;
            while (tokens.IsSymbol(Next(last), "["))
            {
                do
                {
                    last = Next(last);
                }
                while (last < count && !tokens.IsSymbol(last, "]"));
            }

            return last;
        }
    }

    /// <summary>Whether the body contains <c>variable.</c> anywhere.</summary>
    private bool UsesFieldsOf(string variable)
    {
        for (var index = 0; index < _tokens.Count - 1; index++)
        {
            if (_tokens.IsSymbol(index + 1, ".")
                && QualifiedName.IsNamePart(_tokens[index].Kind)
                && NameOf(index) == variable)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>A name as the parser gives it: folded to lower case unless it is quoted.</summary>
    private string NameOf(int index)
    {
        var text = _tokens.TextOf(index);
        return text[0] == '"'
            ? text[1..^1].ToString().Replace("\"\"", "\"", StringComparison.Ordinal)
            : text.ToString().ToLowerInvariant();
    }

    /// <summary>
    /// Whether the parser does not know a type. Its array is then refused, while the array of a type it knows is not.
    /// </summary>
    private bool IsUnknown(string typeName)
    {
        if (!_unknownTypes.TryGetValue(typeName, out var isUnknown))
        {
            isUnknown = !typeName.Equals("record", StringComparison.OrdinalIgnoreCase)
                && !Parser.ParsePlpgsqlFunctions(
                    $"CREATE FUNCTION f() RETURNS void LANGUAGE plpgsql AS $pgdt$ DECLARE v {typeName}[]; BEGIN END $pgdt$").IsSuccess;
            _unknownTypes.Add(typeName, isUnknown);
        }

        return isUnknown;
    }

    private sealed record ReaderError(string Message, int Line);

    private sealed class TemporaryTypeNames
    {
        private readonly List<(string Temporary, string Original)> _names = [];

        public string Add(string original, bool isScalar)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"{TemporaryPrefix}{_names.Count}");
            _names.Add((name, original));
            return isScalar ? name + ".x%TYPE" : name;
        }

        /// <summary>Puts the original names back in a message; the last ones first, as 10 starts like 1.</summary>
        public string Restore(string message) => message.Contains(TemporaryPrefix, StringComparison.Ordinal)
            ? Enumerable.Reverse(_names).Aggregate(message, (text, name) => text
                .Replace(name.Temporary + ".x%TYPE", name.Original, StringComparison.Ordinal)
                .Replace(name.Temporary, name.Original, StringComparison.Ordinal))
            : message;
    }
}
