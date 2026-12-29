using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Routines;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Aggregates;

/// <summary>An aggregate, such as a sum. It shares the names of functions, and its id has the types of its arguments.</summary>
public sealed class AggregateKind : DefinedObjectKind, ISignatureResolver, IReferenceResolver, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "aggregate";

    private const string ReadOnly = "read_only", Shareable = "shareable", ReadWrite = "read_write";

    /// <summary>The arguments, as those of a function.</summary>
    public static readonly ElementProperty<ImmutableArray<PropertyValue>> Arguments = ElementProperty.List("arguments", AggregateMessages.AggregatePropertyArguments());

    /// <summary>For an ordered-set aggregate, how many arguments come before <c>ORDER BY</c>.</summary>
    public static readonly ElementProperty<long?> DirectCount = ElementProperty.Number("directCount", AggregateMessages.AggregatePropertyDirectCount());

    /// <summary>Whether the direct arguments are a row to place among the others.</summary>
    public static readonly ElementProperty<bool> IsHypothetical = ElementProperty.Flag("isHypothetical", AggregateMessages.AggregatePropertyIsHypothetical());

    /// <summary>The function called for each row.</summary>
    public static readonly ElementProperty<string?> TransitionFunction = Function("transitionFunction", "SFUNC");

    /// <summary>The type of the state between two rows.</summary>
    public static readonly ElementProperty<string?> StateType = Option("stateType", "STYPE");

    /// <summary>The size of the state in bytes, for the planner.</summary>
    public static readonly ElementProperty<long?> StateSpace = ElementProperty.Number("stateSpace", AggregateMessages.AggregatePropertyOption("SSPACE"));

    /// <summary>The function that makes the result from the state.</summary>
    public static readonly ElementProperty<string?> FinalFunction = Function("finalFunction", "FINALFUNC");

    /// <summary>Whether the final function also has the types of the arguments.</summary>
    public static readonly ElementProperty<bool> HasFinalExtra = ElementProperty.Flag("hasFinalExtra", AggregateMessages.AggregatePropertyOption("FINALFUNC_EXTRA"));

    /// <summary>What the final function does to the state, when it is not the usual thing.</summary>
    public static readonly ElementProperty<string?> FinalModify = Option("finalModify", "FINALFUNC_MODIFY");

    /// <summary>The function that makes one state from two.</summary>
    public static readonly ElementProperty<string?> CombineFunction = Function("combineFunction", "COMBINEFUNC");

    /// <summary>The function that writes the state to another process.</summary>
    public static readonly ElementProperty<string?> SerialFunction = Function("serialFunction", "SERIALFUNC");

    /// <summary>The function that reads it.</summary>
    public static readonly ElementProperty<string?> DeserialFunction = Function("deserialFunction", "DESERIALFUNC");

    /// <summary>The state before the first row.</summary>
    public static readonly ElementProperty<string?> InitialState = Option("initialState", "INITCOND");

    /// <summary>The function called for each row, when the window moves.</summary>
    public static readonly ElementProperty<string?> MovingTransitionFunction = Function("movingTransitionFunction", "MSFUNC");

    /// <summary>The function called for each row that leaves the window.</summary>
    public static readonly ElementProperty<string?> MovingInverseFunction = Function("movingInverseFunction", "MINVFUNC");

    /// <summary>The type of the state, when the window moves.</summary>
    public static readonly ElementProperty<string?> MovingStateType = Option("movingStateType", "MSTYPE");

    /// <summary>The size of this state.</summary>
    public static readonly ElementProperty<long?> MovingStateSpace = ElementProperty.Number("movingStateSpace", AggregateMessages.AggregatePropertyOption("MSSPACE"));

    /// <summary>The function that makes the result, when the window moves.</summary>
    public static readonly ElementProperty<string?> MovingFinalFunction = Function("movingFinalFunction", "MFINALFUNC");

    /// <summary>Whether it also has the types of the arguments.</summary>
    public static readonly ElementProperty<bool> HasMovingFinalExtra = ElementProperty.Flag("hasMovingFinalExtra", AggregateMessages.AggregatePropertyOption("MFINALFUNC_EXTRA"));

    /// <summary>What it does to the state, when it is not the usual thing.</summary>
    public static readonly ElementProperty<string?> MovingFinalModify = Option("movingFinalModify", "MFINALFUNC_MODIFY");

    /// <summary>The state before the first row, when the window moves.</summary>
    public static readonly ElementProperty<string?> MovingInitialState = Option("movingInitialState", "MINITCOND");

    /// <summary>The operator that finds the same result with an index, as for a minimum.</summary>
    public static readonly ElementProperty<string?> SortOperator = Option("sortOperator", "SORTOP");

    /// <summary>Whether it can run in a parallel query; <see langword="null"/> is <c>UNSAFE</c>.</summary>
    public static readonly ElementProperty<string?> Parallel = Option("parallel", "PARALLEL");

    // In the order of the catalog query.
    private static readonly ImmutableArray<ElementProperty<string?>> Functions =
        [TransitionFunction, FinalFunction, CombineFunction, SerialFunction, DeserialFunction, MovingTransitionFunction, MovingInverseFunction, MovingFinalFunction];

    private static readonly ImmutableArray<string> Options =
    [
        "sfunc", "stype", "sspace", "finalfunc", "finalfunc_extra", "finalfunc_modify", "combinefunc", "serialfunc", "deserialfunc", "initcond", "msfunc", "minvfunc", "mstype", "msspace",
        "mfinalfunc", "mfinalfunc_extra", "mfinalfunc_modify", "minitcond", "sortop", "parallel", "hypothetical",
    ];

    // What needs the option mstype.
    private static readonly ImmutableArray<string> MovingOptions = ["msfunc", "minvfunc", "mfinalfunc", "msspace", "minitcond"];

    /// <inheritdoc />
    public override string Id => KindId;

    /// <inheritdoc />
    public override Message DisplayName => AggregateMessages.AggregateDisplayName();

    /// <inheritdoc />
    public override string NameScope => RoutineDefinition.Scope;

    /// <inheritdoc />
    public override ImmutableArray<ElementProperty> Properties =>
    [
        Arguments, DirectCount, IsHypothetical, TransitionFunction, StateType, StateSpace, FinalFunction, HasFinalExtra, FinalModify, CombineFunction, SerialFunction, DeserialFunction, InitialState,
        MovingTransitionFunction, MovingInverseFunction, MovingStateType, MovingStateSpace, MovingFinalFunction, HasMovingFinalExtra, MovingFinalModify, MovingInitialState, SortOperator, Parallel,
    ];

    /// <inheritdoc />
    public override string DocumentationPage => "objects/aggregates.md";

    /// <inheritdoc />
    public override ImmutableArray<StatementShape> Statements => [StatementShape.Of<DefineStmt>(ObjectType.ObjectAggregate), StatementShape.Of<CommentStmt>(ObjectType.ObjectAggregate)];

    /// <inheritdoc />
    protected override string Statement => "AGGREGATE";

    /// <inheritdoc />
    public override ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(AggregateKind), "aggregates.sql", (row, context) =>
        {
            var (types, modes, names) = (row.GetFieldValue<string[]>(4), row.GetFieldValue<string[]>(5), row.GetFieldValue<string[]>(6));
            ImmutableArray<RoutineArgument> arguments = [.. types.Select((type, index) => new RoutineArgument(
                names.ElementAtOrDefault(index) is { Length: > 0 } name ? name : null, type, modes.Length > 0 ? RoutineArgument.ModeOf(modes[index][0]) : RoutineArgument.In))];
            var kind = row.GetChar(7);
            var aggregate = context.Define(new(KindId, new(row.GetString(2), row.GetString(3)), RoutineDefinition.SignatureOf(arguments)), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Arguments, RoutineArgument.ToValue(arguments))
                .Set(DirectCount, kind == 'n' ? null : row.GetInt32(8))
                .Set(IsHypothetical, kind == 'h')
                .Set(StateType, row.GetString(11))
                .Set(StateSpace, SpaceOf(row.GetInt32(12)))
                .Set(InitialState, Text(13))
                .Set(HasFinalExtra, row.GetBoolean(14))
                .Set(FinalModify, ModifyOf(row.GetChar(15)))
                .Set(MovingStateType, Text(16))
                .Set(MovingStateSpace, SpaceOf(row.GetInt32(17)))
                .Set(MovingInitialState, Text(18))
                .Set(HasMovingFinalExtra, row.GetBoolean(19))
                .Set(MovingFinalModify, ModifyOf(row.GetChar(20)))
                .Set(SortOperator, row.IsDBNull(22) ? null : OperatorName.ToText(new(row.GetString(21), row.GetString(22))))
                .Set(Parallel, row.GetChar(23) switch { 's' => "safe", 'r' => "restricted", _ => null });
            var (schemas, functions) = (row.GetFieldValue<string[]>(9), row.GetFieldValue<string[]>(10));
            for (var index = 0; index < Functions.Length; index++)
            {
                aggregate.Set(Functions[index], functions[index].Length == 0 ? null : new QualifiedName(schemas[index], functions[index]).ToString());
            }

            aggregate.Comment = Text(24);

            string? Text(int column) => row.IsDBNull(column) ? null : row.GetString(column);

            static long? SpaceOf(int space) => space == 0 ? null : space;

            string? ModifyOf(char modify) => modify == (kind == 'n' ? 'r' : 'w') ? null : modify switch { 'r' => ReadOnly, 's' => Shareable, _ => ReadWrite };
        }),
    ];

    /// <summary>The arguments of an aggregate.</summary>
    internal static ImmutableArray<RoutineArgument> ArgumentsOf(Element aggregate) => RoutineArgument.Read(aggregate.Get(Arguments));

    /// <summary>The types that a final function receives.</summary>
    internal static ImmutableArray<string> FinalTypesOf(Element aggregate, bool isMoving = false)
    {
        ImmutableArray<string> arguments = [.. ArgumentsOf(aggregate).Select(argument => argument.Type)];
        var direct = (int)(aggregate.Get(DirectCount) ?? 0);
        return [aggregate.Get(isMoving ? MovingStateType : StateType)!, .. aggregate.Get(isMoving ? HasMovingFinalExtra : HasFinalExtra) ? arguments : arguments.Take(direct)];
    }

    /// <inheritdoc />
    public string ResolveSignature(string signature, ResolutionContext context) => RoutineResolver.ResolveSignature(signature, context);

    /// <inheritdoc />
    public string RenameInSignature(string signature, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(signature);
        var sql = new SqlNames(names);
        return string.Join(", ", RoutineDefinition.Split(signature).Select(type => sql.InType(type)));
    }

    /// <inheritdoc />
    protected override void BindDefinition(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var create = (DefineStmt)statement.Statement;
        if (create.Oldstyle)
        {
            UnsupportedClause.Report("BASETYPE", -1, statement, context);
            return;
        }

        ImmutableArray<RoutineArgument> arguments = [.. (create.Args[0].List?.Items ?? []).Select(node => node.FunctionParameter).Select(parameter => new RoutineArgument(
            parameter.Name.Length == 0 ? null : parameter.Name, RoutineDefinition.WithoutLength(parameter.ArgType), RoutineArgument.ModeOf(parameter.Mode)))];
        var direct = create.Args[1].Integer.Ival;
        var parts = create.Defnames.Select(part => part.String.Sval).ToList();
        var aggregate = context.Define(new(KindId, context.QualifyNew(parts.Count > 1 ? parts[^2] : null, parts[^1]), RoutineDefinition.SignatureOf(arguments)), statement.GetNameSpanAfter("AGGREGATE"));
        var options = new ObjectDefinition(create.Definition.Select(WithUsualName), Options, aggregate, DisplayName, statement, context);
        aggregate.Set(Arguments, RoutineArgument.ToValue(arguments)).Set(DirectCount, direct < 0 ? null : direct).Set(IsHypothetical, options.Flag("hypothetical") == true);
        foreach (var (name, property) in new[]
        {
            ("sfunc", TransitionFunction), ("finalfunc", FinalFunction), ("combinefunc", CombineFunction), ("serialfunc", SerialFunction), ("deserialfunc", DeserialFunction),
            ("msfunc", MovingTransitionFunction), ("minvfunc", MovingInverseFunction), ("mfinalfunc", MovingFinalFunction),
        })
        {
            aggregate.Set(property, options.Name(name)?.ToString());
        }

        aggregate.Set(StateType, options.Type("stype")).Set(MovingStateType, options.Type("mstype"))
            .Set(StateSpace, Space("sspace")).Set(MovingStateSpace, Space("msspace"))
            .Set(InitialState, options.Text("initcond")).Set(MovingInitialState, options.Text("minitcond"))
            .Set(HasFinalExtra, options.Flag("finalfunc_extra") == true).Set(HasMovingFinalExtra, options.Flag("mfinalfunc_extra") == true)
            .Set(FinalModify, Choice("finalfunc_modify", UsualModifyOf(direct >= 0), ReadOnly, Shareable, ReadWrite))
            .Set(MovingFinalModify, Choice("mfinalfunc_modify", UsualModifyOf(direct >= 0), ReadOnly, Shareable, ReadWrite))
            .Set(SortOperator, options.Name("sortop") is { } sort ? OperatorName.ToText(sort) : null)
            .Set(Parallel, Choice("parallel", "unsafe", "safe", "restricted", "unsafe"));

        if (!(options.Require("stype") && options.Require("sfunc")))
        {
            aggregate.Set(StateType, aggregate.Get(StateType) ?? "internal");
            return;
        }

        if (options.Has("mstype"))
        {
            _ = options.Require("msfunc") && options.Require("minvfunc");
        }
        else if (MovingOptions.FirstOrDefault(options.Has) is { } moving)
        {
            options.Report(AggregateMessages.ReasonOptionNeedsOther(moving, "mstype"), options[moving]);
        }

        if (options.Has("serialfunc") != options.Has("deserialfunc"))
        {
            var (one, other) = options.Has("serialfunc") ? ("serialfunc", "deserialfunc") : ("deserialfunc", "serialfunc");
            options.Report(AggregateMessages.ReasonOptionNeedsOther(one, other), options[one]);
        }

        if (options.Has("sortop") && (arguments.Length != 1 || direct >= 0))
        {
            options.Report(AggregateMessages.ReasonSortOperator(), options["sortop"]);
        }

        if (options.Has("hypothetical") && direct < 0)
        {
            options.Report(AggregateMessages.ReasonHypothetical(), options["hypothetical"]);
        }

        static Node WithUsualName(Node node)
        {
            if (node.DefElem?.Defname is not ("sfunc1" or "stype1" or "initcond1"))
            {
                return node;
            }

            var option = node.DefElem.Clone();
            option.Defname = option.Defname[..^1];
            return new() { DefElem = option };
        }

        string? Choice(string name, string usual, params ReadOnlySpan<string> values)
        {
            var value = options.Text(name);
            if (value is not null && !values.Contains(value))
            {
                options.Report(AggregateMessages.ReasonValue(name, string.Join(", ", values.ToArray())), options[name]);
            }

            return value == usual ? null : value;
        }

        long? Space(string name)
        {
            if (options.Text(name) is not { } text)
            {
                return null;
            }

            if (!int.TryParse(text, CultureInfo.InvariantCulture, out var space))
            {
                options.Report(AggregateMessages.ReasonNumber(name), options[name]);
            }

            return space <= 0 ? null : space;
        }
    }

    /// <inheritdoc />
    protected override void BindComment(CommentStmt comment, ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(comment);
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        context.Supplement(RoutineBinder.TargetOf(comment.Object.ObjectWithArgs, KindId), statement.GetNameSpanAfter("AGGREGATE")).Comment = comment.Comment;
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var types = new ExpressionResolver(element, table: null, context);
        element.Set(Arguments, RoutineArgument.ToValue(RoutineArgument.Read(element.Get(Arguments)).Select(argument => argument with { Type = RoutineDefinition.WithoutLength(types.ResolveType(argument.Type)) })));
        foreach (var property in new[] { StateType, MovingStateType })
        {
            if (element.Get(property) is { } type)
            {
                element.Set(property, RoutineDefinition.WithoutLength(types.ResolveType(type)));
            }
        }

        // An ordered-set aggregate keeps its direct arguments for the end.
        var aggregate = element.Build();
        ImmutableArray<string> rows = [.. ArgumentsOf(aggregate).Skip((int)(aggregate.Get(DirectCount) ?? 0)).Select(argument => argument.Type)];
        if (rows.IsEmpty && aggregate.Get(DirectCount) is > 0)
        {
            rows = [ArgumentsOf(aggregate)[^1].Type];
        }

        var state = aggregate.Get(StateType)!;
        Find(TransitionFunction, [state, .. rows]);
        Find(FinalFunction, FinalTypesOf(aggregate));
        Find(CombineFunction, [state, state]);
        Find(SerialFunction, [state]);
        Find(DeserialFunction, ["bytea", state]);
        if (aggregate.Get(MovingStateType) is { } moving)
        {
            Find(MovingTransitionFunction, [moving, .. rows]);
            Find(MovingInverseFunction, [moving, .. rows]);
            Find(MovingFinalFunction, FinalTypesOf(aggregate, isMoving: true));
        }

        // The binder reports one for an aggregate that has not one argument.
        if (element.Get(SortOperator) is { } sort && !rows.IsEmpty)
        {
            element.Set(SortOperator, OperatorName.ToText(types.FindOperator(OperatorName.Parse(sort), $"NULL::{rows[0]}")));
        }

        void Find(ElementProperty<string?> property, ImmutableArray<string> given)
        {
            if (element.Get(property) is { } written)
            {
                element.Set(property, FunctionLink.Resolve(written, given, element, context, isExact: false).Name);
            }
        }
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names);
        element.Set(Arguments, RoutineArgument.ToValue(RoutineArgument.Read(element.Get(Arguments)).Select(argument => argument with { Type = sql.InType(argument.Type) })))
            .Set(StateType, sql.InType(element.Get(StateType))).Set(MovingStateType, sql.InType(element.Get(MovingStateType)))
            .Set(SortOperator, sql.InName("operator", element.Get(SortOperator)));
        foreach (var function in Functions)
        {
            element.Set(function, FunctionLink.Rewrite(element.Get(function), before, names));
        }
    }

    /// <summary><c>CREATE OR REPLACE</c> does it, unless it would change how others call the aggregate.</summary>
    protected override bool CanAlter(ElementProperty definition, Difference difference)
    {
        ArgumentNullException.ThrowIfNull(difference);
        if (ReferenceEquals(definition, DirectCount) || ReferenceEquals(definition, IsHypothetical))
        {
            return false;
        }

        var (wanted, current) = (ArgumentsOf(difference.Source!), ArgumentsOf(difference.Target!));
        return !ReferenceEquals(definition, Arguments) || wanted.Zip(current).All(pair => pair.First.Mode == pair.Second.Mode && (pair.Second.Name is null || pair.First.Name == pair.Second.Name));
    }

    /// <inheritdoc />
    public override bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        return base.MustReplace(difference, context) || !Equals(ResultOf(difference.Source!, context.Source), ResultOf(difference.Target!, context.Target));

        static QualifiedName? ResultOf(Element aggregate, Model model) =>
            QuerySources.Of(model).Catalog is ProjectCatalog catalog && catalog.FindRoutines(aggregate.Id.Name).Items.FirstOrDefault(item => catalog.FindOwner(item)?.Id.Equals(aggregate.Id) == true) is { } routine ? routine.Returns : null;
    }

    /// <inheritdoc />
    protected override IEnumerable<string> GetDefinition(Element element, PlanningContext context) => [ToSql(element, "CREATE")];

    /// <inheritdoc />
    protected override IEnumerable<string> GetChanges(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return Properties.Any(property => difference.Find(property) is not null) ? [ToSql(difference.Source!, "CREATE OR REPLACE")] : [];
    }

    /// <inheritdoc />
    protected override string NameOf(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return NameToSql(element, argument => argument.Mode == RoutineArgument.Variadic ? $"VARIADIC {argument.Type}" : argument.Type);
    }

    private static string NameToSql(Element element, Func<RoutineArgument, string> write)
    {
        var arguments = ArgumentsOf(element);
        ImmutableArray<string> written = [.. arguments.Select(write)];
        var direct = element.Get(DirectCount) is { } count ? (int)count : -1;

        // PostgreSQL keeps one of two VARIADIC arguments, but the statement needs both.
        var list = direct < 0 ? arguments.IsEmpty ? "*" : string.Join(", ", written)
            : $"{string.Join(", ", written.Take(direct))} ORDER BY {string.Join(", ", direct == written.Length ? written.TakeLast(1) : written.Skip(direct))}".TrimStart();
        return $"{element.Id.Name.ToSql()}({list})";
    }

    private static string ToSql(Element element, string verb)
    {
        List<string> options = [];
        AddFunction("SFUNC", TransitionFunction);
        AddType("STYPE", StateType);
        AddNumber("SSPACE", StateSpace);
        AddFunction("FINALFUNC", FinalFunction);
        AddFlag("FINALFUNC_EXTRA", HasFinalExtra);
        AddWord("FINALFUNC_MODIFY", FinalModify);
        AddFunction("COMBINEFUNC", CombineFunction);
        AddFunction("SERIALFUNC", SerialFunction);
        AddFunction("DESERIALFUNC", DeserialFunction);
        AddText("INITCOND", InitialState);
        AddFunction("MSFUNC", MovingTransitionFunction);
        AddFunction("MINVFUNC", MovingInverseFunction);
        AddType("MSTYPE", MovingStateType);
        AddNumber("MSSPACE", MovingStateSpace);
        AddFunction("MFINALFUNC", MovingFinalFunction);
        AddFlag("MFINALFUNC_EXTRA", HasMovingFinalExtra);
        AddWord("MFINALFUNC_MODIFY", MovingFinalModify);
        AddText("MINITCOND", MovingInitialState);
        if (element.Get(SortOperator) is { } sort)
        {
            options.Add($"SORTOP = {OperatorName.ToSql(sort)}");
        }

        AddWord("PARALLEL", Parallel);
        AddFlag("HYPOTHETICAL", IsHypothetical);
        return $"{verb} AGGREGATE {NameToSql(element, argument => argument.ToSql())} (\n    {string.Join(",\n    ", options)}\n)";

        void AddFunction(string name, ElementProperty<string?> property) => Add(name, element.Get(property) is { } function ? QualifiedName.Parse(function).ToSql() : null);

        void AddType(string name, ElementProperty<string?> property) => Add(name, element.Get(property));

        void AddNumber(string name, ElementProperty<long?> property) => Add(name, element.Get(property)?.ToString(CultureInfo.InvariantCulture));

        void AddWord(string name, ElementProperty<string?> property) => Add(name, element.Get(property)?.ToUpperInvariant());

        void AddText(string name, ElementProperty<string?> property) => Add(name, element.Get(property) is { } text ? SqlLiteral.Quote(text) : null);

        void Add(string name, string? value)
        {
            if (value is not null)
            {
                options.Add($"{name} = {value}");
            }
        }

        void AddFlag(string name, ElementProperty<bool> property)
        {
            if (element.Get(property))
            {
                options.Add(name);
            }
        }
    }

    private static string UsualModifyOf(bool isOrderedSet) => isOrderedSet ? ReadWrite : ReadOnly;

    private static ElementProperty<string?> Function(string name, string option) => Option(name, option);

    private static ElementProperty<string?> Option(string name, string option) => ElementProperty.Text(name, AggregateMessages.AggregatePropertyOption(option));
}
