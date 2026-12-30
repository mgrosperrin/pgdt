using System.Collections.Immutable;
using System.Text;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Indexes;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>A range between two values of another type. Its multirange comes with it, and is only a name here.</summary>
public sealed class RangeTypeKind : IElementKind, IStatementBinder, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "range-type";

    /// <summary>The type of the bounds.</summary>
    public static readonly ElementProperty<string?> Subtype = ElementProperty.Text("subtype", TypeMessages.RangePropertySubtype(), PropertyComparison.TypeName);

    /// <summary>The operator class that orders the bounds. Without it, nobody knows the usual one of the type.</summary>
    public static readonly ElementProperty<string?> OperatorClass = ElementProperty.Text("operatorClass", TypeMessages.RangePropertyOperatorClass());

    /// <summary>Whether <see cref="OperatorClass"/> is the usual one of the type, which nobody has to say.</summary>
    public static readonly ElementProperty<bool> IsUsualOperatorClass = ElementProperty.Flag("isUsualOperatorClass", TypeMessages.RangePropertyOperatorClass(), PropertyComparison.NotCompared);

    /// <summary>The collation of the bounds, when it is not the one of their type.</summary>
    public static readonly ElementProperty<string?> Collation = ElementProperty.Text("collation", TypeMessages.RangePropertyCollation());

    /// <summary>The function that tells how far two bounds are, for GiST indexes.</summary>
    public static readonly ElementProperty<string?> SubtypeDifference = ElementProperty.Text("subtypeDifference", TypeMessages.RangePropertySubtypeDifference());

    /// <summary>The name of the multirange.</summary>
    public static readonly ElementProperty<string?> Multirange = ElementProperty.Text("multirange", TypeMessages.RangePropertyMultirange());

    /// <summary>PGDT1043: a clause that a range does not have, or that it misses.</summary>
    public static readonly DiagnosticDescriptor WrongClause = new("PGDT1043", DiagnosticSeverity.Error);

    private const string Method = "btree";

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.RangeDisplayName();

    /// <inheritdoc />
    public string NameScope => TypeNames.Scope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Subtype, OperatorClass, IsUsualOperatorClass, Collation, SubtypeDifference, Multirange];

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateRangeStmt>()];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(RangeTypeKind), "range-types.sql", (row, context) =>
    {
        var range = context.Define(new(KindId, new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
            .Set(Subtype, row.GetString(4))
            .Set(IsUsualOperatorClass, row.GetBoolean(5))
            .Set(OperatorClass, Name(6))
            .Set(Collation, Name(8))
            .Set(SubtypeDifference, Name(10))
            .Set(Multirange, Name(12));
        range.Comment = row.IsDBNull(14) ? null : row.GetString(14);
        if (row.GetFieldValue<string[]>(15) is { Length: > 0 } clauses)
        {
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(range.Id, string.Join(", ", clauses))));
        }

        string? Name(int column) => row.IsDBNull(column) ? null : new QualifiedName(row.GetString(column), row.GetString(column + 1)).ToString();
    })];

    /// <summary>The name of the multirange of a range.</summary>
    internal static QualifiedName MultirangeNameOf(Element range) => QualifiedName.Parse(range.Get(Multirange)!);

    /// <summary>
    /// The names of the functions that make a range or a multirange. Both are in the schema of the range, even when the
    /// multirange is in another one.
    /// </summary>
    internal const string ConstructorScope = "range-constructor";

    /// <summary>The multirange is a type too.</summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        var multirange = MultirangeNameOf(element);
        return
        [
            new(NameScope, multirange) { IsReference = true },
            new(ConstructorScope, element.Id.Name, IsExclusive: false) { IsReference = true },
            new(ConstructorScope, element.Id.Name.Qualifier!.Append(multirange.Name), IsExclusive: false) { IsReference = true },
        ];
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var create = (CreateRangeStmt)statement.Statement;
        var range = context.Define(new(KindId, TypeNames.Qualify(create.TypeName, context)), statement.GetNameSpanAfter("TYPE"));
        range.Set(Multirange, UsualMultirange(range.Id.Name).ToString());
        var options = StatementOptions.Read(create.Params, statement, context);
        foreach (var (name, option) in options.OrderBy(item => item.Value.Location))
        {
            if (option.Arg is null or { String.Sval: "" })
            {
                context.Diagnostics.Add(new(WrongClause, context.Locate(statement.GetTokenSpan(option.Location) ?? statement.Span), TypeMessages.PGDT1043(range.Id, TypeMessages.RangeNoValue(name))));
                continue;
            }

            switch (name)
            {
                case "subtype":
                    range.Set(Subtype, option.Arg.TypeName is { } type ? PostgresSqlParser.Instance.Deparse(WithoutLength(type)) : NameIn(option).ToSql());
                    break;
                case "subtype_opclass":
                    range.Set(OperatorClass, NameIn(option).ToString());
                    break;
                case "collation":
                    range.Set(Collation, NameIn(option).ToString());
                    break;
                case "subtype_diff":
                    range.Set(SubtypeDifference, NameIn(option).ToString());
                    break;
                case "multirange_type_name":
                    var written = NameIn(option);
                    range.Set(Multirange, context.QualifyNew(written.Parts.Length > 1 ? written.Parts[^2] : null, written.Name).ToString());
                    break;
                case "canonical":
                    // The function needs the type before it exists, which takes a language such as C.
                    UnsupportedClause.Report("CANONICAL", option.Location, statement, context);
                    break;
                default:
                    context.Diagnostics.Add(new(WrongClause, context.Locate(statement.GetTokenSpan(option.Location) ?? statement.Span), TypeMessages.PGDT1043(range.Id, TypeMessages.RangeUnknownClause(name))));
                    break;
            }
        }

        if (range.Get(Subtype) is null)
        {
            context.Diagnostics.Add(new(WrongClause, range.Origin, TypeMessages.PGDT1043(range.Id, TypeMessages.RangeNoSubtype())));
            range.Set(Subtype, "integer");
        }
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        TypeNames.Resolve(element, Subtype, Collation, new(element, table: null, context));
        var catalog = new ProjectCatalog(element, context);
        var subtype = element.Get(Subtype)!;
        var classes = new OperatorClasses(catalog, context.Options.SearchPath);
        var usual = classes.FindUsual(Method, subtype);
        if (element.Get(OperatorClass) is { } written)
        {
            var name = QualifiedName.Parse(written);
            var answer = classes.Find(Method, name);
            if (answer.IsAbsent)
            {
                Report(IndexResolver.UnknownOperatorClass, IndexMessages.PGDT2027(name, Method));
            }
            else if (answer.IsFound)
            {
                catalog.Use(answer);
                element.Set(OperatorClass, answer.Items[0].Name.ToString()).Set(IsUsualOperatorClass, answer.Items[0].Name.Equals(usual.Class));
                if (classes.Accepts(answer.Items[0], subtype) == false)
                {
                    Report(IndexResolver.WrongOperatorClass, IndexMessages.PGDT2029(name, subtype));
                }
            }
        }
        else if (usual.Class is { } found)
        {
            element.Set(OperatorClass, found.ToString()).Set(IsUsualOperatorClass, true);
        }
        else if (usual.IsCertain)
        {
            Report(IndexResolver.NoOperatorClass, IndexMessages.PGDT2028(subtype, Method));
        }

        if (element.Get(SubtypeDifference) is { } function)
        {
            // Its two arguments have the type of the bounds: PostgreSQL converts nothing.
            var name = QualifiedName.Parse(function);
            var answer = catalog.ResolveRoutines(name, context.Options.SearchPath, 2);
            var type = TypeNames.Parse(subtype) is { } parsed ? new CallTypes(catalog, context.Options.SearchPath, _ => null).Resolve(parsed) : null;
            if (answer.Items.FirstOrDefault(item => type is null || item.CallArguments.All(argument => argument.Type.Equals(type))) is { } routine)
            {
                element.Set(SubtypeDifference, routine.Name.ToString());
                catalog.Use(catalog.FindRoutines(routine.Name));
                if (catalog.FindOwner(routine) is { } owner)
                {
                    context.AddDependency(element.Id, owner.Id, location: element.Origin);
                }

                if (routine.Returns is { } returned && !returned.Equals(new(CatalogPack.SystemSchema, "float8")))
                {
                    Report(WrongClause, TypeMessages.PGDT1043(element.Id, TypeMessages.RangeWrongDifference()));
                }
            }
            else if (answer.IsComplete)
            {
                Report(ExpressionResolver.UnknownFunction, ExpressionMessages.PGDT2011(name, 2));
            }
        }

        void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, element.Origin, message));
    }

    /// <summary>One side can leave out the usual operator class, when nobody knows its name there.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        return !ReferenceEquals(definition, OperatorClass) || (source.Get(OperatorClass) is not null && target.Get(OperatorClass) is not null) ? null
            : (source.Get(OperatorClass) is null || source.Get(IsUsualOperatorClass)) && (target.Get(OperatorClass) is null || target.Get(IsUsualOperatorClass)) ? ComparisonResult.Equal
            : ComparisonResult.Different;
    }

    /// <summary>PostgreSQL can only change the names.</summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return new ElementProperty[] { Subtype, OperatorClass, Collation, SubtypeDifference }.Any(property => difference.Find(property) is not null)
            || (difference.Find(Multirange) is not null && !MultirangeNameOf(difference.Source!).Qualifier!.Equals(MultirangeNameOf(difference.Target!).Qualifier));
    }

    /// <summary>The multirange leaves its name too.</summary>
    public ReplacedElement? SetAside(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var replaced = TypeNames.SetAside(difference, "TYPE", context);
        var multirange = MultirangeNameOf(difference.Target!);
        var name = TypeNames.FindFree(multirange, context);
        var reason = replaced.Operations[0].Reason;
        return new(replaced.Element.ToBuilder().Set(Multirange, name.ToString()).Build(),
        [
            RenameConstructors(difference.Id, difference.Target!.Id.Name, replaced.Element.Id.Name) with { Reason = reason },
            RenameConstructors(difference.Id, multirange, name) with { Reason = reason },
            .. replaced.Operations,
            RenameMultirange(difference.Id, multirange, name) with { Reason = reason },
        ]);
    }

    /// <summary>
    /// The functions that make a range keep their name when the type gets another one. Their
    /// arguments can have new names too by then: only the server can tell them.
    /// </summary>
    private static Operation RenameConstructors(ElementId id, QualifiedName type, QualifiedName name) =>
        ChangeConstructors(id, type, "RENAME TO", name.Name, TypeMessages.PlanRenameConstructors(type, name));

    /// <summary>PostgreSQL also leaves them in the old schema.</summary>
    private static Operation MoveConstructors(ElementId id, QualifiedName type, QualifiedName name) =>
        ChangeConstructors(id, type, "SET SCHEMA", name.Parts[0], TypeMessages.PlanMoveConstructors(type, name));

    private static Operation ChangeConstructors(ElementId id, QualifiedName type, string action, string name, Message description) => new(
        id,
        OperationKind.Alter,
        $"""
        DO {SqlLiteral.DollarQuote($"""

            DECLARE
                constructor pg_catalog.regprocedure;
            BEGIN
                FOR constructor IN
                    SELECT objid FROM pg_catalog.pg_depend
                    WHERE classid = 'pg_catalog.pg_proc'::pg_catalog.regclass AND deptype = 'i'
                        AND refclassid = 'pg_catalog.pg_type'::pg_catalog.regclass AND refobjid = {SqlLiteral.Quote(type.ToSql())}::pg_catalog.regtype
                LOOP
                    EXECUTE pg_catalog.format('ALTER FUNCTION %s {action} %I', constructor, {SqlLiteral.Quote(name)});
                END LOOP;
            END

            """)}
        """,
        description);

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <summary>The multirange follows, as <see cref="FollowRange"/> says.</summary>
    public void KeepNames(ElementBuilder renamed, Element before)
    {
        ArgumentNullException.ThrowIfNull(renamed);
        ArgumentNullException.ThrowIfNull(before);
        renamed.Set(Multirange, FollowRange(MultirangeNameOf(before), before.Id.Name, renamed.Id.Name).ToString());
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names);
        element.Set(Subtype, sql.InType(element.Get(Subtype)))
            .Set(OperatorClass, sql.InName("operator-class", element.Get(OperatorClass)))
            .Set(Collation, sql.InName("collation", element.Get(Collation)))
            .Set(SubtypeDifference, sql.InName("routine", element.Get(SubtypeDifference)));

        // When the range went with it, it has its new name already.
        if (element.Get(Multirange) == before.Get(Multirange))
        {
            element.Set(Multirange, sql.InName(NameScope, element.Get(Multirange)));
        }
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        var multirange = MultirangeNameOf(element);
        var renamed = FollowRange(multirange, element.Id.Name, newId.Name);
        return
        [
            RenameConstructors(newId, element.Id.Name, newId.Name),
            TypeOperations.Rename(element, newId, "TYPE"),
            .. renamed.Equals(multirange) ? ImmutableArray<Operation>.Empty
                : [RenameConstructors(newId, multirange, renamed), RenameMultirange(newId, multirange, renamed) with { Kind = OperationKind.Rename }],
        ];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        var multirange = MultirangeNameOf(element);
        var moved = FollowRange(multirange, element.Id.Name, newId.Name);
        return
        [
            MoveConstructors(newId, element.Id.Name, newId.Name),
            MoveConstructors(newId, multirange, moved),
            TypeOperations.Move(element, newId, "TYPE"),

            // PostgreSQL leaves it behind.
            .. !moved.Equals(multirange)
                ? [new Operation(newId, OperationKind.Rename, $"ALTER TYPE {multirange.ToSql()} SET SCHEMA {SqlIdentifier.Quote(moved.Parts[0])}", TypeMessages.PlanMoveMultirange(multirange, moved))]
                : ImmutableArray<Operation>.Empty,
        ];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Drop)
        {
            yield return new(id, OperationKind.Drop, $"DROP TYPE {difference.Target!.Id.Name.ToSql()}", TypeMessages.PlanDropType(id));
            yield break;
        }

        if (difference.Kind == DifferenceKind.Create)
        {
            yield return new(id, OperationKind.Create, Definition(difference.Source!), TypeMessages.PlanCreateType(id));
        }
        else if (difference.Find(Multirange) is not null)
        {
            var (from, to) = (MultirangeNameOf(difference.Target!), MultirangeNameOf(difference.Source!));
            yield return RenameConstructors(id, from, to);
            yield return RenameMultirange(id, from, to);
        }

        foreach (var operation in TypeOperations.Comment(difference, "TYPE"))
        {
            yield return operation;
        }
    }

    /// <summary>The name that PostgreSQL gives to a multirange (<c>makeMultirangeTypeName</c>).</summary>
    internal static QualifiedName UsualMultirange(QualifiedName range)
    {
        const string Label = "_multirange";
        var start = range.Name.IndexOf("range", StringComparison.Ordinal);
        return range.Qualifier!.Append(start < 0
            ? Clip(range.Name, SqlIdentifier.MaximumBytes - Label.Length) + Label
            : Clip(range.Name.Insert(start, "multi"), SqlIdentifier.MaximumBytes));

        static string Clip(string text, int bytes) => Encoding.UTF8.GetByteCount(text) <= bytes ? text : GeneratedName.Clip(text, bytes);
    }

    /// <summary>
    /// The name of a multirange when its range gets another one. PostgreSQL changes nothing, but it would then not be the
    /// one that a script without a name for it gives. One with a name of its own keeps it, in the schema of the range.
    /// </summary>
    private static QualifiedName FollowRange(QualifiedName multirange, QualifiedName before, QualifiedName after) =>
        multirange.Equals(UsualMultirange(before)) ? UsualMultirange(after)
        : multirange.Qualifier!.Equals(before.Qualifier) ? after.Qualifier!.Append(multirange.Name)
        : multirange;

    private static Operation RenameMultirange(ElementId id, QualifiedName from, QualifiedName to) =>
        new(id, OperationKind.Alter, $"ALTER TYPE {from.ToSql()} RENAME TO {SqlIdentifier.Quote(to.Name)}", TypeMessages.PlanRenameMultirange(from, to));

    private static string Definition(Element range)
    {
        List<string> clauses = [$"SUBTYPE = {range.Get(Subtype)}"];
        if (range.Get(OperatorClass) is { } operatorClass && !range.Get(IsUsualOperatorClass))
        {
            clauses.Add($"SUBTYPE_OPCLASS = {QualifiedName.Parse(operatorClass).ToSql()}");
        }

        if (range.Get(Collation) is { } collation)
        {
            clauses.Add($"COLLATION = {QualifiedName.Parse(collation).ToSql()}");
        }

        if (range.Get(SubtypeDifference) is { } function)
        {
            clauses.Add($"SUBTYPE_DIFF = {QualifiedName.Parse(function).ToSql()}");
        }

        if (MultirangeNameOf(range) is var multirange && !multirange.Equals(UsualMultirange(range.Id.Name)))
        {
            clauses.Add($"MULTIRANGE_TYPE_NAME = {multirange.ToSql()}");
        }

        return $"CREATE TYPE {range.Id.Name.ToSql()} AS RANGE ({string.Join(", ", clauses)})";
    }

    /// <summary>PostgreSQL ignores the length of the bounds.</summary>
    private static TypeName WithoutLength(TypeName type)
    {
        var result = type.Clone();
        result.Typmods.Clear();
        return result;
    }

    /// <summary>A name in an option, which the parser reads as a type, a list or a text.</summary>
    private static QualifiedName NameIn(DefElem option) => option.Arg switch
    {
        { TypeName: { } type } => new([.. type.Names.Select(part => part.String.Sval)]),
        { List: { } list } => new([.. list.Items.Select(part => part.String.Sval)]),
        { String: { } text } => new(text.Sval),
        _ => new(option.Defname),
    };
}
