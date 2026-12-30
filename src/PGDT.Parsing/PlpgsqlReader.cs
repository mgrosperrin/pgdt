using System.Collections.Frozen;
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
/// takes all unknown types for records, and the second one those whose fields are used. An error that depends on the
/// guess is a limit of this class, not a mistake in the body.
/// </para>
/// </remarks>
internal sealed partial class PlpgsqlReader
{
    private const string TemporaryPrefix = "pgdt_type_";

    // The reserved words of PL/pgSQL (pl_reserved_kwlist.h), which cannot start a declaration.
    private static readonly FrozenSet<string> ReservedWords = FrozenSet.Create(
        StringComparer.OrdinalIgnoreCase,
        "all", "begin", "by", "case", "declare", "else", "end", "execute", "for", "foreach", "from", "if", "in", "into",
        "loop", "not", "null", "or", "strict", "then", "to", "using", "when", "while");

    private readonly CreateFunctionStmt _routine;
    private readonly string _body;
    private readonly TokenList _tokens;
    private readonly Dictionary<string, bool> _unknownTypes = new(StringComparer.Ordinal);

    private bool _hasGuessedRecord;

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
        var body = new RoutineText(statement, bodyOption.Location, reader._body);
        var variables = new List<PlpgsqlVariable>();

        var function = reader.TryParse(reader._tokens.Count, guessScalars: false, variables, out var error);
        var isDoubtful = false;
        if (error is not null && !IsLimit(error.Message))
        {
            function = reader.TryParse(reader._tokens.Count, guessScalars: true, variables: null, out var secondError);
            isDoubtful = secondError?.Message != error.Message
                || (reader._hasGuessedRecord && RecordNotAllowed().IsMatch(error.Message));
            error = secondError;
        }

        var result = new PlpgsqlParseResult(body, reader._tokens, [.. variables.Select(variable => variable with
        {
            TypeSpan = body.ToScript(variable.TypeSpan),
            BodySpan = variable.TypeSpan,
        })]);
        if (error is null)
        {
            return result with { Function = function };
        }

        return isDoubtful || IsLimit(error.Message)
            ? result with { UnsupportedReason = error.Message }
            : result with
            {
                Error = new(SqlSyntaxErrorKind.Syntax, error.Message, reader.LocateError(error, body)),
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
        || message.StartsWith("libpg_query returned", StringComparison.Ordinal)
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

        // The parser gives the first part of the name to the outer block, and PostgreSQL gives the last one.
        while (copy.Funcname.Count > 1)
        {
            copy.Funcname.RemoveAt(0);
        }

        ReplaceSignatureTypes(copy, types, guessScalars);
        FindOption(copy, "as")!.Arg.List.Items[0].String.Sval = ReplaceDeclaredTypes(types, guessScalars, count, variables);

        if (Parser.ParsePlpgsqlFunctions(Deparser.Deparse(copy)).TryGetValue(out var functions, out var failure))
        {
            error = null;
            return functions[0];
        }

        _hasGuessedRecord = types.HasRecord;
        var line = NearLine().Match(failure.Context ?? "");
        error = new(
            types.Restore(failure.Message ?? ""),
            line.Success ? int.Parse(line.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture) : 1);
        return null;
    }

    [GeneratedRegex("""near line ([0-9]{1,9})""", RegexOptions.CultureInvariant)]
    private static partial Regex NearLine();

    [GeneratedRegex("""^record variable cannot be part of|is not a scalar variable$|^syntax error at or near ","$|^collations are not supported""", RegexOptions.CultureInvariant)]
    private static partial Regex RecordNotAllowed();

    [GeneratedRegex("""( at or near "(?<token>.*)"$)|(^"(?<token>.*)" is not a known variable$)""", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex BlamedToken();

    /// <summary>
    /// The parser only gives the line where the last complete statement started. It reads the body once, from start
    /// to end, so the shortest beginning of the body that gives the same error ends where the parser noticed it.
    /// </summary>
    private TextSpan LocateError(ReaderError error, RoutineText body)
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
            TryParse(middle + 1, guessScalars: true, variables: null, out var other);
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

        var hasBegun = false;
        var previous = -1;

        for (var index = Next(-1); index < count; previous = index, index = Next(index))
        {
            // After the first BEGIN, the word can also be the name of a column.
            if (tokens.IsWord(index, "declare") && (!hasBegun || StartsStatement(previous))
                && Next(index) < count && !ReservedWords.Contains(tokens.TextOf(Next(index)).ToString()))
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
                hasBegun = true;
            }
            else
            {
                index = ReadDeclaration(index);
            }
        }

        var end = count == tokens.Count ? _body.Length : count == 0 ? 0 : tokens[count - 1].Span.End;
        replaced.Append(_body, copied, end - copied);

        // The deparser refuses a body that ends with a dollar sign.
        return replaced.Append(replaced.Length > 0 && replaced[^1] == '$' ? "\n" : "").ToString();

        int Next(int index) => Math.Min(QualifiedName.NextSignificant(tokens, index), count);

        bool StartsStatement(int previous) =>
            tokens.IsSymbol(previous, ";") || tokens.IsSymbol(previous, ">>")
            || tokens.IsWord(previous, "begin") || tokens.IsWord(previous, "then")
            || tokens.IsWord(previous, "else") || tokens.IsWord(previous, "loop");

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
                var known = variables?.Count ?? 0;
                ReadType(name, index, variables);
                RemoveCollation(index, known);
            }

            while (index < count && !tokens.IsSymbol(index, ";"))
            {
                index = Next(index);
            }

            return index;
        }

        // The parser cannot look a collation up, and the body does not depend on it.
        void RemoveCollation(int type, int known)
        {
            if (type >= count)
            {
                return;
            }

            // The name of a type can end with this word.
            var collate = Next(EndOfType(QualifiedName.LastToken(tokens, type)));
            var name = Next(collate);
            if (tokens.IsWord(collate, "collate") && name < count && QualifiedName.IsNamePart(tokens[name].Kind))
            {
                var last = QualifiedName.LastToken(tokens, name);
                var span = SpanOf(collate, last);
                Replace(TextSpan.FromBounds(span.Start, Math.Min(span.End, tokens[count - 1].Span.End)), "");
                if (known < variables?.Count && last < count)
                {
                    variables[known] = variables[known] with { Collation = tokens.Source.GetText(SpanOf(name, last)), CollationSpan = SpanOf(name, last) };
                }
            }
        }

        void Replace(TextSpan span, string text)
        {
            replaced.Append(_body, copied, span.Start - copied).Append(text);

            // Error positions are line numbers: keep the lines of what was written on several.
            replaced.Append('\n', tokens.Source.GetText(span).Count(character => character == '\n'));
            copied = span.End;
        }

        void ReadCursorParameters(int open)
        {
            var depth = 0;
            for (var index = open; index < count && !tokens.IsSymbol(index, ";"); index = Next(index))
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
            var name = NameOf(variable);

            // The parser takes t%ROWTYPE and t.a%TYPE for scalars.
            var isRow = hasPercent && (tokens.IsWord(Next(Next(last)), "rowtype") || UsesFieldsOf(name));
            last = hasPercent ? Next(Next(last)) : last;
            if (hasPercent && !tokens.IsWord(last, "type") && !tokens.IsWord(last, "rowtype"))
            {
                return;
            }

            var hasModifier = !hasPercent && tokens.IsSymbol(Next(last), "(");
            last = hasModifier ? ClosingParenthesis(Next(last)) : last;
            var beforeArray = last;
            last = SkipArray(last);
            if (last >= count)
            {
                return;
            }

            var span = SpanOf(first, last);
            if (found is not null)
            {
                var wholeSpan = SpanOf(first, EndOfType(last));
                found.Add(new(name, tokens.Source.GetText(wholeSpan), wholeSpan));
            }

            var isArray = last > beforeArray;
            var isQualified = lastOfName > first && !tokens.IsWord(first, "pg_catalog");
            if (hasPercent
                ? !isArray && !isRow
                : !isQualified && !((guessScalars || isArray) && lastOfName == first
                    && IsUnknown(tokens.Source.GetText(SpanOf(first, lastOfName)))))
            {
                return;
            }

            var isScalar = isArray || hasModifier || (guessScalars && !isRow && !UsesFieldsOf(name));
            Replace(span, types.Add(tokens.Source.GetText(span), isScalar));
        }

        // Some types of PostgreSQL have several words, such as "timestamp(3) with time zone". The end is where
        // PL/pgSQL itself stops reading a type.
        int EndOfType(int last)
        {
            var depth = 0;
            for (var index = Next(last); index < count; index = Next(index))
            {
                if (tokens.IsSymbol(index, ";")
                    || (depth == 0 && (tokens.IsSymbol(index, ":=") || tokens.IsSymbol(index, "=")
                        || tokens.IsWord(index, "default") || tokens.IsWord(index, "not") || tokens.IsWord(index, "collate"))))
                {
                    break;
                }

                depth += tokens.IsSymbol(index, "(") ? 1 : tokens.IsSymbol(index, ")") ? -1 : 0;
                last = index;
            }

            return last;
        }

        TextSpan SpanOf(int first, int last) => TextSpan.FromBounds(tokens[first].Span.Start, tokens[last].Span.End);

        // Where the parenthesis is not closed, there is no type to replace: the parser refuses the declaration.
        int ClosingParenthesis(int open)
        {
            var index = open;
            while (index < count && !tokens.IsSymbol(index, ")"))
            {
                index = tokens.IsSymbol(index, ";") ? count : Next(index);
            }

            return index;
        }

        // Reads "[]", "[4]" as many times as there are, "ARRAY" and "ARRAY[4]". Anything else is not a type either.
        int SkipArray(int last)
        {
            last = tokens.IsWord(Next(last), "array") ? Next(last) : last;
            while (tokens.IsSymbol(Next(last), "["))
            {
                var size = Next(Next(last));
                last = size < count && tokens[size].Kind == SqlTokenKind.NumericLiteral ? Next(size) : size;
                if (last < count && !tokens.IsSymbol(last, "]"))
                {
                    return count;
                }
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

    private string NameOf(int index) => NameOf(_tokens, index);

    /// <summary>A name as the parser gives it: folded unless it is quoted.</summary>
    internal static string NameOf(TokenList tokens, int index)
    {
        var text = tokens.TextOf(index);
        return text[0] == '"'
            ? text[1..^1].ToString().Replace("\"\"", "\"", StringComparison.Ordinal)
            : IdentifierRules.Fold(text.ToString());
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

        public bool HasRecord { get; private set; }

        public string Add(string original, bool isScalar)
        {
            HasRecord |= !isScalar;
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
