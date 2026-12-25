using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Aggregates;
using PGDT.Elements.Indexes;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>Reads <c>CREATE FUNCTION</c>, <c>CREATE PROCEDURE</c> and the comments about them.</summary>
internal static class RoutineBinder
{
    /// <summary>PGDT1048: a clause that the routine cannot have.</summary>
    public static readonly DiagnosticDescriptor WrongClause = new("PGDT1048", DiagnosticSeverity.Error);

    /// <summary>PGDT1049: a clause that the routine must have.</summary>
    public static readonly DiagnosticDescriptor MissingClause = new("PGDT1049", DiagnosticSeverity.Error);

    /// <summary>PGDT1050: two arguments with the same name.</summary>
    public static readonly DiagnosticDescriptor RepeatedArgument = new("PGDT1050", DiagnosticSeverity.Error);

    /// <summary>PGDT1051: an argument without a default value after one that has one.</summary>
    public static readonly DiagnosticDescriptor MissingDefault = new("PGDT1051", DiagnosticSeverity.Error);

    /// <summary>PGDT1052: a setting whose value depends on the session that runs the script.</summary>
    public static readonly DiagnosticDescriptor CurrentSetting = new("PGDT1052", DiagnosticSeverity.Error);

    /// <summary>PGDT1053: a value that a clause cannot have.</summary>
    public static readonly DiagnosticDescriptor WrongValue = new("PGDT1053", DiagnosticSeverity.Error);

    /// <summary>PGDT1054: a body that PostgreSQL cannot read.</summary>
    public static readonly DiagnosticDescriptor BodySyntax = new("PGDT1054", DiagnosticSeverity.Error);

    // What only functions can have, and how a script says it.
    private static readonly ImmutableDictionary<string, string> FunctionClauses = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["window"] = "WINDOW",
        ["volatility"] = "IMMUTABLE, STABLE, VOLATILE",
        ["strict"] = "STRICT, CALLED ON NULL INPUT",
        ["leakproof"] = "LEAKPROOF",
        ["parallel"] = "PARALLEL",
        ["cost"] = "COST",
        ["rows"] = "ROWS",
        ["support"] = "SUPPORT",
    }.ToImmutableDictionary(StringComparer.Ordinal);

    /// <summary>The target of a comment on a routine.</summary>
    /// <param name="routine">The name and the types after <c>ON FUNCTION</c>.</param>
    /// <param name="kind">The only kind that the statement accepts, or <see langword="null"/>.</param>
    public static ElementTarget TargetOf(ObjectWithArgs routine, string? kind) => new(
        RoutineDefinition.Scope, new([.. routine.Objname.Select(part => part.String.Sval)]),
        routine.ArgsUnspecified ? null : string.Join(", ", routine.Objargs.Select(type => RoutineDefinition.WithoutLength(type.TypeName))))
    {
        Kind = kind,
        OtherKind = kind == FunctionKind.KindId ? AggregateKind.KindId : null,
    };

    /// <summary>Reads a definition.</summary>
    public static void Bind(CreateFunctionStmt create, string kind, ParsedStatement statement, BindingContext context)
    {
        var isProcedure = kind == ProcedureKind.KindId;
        ImmutableArray<FunctionParameter> parameters = [.. create.Parameters.Select(node => node.FunctionParameter)];
        ImmutableArray<RoutineArgument> arguments = [.. parameters.Select(parameter => new RoutineArgument(
            parameter.Name.Length == 0 ? null : parameter.Name, RoutineDefinition.WithoutLength(parameter.ArgType), RoutineArgument.ModeOf(parameter.Mode),
            parameter.Defexpr is null ? null : PostgresSqlParser.Instance.Deparse(parameter.Defexpr.Unwrap()!)))];
        string[] name = [.. create.Funcname.Select(part => part.String.Sval)];
        var id = new ElementId(kind, context.QualifyNew(name.Length > 1 ? name[^2] : null, name[^1]), RoutineDefinition.SignatureOf(arguments));
        var routine = context.Define(id, statement.GetNameSpanAfter(isProcedure ? "PROCEDURE" : "FUNCTION"));
        var reporter = new Reporter(id, statement, context);
        CheckArguments(parameters, isProcedure, reporter);
        routine.Set(RoutineDefinition.Arguments, RoutineArgument.ToValue(arguments));
        if (!isProcedure)
        {
            BindResult(create, arguments, routine, reporter);
        }

        BindOptions(create, isProcedure, routine, reporter);
        CheckSyntax(routine, reporter);
        if (create.SqlBody is null && routine.Get(RoutineDefinition.Language) is "sql" or "plpgsql")
        {
            routine.Set(RoutineDefinition.BodyPosition, BodyPosition.Of(statement, routine.Origin!.Span)?.ToString());
        }
    }

    /// <summary>PostgreSQL reads the text of these two languages when it creates the function.</summary>
    private static void CheckSyntax(ElementBuilder routine, Reporter reporter)
    {
        if (routine.Get(RoutineDefinition.Body) is null || RoutineText.Find(reporter.Statement) is not { } text)
        {
            return;
        }

        var errors = routine.Get(RoutineDefinition.Language) switch
        {
            "sql" => PostgresSqlParser.Instance.ParseScript(SourceText.From(text.Content))
                .Errors.Select(error => (error.Detail, Span: text.ToScript(error.Span))),
            "plpgsql" => PostgresSqlParser.Instance.ParsePlpgsql(reporter.Statement).Error is { } error ? [(error.Detail, error.Span)] : [],
            _ => Array.Empty<(string Detail, TextSpan Span)>(),
        };
        foreach (var (detail, span) in errors)
        {
            reporter.Context.Diagnostics.Add(new(BodySyntax, reporter.Context.Locate(span), RoutineMessages.PGDT1054(reporter.Id, detail)));
        }
    }

    private static void CheckArguments(ImmutableArray<FunctionParameter> parameters, bool isProcedure, Reporter reporter)
    {
        var hasDefault = false;
        for (var index = 0; index < parameters.Length; index++)
        {
            var parameter = parameters[index];
            var mode = RoutineArgument.ModeOf(parameter.Mode);
            var isInput = mode is not (RoutineArgument.Out or RoutineArgument.Table);
            if (parameter.ArgType.Setof)
            {
                reporter.Refuse(mode == RoutineArgument.Table ? "TABLE (SETOF)" : "(SETOF)", parameter.Location);
            }

            if (parameter.ArgType.PctType)
            {
                UnsupportedClause.Report("%TYPE", parameter.Location, reporter.Statement, reporter.Context);
            }

            // An argument that only goes in and one that only goes out can have the same name.
            if (parameter.Name.Length > 0 && parameters.Take(index).Any(other => other.Name == parameter.Name && !IsApart(other, parameter)))
            {
                reporter.Report(RepeatedArgument, RoutineMessages.PGDT1050(reporter.Id, parameter.Name), parameter.Location);
            }

            if (parameters.Take(index).Any(other => other.Mode == FunctionParameterMode.FuncParamVariadic) && (isInput || (isProcedure && mode == RoutineArgument.Out)))
            {
                reporter.Refuse("VARIADIC ..., ...", parameter.Location);
            }

            if (parameter.Defexpr is not null)
            {
                hasDefault = true;
                if (!isInput)
                {
                    reporter.Refuse("OUT ... DEFAULT", parameter.Location);
                }
            }
            else if (hasDefault && (isInput || isProcedure))
            {
                reporter.Report(MissingDefault, RoutineMessages.PGDT1051(index + 1, reporter.Id), parameter.Location);
            }
        }

        static bool IsApart(FunctionParameter one, FunctionParameter other)
        {
            return (IsIn(one) && IsOut(other)) || (IsOut(one) && IsIn(other));

            static bool IsIn(FunctionParameter parameter) => RoutineArgument.ModeOf(parameter.Mode) is RoutineArgument.In or RoutineArgument.Variadic;

            static bool IsOut(FunctionParameter parameter) => RoutineArgument.ModeOf(parameter.Mode) is RoutineArgument.Out or RoutineArgument.Table;
        }
    }

    private static void BindResult(CreateFunctionStmt create, ImmutableArray<RoutineArgument> arguments, ElementBuilder routine, Reporter reporter)
    {
        if (create.ReturnType is { PctType: true })
        {
            UnsupportedClause.Report("%TYPE", create.ReturnType.Location, reporter.Statement, reporter.Context);
        }

        var isTable = arguments.Any(argument => argument.Mode == RoutineArgument.Table);
        var returned = OutputOf(arguments);
        if (create.ReturnType is { } type && !isTable)
        {
            routine.Set(RoutineDefinition.Returns, RoutineDefinition.WithoutLength(type));
        }
        else if (returned is not null)
        {
            routine.Set(RoutineDefinition.Returns, returned);
        }
        else
        {
            reporter.Require("RETURNS");
            routine.Set(RoutineDefinition.Returns, "void");
        }

        if (isTable && arguments.Any(argument => argument.Mode is RoutineArgument.Out or RoutineArgument.InOut))
        {
            // The parser refuses it first.
            reporter.Refuse("OUT ... RETURNS TABLE", -1);
        }

        routine.Set(RoutineDefinition.ReturnsSet, isTable || create.ReturnType is { Setof: true });
    }

    /// <summary>The type of the result that the arguments give, or <see langword="null"/> when none is returned.</summary>
    public static string? OutputOf(ImmutableArray<RoutineArgument> arguments) => arguments.Where(argument => argument.Mode is RoutineArgument.Out or RoutineArgument.InOut or RoutineArgument.Table).Take(2).ToArray() switch
    {
        [] => null,
        [var only] => only.Type,
        _ => "record",
    };

    private static void BindOptions(CreateFunctionStmt create, bool isProcedure, ElementBuilder routine, Reporter reporter)
    {
        var options = StatementOptions.Read(create.Options.Where(option => option.DefElem.Defname != "set"), reporter.Statement, reporter.Context);
        if (isProcedure)
        {
            foreach (var option in options.Values.Where(option => FunctionClauses.ContainsKey(option.Defname)))
            {
                reporter.Refuse(FunctionClauses[option.Defname], option.Location);
            }
        }

        var language = options.TryGetValue("language", out var said) ? StorageParameters.ValueOf(said) : create.SqlBody is not null ? "sql" : null;
        if (language is null)
        {
            reporter.Require("LANGUAGE");
            language = "sql";
        }

        routine.Set(RoutineDefinition.Language, language);
        foreach (var (name, option) in options)
        {
            switch (name)
            {
                case "window":
                    routine.Set(RoutineDefinition.IsWindow, option.Arg.Boolean.Boolval);
                    break;
                case "volatility":
                    routine.Set(RoutineDefinition.Volatility, StorageParameters.ValueOf(option) is var volatility && volatility == "volatile" ? null : volatility);
                    break;
                case "strict":
                    routine.Set(RoutineDefinition.IsStrict, option.Arg.Boolean.Boolval);
                    break;
                case "security":
                    routine.Set(RoutineDefinition.IsSecurityDefiner, option.Arg.Boolean.Boolval);
                    break;
                case "leakproof":
                    routine.Set(RoutineDefinition.IsLeakproof, option.Arg.Boolean.Boolval);
                    break;
                case "parallel":
                    var parallel = StorageParameters.ValueOf(option);
                    if (parallel is not ("safe" or "restricted" or "unsafe"))
                    {
                        reporter.Report(WrongValue, RoutineMessages.PGDT1053(reporter.Id, parallel, "PARALLEL"), option.Location);
                    }

                    routine.Set(RoutineDefinition.Parallel, parallel == "unsafe" ? null : parallel);
                    break;
                case "cost":
                    routine.Set(RoutineDefinition.Cost, ReadNumber(option, "COST", RoutineDefinition.DefaultCostOf(language), reporter));
                    break;
                case "rows":
                    routine.Set(RoutineDefinition.Rows, ReadNumber(option, "ROWS", "1000", reporter));
                    if (!routine.Get(RoutineDefinition.ReturnsSet) && !isProcedure)
                    {
                        reporter.Refuse("ROWS", option.Location);
                    }

                    break;
                case "support":
                    routine.Set(RoutineDefinition.Support, new QualifiedName([.. option.Arg.List.Items.Select(part => part.String.Sval)]).ToString());
                    break;
                case "transform":
                    routine.Set(RoutineDefinition.Transforms, [.. option.Arg.List.Items.Select(type => RoutineDefinition.WithoutLength(type.TypeName))]);
                    break;
            }
        }

        BindSettings(create, routine, reporter);
        BindBody(create, options.GetValueOrDefault("as"), language, routine, reporter);
    }

    private static string? ReadNumber(DefElem option, string clause, string usual, Reporter reporter)
    {
        var text = StorageParameters.ValueOf(option);
        var number = RoutineDefinition.NumberOf(text);
        if (number is null || float.Parse(number, CultureInfo.InvariantCulture) <= 0)
        {
            reporter.Report(WrongValue, RoutineMessages.PGDT1053(reporter.Id, text, clause), option.Location);
        }

        return number == usual ? null : number;
    }

    private static void BindSettings(CreateFunctionStmt create, ElementBuilder routine, Reporter reporter)
    {
        // As PostgreSQL does it, one after the other.
        var settings = routine.Get(RoutineDefinition.Settings);
        foreach (var option in create.Options.Select(node => node.DefElem).Where(option => option.Defname == "set"))
        {
            var set = option.Arg.VariableSetStmt;
            var name = RoutineSettings.NameOf(set.Name);
            switch (set.Kind)
            {
                case VariableSetKind.VarSetValue when RoutineSettings.Read(set) is { } value:
                    settings = settings.SetItem(name, value);
                    break;
                case VariableSetKind.VarSetDefault or VariableSetKind.VarReset:
                    settings = settings.Remove(name);
                    break;
                case VariableSetKind.VarResetAll:
                    settings = settings.Clear();
                    break;
                case VariableSetKind.VarSetCurrent:
                    reporter.Report(CurrentSetting, RoutineMessages.PGDT1052(reporter.Id, name), option.Location);
                    break;
                default:
                    UnsupportedClause.Report($"SET {set.Name.ToUpperInvariant()}", option.Location, reporter.Statement, reporter.Context);
                    break;
            }
        }

        routine.Set(RoutineDefinition.Settings, settings);
    }

    private static void BindBody(CreateFunctionStmt create, DefElem? text, string language, ElementBuilder routine, Reporter reporter)
    {
        if (create.SqlBody is { } body)
        {
            if (text is not null)
            {
                reporter.Refuse("AS", text.Location);
            }

            if (language != "sql")
            {
                reporter.Refuse(body.ReturnStmt is null ? "BEGIN ATOMIC" : "RETURN", -1);
            }

            // PostgreSQL only stores queries.
            foreach (var other in RoutineBody.StatementsOf(body).Where(inside => inside is not ReturnStmt && (inside is CallStmt || !Queries.QueryAnalysis.CanRead(inside))).Select(inside => PostgresSqlParser.Instance.Deparse(inside).Split(' ')[0]).Distinct())
            {
                reporter.Refuse($"BEGIN ATOMIC ... {other}", -1);
            }

            routine.Set(RoutineDefinition.SqlBody, RoutineBody.ToSql(RoutineBody.StatementsOf(body)));
            return;
        }

        if (text is null)
        {
            reporter.Require("AS");
            return;
        }

        string[] parts = [.. text.Arg.List.Items.Select(part => part.String.Sval)];
        if (language == "c")
        {
            routine.Set(RoutineDefinition.Library, parts[0]).Set(RoutineDefinition.Body, parts.Length > 1 && parts[1] != "-" ? parts[1] : reporter.Id.Name.Name);
            return;
        }

        if (parts.Length > 1)
        {
            reporter.Refuse("AS ..., ...", text.Location);
        }

        routine.Set(RoutineDefinition.Body, RoutineBody.WithLineFeeds(parts[0]));
    }

    private sealed record Reporter(ElementId Id, ParsedStatement Statement, BindingContext Context)
    {
        public void Refuse(string clause, int location) => Report(WrongClause, RoutineMessages.PGDT1048(Id, clause), location);

        public void Require(string clause) => Report(MissingClause, RoutineMessages.PGDT1049(Id, clause), -1);

        public void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message, int location) =>
            Context.Diagnostics.Add(new(descriptor, Context.Locate((location < 0 ? null : Statement.GetTokenSpan(location)) ?? Statement.GetNameSpanAfter(Id.Kind == ProcedureKind.KindId ? "PROCEDURE" : "FUNCTION")), message));
    }
}
