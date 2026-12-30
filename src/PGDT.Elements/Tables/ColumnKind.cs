using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Collations;
using PGDT.Elements.Constraints;
using PGDT.Elements.Expressions;
using PGDT.Elements.Sequences;
using PGDT.Elements.Types;
using PGDT.Elements.Views;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>A column of a table. Those of views are here too, with only a type: the query decides the rest.</summary>
public sealed class ColumnKind : IElementKind, IStatementBinder, IReferenceResolver, ICatalogReader, IPropertyComparer, IElementPlanner, IElementRenamer, INameRewriter
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "column";

    /// <summary>The value of <see cref="Identity"/> for a column that a query cannot fill.</summary>
    public const string AlwaysIdentity = "always";

    /// <summary>The value of <see cref="Identity"/> for a column that a query can fill.</summary>
    public const string DefaultIdentity = "by default";

    /// <summary>The place in the table. Information only: PostgreSQL cannot move a column.</summary>
    public static readonly ElementProperty<long?> Position =
        ElementProperty.Number("position", TableMessages.ColumnPropertyPosition(), PropertyComparison.NotCompared);

    /// <summary>The type, with its length.</summary>
    public static readonly ElementProperty<string?> Type = ElementProperty.Text("type", TableMessages.ColumnPropertyType(), PropertyComparison.TypeName);

    /// <summary>The collation, when it is not the one of the type.</summary>
    public static readonly ElementProperty<string?> Collation = ElementProperty.Text("collation", TableMessages.ColumnPropertyCollation());

    /// <summary>Whether NULL is refused.</summary>
    public static readonly ElementProperty<bool> IsNotNull = ElementProperty.Flag("isNotNull", TableMessages.ColumnPropertyNotNull());

    /// <summary>The name of the constraint that refuses NULL, since PostgreSQL 18. A script that does not say it leaves it as it is.</summary>
    public static readonly ElementProperty<string?> NotNullName =
        ElementProperty.Text("notNullName", TableMessages.ColumnPropertyNotNullName(), absence: PropertyAbsence.Unmanaged);

    /// <summary>The default value.</summary>
    public static readonly ElementProperty<string?> Default = ElementProperty.Sql("default", TableMessages.ColumnPropertyDefault());

    /// <summary>The expression of a generated column.</summary>
    public static readonly ElementProperty<string?> Generated = ElementProperty.Sql("generated", TableMessages.ColumnPropertyGenerated());

    /// <summary>Whether a generated column is computed when it is read.</summary>
    public static readonly ElementProperty<bool> IsVirtual = ElementProperty.Flag("isVirtual", TableMessages.ColumnPropertyVirtual());

    /// <summary><see cref="AlwaysIdentity"/>, <see cref="DefaultIdentity"/> or nothing.</summary>
    public static readonly ElementProperty<string?> Identity = ElementProperty.Text("identity", TableMessages.ColumnPropertyIdentity());

    /// <summary>The options of the sequence of an identity column that are not the default ones, as they are written.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> IdentityOptions =
        ElementProperty.TextList("identityOptions", TableMessages.ColumnPropertyIdentityOptions());

    /// <summary>How long values are stored, such as <c>external</c>, when a script says it or when it is not the usual way of the type.</summary>
    public static readonly ElementProperty<string?> Storage = ElementProperty.Text("storage", TableMessages.ColumnPropertyStorage());

    /// <summary>How long values are compressed: <c>pglz</c> or <c>lz4</c>. Without it, the server decides.</summary>
    public static readonly ElementProperty<string?> Compression = ElementProperty.Text("compression", TableMessages.ColumnPropertyCompression());

    /// <summary>How much <c>ANALYZE</c> learns about the values, when it is not what the server does for all columns.</summary>
    public static readonly ElementProperty<long?> Statistics = ElementProperty.Number("statistics", TableMessages.ColumnPropertyStatistics());

    /// <summary>Whether <see cref="Statistics"/> comes from <c>ALTER TABLE ONLY</c>, until the columns that come from this one know.</summary>
    internal static readonly ElementProperty<bool> IsStatisticsAlone = ElementProperty.Flag("isStatisticsAlone", TableMessages.ColumnPropertyStatistics(), PropertyComparison.NotCompared);

    /// <summary>For a column that comes from another table (<see cref="Element.ImpliedBy"/>): whether this one also has it by itself, and keeps it when the other one goes.</summary>
    internal static readonly ElementProperty<bool> IsLocal = ElementProperty.Flag("isLocal", TableMessages.ColumnPropertyLocal(), PropertyComparison.NotCompared);

    /// <summary>The same name when it is the one that PostgreSQL gives with a number: nobody has to hear about it, but the plan needs it.</summary>
    internal static readonly ElementProperty<string?> NumberedNotNullName =
        ElementProperty.Text("numberedNotNullName", TableMessages.ColumnPropertyNotNullName(), PropertyComparison.NotCompared);

    /// <summary>The type of a <c>serial</c> column, until its sequence has a name.</summary>
    internal static readonly ElementProperty<string?> SerialType =
        ElementProperty.Text("serialType", TableMessages.ColumnPropertyType(), PropertyComparison.NotCompared);

    /// <summary>The <c>serial</c> column whose sequence gives the default value: <c>LIKE</c> does not make another sequence.</summary>
    internal static readonly ElementProperty<string?> SerialColumn =
        ElementProperty.Text("serialColumn", TableMessages.ColumnPropertyDefault(), PropertyComparison.NotCompared);

    /// <summary>PGDT1022: clauses that exclude each other.</summary>
    public static readonly DiagnosticDescriptor Conflict = new("PGDT1022", DiagnosticSeverity.Error);

    /// <summary>PGDT1023: an identity column of another type than the three that count.</summary>
    public static readonly DiagnosticDescriptor WrongIdentityType = new("PGDT1023", DiagnosticSeverity.Error);

    /// <summary>PGDT1024: a comment on a column without its table.</summary>
    public static readonly DiagnosticDescriptor NoTable = new("PGDT1024", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TableMessages.ColumnDisplayName();

    /// <inheritdoc />
    public ImmutableArray<string> ParentKinds => [TableKind.KindId, ViewKind.KindId, MaterializedViewKind.KindId];

    /// <inheritdoc />
    public long GetPlace(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Get(Position) ?? 0;
    }

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties =>
        [Position, Type, Collation, IsNotNull, NotNullName, NumberedNotNullName, Default, Generated, IsVirtual, Identity, IdentityOptions, Storage, Compression, Statistics, IsStatisticsAlone, IsLocal, SerialType, SerialColumn, ScriptPlaces.Property];

    /// <inheritdoc />
    public string DocumentationPage => "objects/tables.md";

    /// <summary>
    /// The name of the constraint that refuses NULL, among those of the table. Generated names avoid it. It is not
    /// exclusive: the plan gives the constraint another name when something else needs it.
    /// </summary>
    public IEnumerable<TakenName> GetOtherNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        if (element.Get(NotNullName) is { } name)
        {
            var table = element.Id.Name.Qualifier!;
            yield return new(ConstraintKind.SchemaScope, table.Qualifier!.Append(name), IsExclusive: false);
            yield return new(ConstraintKind.KindId, table.Append(name), IsExclusive: false);
        }
    }

    /// <inheritdoc />
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CommentStmt>(ObjectType.ObjectColumn)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } = [CatalogQuery.FromFile(typeof(ColumnKind), "columns.sql", (row, context) =>
    {
        var address = new CatalogAddress(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1));
        if (context.Find(address) is not { } table)
        {
            return;
        }

        var column = context.DefineChild(table, IdOf(table.Id.Name, row.GetString(3)), address with { SubId = row.GetInt32(2) })
            .Set(Position, row.GetInt32(2))
            .Set(Type, row.GetString(4));
        if (ViewDefinition.IsView(table.Id.Kind))
        {
            column.Comment = row.IsDBNull(11) ? null : row.GetString(11);
            return;
        }

        column.Set(Collation, row.IsDBNull(5) ? null : new QualifiedName(row.GetString(5), row.GetString(6)).ToString())
            .Set(IsNotNull, row.GetBoolean(7));
        var expression = row.IsDBNull(8) ? null : row.GetString(8);
        var generated = row.GetString(9);
        if (generated.Length == 0 && expression is not null && !row.GetBoolean(18) && IsNull(expression))
        {
            // As in a script: it changes nothing.
            expression = null;
        }

        column.Set(generated.Length == 0 ? Default : Generated, expression).Set(IsVirtual, generated == "v");

        // The column of a partition uses the sequence of its table.
        if (row.GetString(10) is { Length: > 0 } identity && !row.IsDBNull(12))
        {
            // The type of the sequence is not always the one of the column (LIKE), but its limits are.
            var options = new SequenceOptions(row.GetString(4), row.GetInt64(12), row.GetInt64(13), row.GetInt64(14), row.GetInt64(15), row.GetInt64(16), row.GetBoolean(17));
            column.Set(Identity, identity == "a" ? AlwaysIdentity : DefaultIdentity).Set(IdentityOptions, [.. options.ToSql(hasType: false)]);
        }

        column.Set(Storage, row.IsDBNull(19) ? null : ColumnStorage.Of(row.GetString(19)))
            .Set(Compression, row.GetString(20) switch { "p" => "pglz", "l" => "lz4", _ => null })
            .Set(Statistics, row.IsDBNull(21) ? null : row.GetInt32(21));
        if (!row.IsDBNull(22))
        {
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(column.Id, $"SET ({row.GetString(22)})")));
        }

        if (!row.IsDBNull(24) && context.Find(address with { ObjectId = row.GetFieldValue<uint>(24) }) is { } origin)
        {
            column.ImpliedBy = IdOf(origin.Id.Name, column.Id.Name.Name);
            column.Set(IsLocal, row.GetBoolean(23));
        }

        column.Comment = row.IsDBNull(11) ? null : row.GetString(11);
    }), CatalogQuery.FromFile(typeof(ColumnKind), "not-null.sql", (row, context) =>
    {
        if (context.Find(new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1), row.GetInt32(2))) is not { } column)
        {
            return;
        }

        if (row.GetString(3) is var name && name != NotNullNames.Usual(column.Id))
        {
            column.Set(NotNullNames.IsUsual(column.Id, name) ? NumberedNotNullName : NotNullName, name);
        }

        if (row.GetBoolean(4))
        {
            context.Diagnostics.Add(new(TableKind.UnreadClauses, null, TableMessages.PGDT0018(column.Id.Name.Qualifier!, "COMMENT ON CONSTRAINT")));
        }
    }, minimumVersion: 18)];

    /// <summary>The id of a column.</summary>
    public static ElementId IdOf(QualifiedName table, string column)
    {
        ArgumentNullException.ThrowIfNull(table);
        return new(KindId, table.Append(column));
    }

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        var comment = (CommentStmt)statement.Statement;
        ImmutableArray<string> parts = [.. comment.Object.List.Items.Select(item => item.String.Sval)];
        if (parts.Length < 2)
        {
            // PostgreSQL also wants the table.
            context.Diagnostics.Add(new(NoTable, context.Locate(statement.GetNameSpanAfter("COLUMN")), TableMessages.PGDT1024(new QualifiedName(parts))));
            return;
        }

        context.Supplement(new(KindId, new(parts[^1]), Parent: new(TableKind.RelationScope, new(parts[..^1]))), statement.GetNameSpanAfter("COLUMN"))
            .Comment = comment.Comment;
    }

    /// <summary>Reads a column of <c>CREATE TABLE</c>.</summary>
    internal static void Bind(ElementBuilder table, ColumnDef definition, int position, ParsedStatement statement, BindingContext context)
    {
        var span = statement.GetTokenSpan(definition.Location) ?? statement.Span;
        var column = context.DefineChild(table, IdOf(table.Id.Name, definition.Colname), span).Set(Position, position);
        if (definition.TypeName is null)
        {
            // A partition only says what is different from its table.
            BindConstraints(column, definition, null, isSerial: false, span, statement, context);
            return;
        }

        var serial = definition.TypeName.Names is [{ String.Sval: var typeName }] && definition.TypeName.ArrayBounds.Count == 0
            ? SqlTypeNames.SerialBaseType(typeName) : null;
        var type = serial is null ? PostgresSqlParser.Instance.Deparse(definition.TypeName) : SqlTypeNames.ToDisplay(serial);
        column.Set(Type, type).Set(SerialType, serial is null ? null : type).Set(IsNotNull, serial is not null);
        if (definition.CollClause is { } collate)
        {
            column.Set(Collation, new QualifiedName([.. collate.Collname.Select(part => part.String.Sval)]).ToString());
        }

        // PostgreSQL 15 has no word for it in CREATE TABLE, and the plan then uses another statement.
        column.Set(Storage, NameOf(definition.StorageName)).Set(Compression, NameOf(definition.Compression));

        BindConstraints(column, definition, type, serial is not null, span, statement, context);

        static string? NameOf(string word) => word.ToLowerInvariant() is { Length: > 0 } name && name != "default" ? name : null;
    }

    private static void BindConstraints(ElementBuilder column, ColumnDef definition, string? type, bool isSerial, TextSpan span, ParsedStatement statement, BindingContext context)
    {
        var seen = new Dictionary<string, string>(StringComparer.Ordinal);
        if (isSerial)
        {
            seen.Add("value", "serial");
        }

        foreach (var constraint in definition.Constraints.Select(node => node.Constraint))
        {
            switch (constraint.Contype)
            {
                case ConstrType.ConstrNull:
                    Claim("null", "NULL", constraint);
                    break;
                case ConstrType.ConstrNotnull:
                    Claim("null", "NOT NULL", constraint);
                    SetNotNull(column, constraint, statement, context);
                    break;
                case ConstrType.ConstrDefault:
                    Claim("value", "DEFAULT", constraint);
                    column.Set(Default, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!));
                    ScriptPlaces.Record(column, Default.Name, constraint.RawExpr.Unwrap(), statement);
                    break;
                case ConstrType.ConstrGenerated:
                    Claim("value", "GENERATED", constraint);
                    if (constraint.GeneratedKind == "v")
                    {
                        // Also what a column without STORED is.
                        UnsupportedClause.RequireVersion(18, "GENERATED ALWAYS AS ... VIRTUAL", constraint.Location, statement, context);
                    }

                    column.Set(Generated, PostgresSqlParser.Instance.Deparse(constraint.RawExpr.Unwrap()!)).Set(IsVirtual, constraint.GeneratedKind == "v");
                    ScriptPlaces.Record(column, Generated.Name, constraint.RawExpr.Unwrap(), statement);
                    break;
                case ConstrType.ConstrIdentity:
                    Claim("value", "GENERATED", constraint);
                    if (type is null)
                    {
                        var table = column.Id.Name.Qualifier!;
                        context.Diagnostics.Add(new(TableKind.NotForPartition, column.Origin, TableMessages.PGDT1047(TableKind.IdOf(table), "GENERATED AS IDENTITY")));
                        break;
                    }

                    BindIdentity(column, type, constraint, statement, context);
                    break;
            }
        }

        if (column.Get(Identity) is not null)
        {
            column.Set(IsNotNull, true);
        }

        if (seen.GetValueOrDefault("null") == "NULL" && definition.Constraints.Any(node => node.Constraint.Contype == ConstrType.ConstrPrimary))
        {
            context.Diagnostics.Add(new(Conflict, column.Origin, TableMessages.PGDT1022(column.Id.Name.Name, "NULL", "PRIMARY KEY")));
        }

        if (seen.GetValueOrDefault("null") == "NULL" && (column.Get(Identity) is not null || isSerial))
        {
            context.Diagnostics.Add(new(Conflict, column.Origin, TableMessages.PGDT1022(column.Id.Name.Name, "NULL", isSerial ? "serial" : "GENERATED AS IDENTITY")));
        }

        void Claim(string part, string clause, Constraint constraint)
        {
            // PostgreSQL accepts NOT NULL twice.
            if (!seen.TryAdd(part, clause) && !(part == "null" && seen[part] == clause))
            {
                context.Diagnostics.Add(new(
                    Conflict, context.Locate(statement.GetTokenSpan(constraint.Location) ?? span), TableMessages.PGDT1022(definition.Colname, seen[part], clause)));
            }
        }
    }

    /// <summary>Reads <c>NOT NULL a</c>, which PostgreSQL 18 accepts among the constraints of the table.</summary>
    internal static void BindNotNull(ElementBuilder table, Constraint constraint, ParsedStatement statement, BindingContext context)
    {
        UnsupportedClause.RequireVersion(18, "NOT NULL", constraint.Location, statement, context);
        var id = IdOf(table.Id.Name, constraint.Keys[0].String.Sval);
        if (table.HasChild(id))
        {
            SetNotNull(table.Child(id), constraint, statement, context);
        }
        else if (!table.Get(TableKind.ParentNames).IsEmpty)
        {
            // It can come from another table (TableMerge).
            SetNotNull(context.DefineChild(table, id, statement.GetTokenSpan(constraint.Location) ?? statement.Span), constraint, statement, context);
        }
        else
        {
            context.Diagnostics.Add(new(ExpressionResolver.UnknownColumn, context.Locate(statement.GetTokenSpan(constraint.Location) ?? statement.Span), ExpressionMessages.PGDT2012(id.Name.Name, table.Id)));
        }
    }

    private static void SetNotNull(ElementBuilder column, Constraint constraint, ParsedStatement statement, BindingContext context)
    {
        if (constraint.IsNoInherit)
        {
            UnsupportedClause.Report("NO INHERIT", constraint.Location, statement, context);
        }

        column.Set(IsNotNull, true);
        if (constraint.Conname.Length > 0)
        {
            // Before, PostgreSQL accepts the name and forgets it.
            UnsupportedClause.RequireVersion(18, "CONSTRAINT ... NOT NULL", constraint.Location, statement, context);
            column.Set(NotNullName, constraint.Conname);
        }
    }

    /// <inheritdoc />
    public void Resolve(ElementBuilder element, ResolutionContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        var table = context.Parent!.Id;

        // ALTER TABLE also changes the tables that get the column.
        for (var origin = element.ImpliedBy; origin is not null && element.Get(Statistics) is null && context.Symbols.Find(origin) is { } above && !above.Get(IsStatisticsAlone); origin = above.ImpliedBy)
        {
            element.Set(Statistics, above.Get(Statistics));
        }

        element.Set(IsStatisticsAlone, false);
        if (ViewDefinition.IsView(table.Kind))
        {
            return;
        }

        var places = ScriptPlaces.Take(element);
        var values = new ExpressionResolver(element, table: null, context);
        TypeNames.Resolve(element, Type, Collation, values);

        if (element.Get(SerialType) is not null || element.Get(SerialColumn) is not null)
        {
            // The name that the sequence got, which can have a number.
            var owner = element.Get(SerialColumn) is { } other ? new ElementId(KindId, QualifiedName.Parse(other)) : element.Id;
            var (column, relation) = (owner.Name.Name, owner.Name.Qualifier!);
            var schema = relation.Qualifier!;
            var name = GeneratedName.Find(relation.Name, column, "seq", candidate =>
                context.Symbols.Find(TableKind.RelationScope, schema.Append(candidate)).Select(context.Symbols.Find).FirstOrDefault() is { } found && !owner.Equals(found.ImpliedBy));
            element.Set(Default, $"nextval({SqlLiteral.Quote(schema.Append(name).ToString())}::regclass)").Set(SerialType, null).Set(SerialColumn, null);
        }

        if (context.Parent.Children.Any(child => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey && child.Get(ConstraintKind.Columns).Contains(element.Id)))
        {
            element.Set(IsNotNull, true);
        }

        if (element.Get(Default) is { } value)
        {
            // It hides the default value of a domain.
            element.Set(Default, IsNull(value) && !values.IsDomain(element.Get(Type)!) ? null : values.ResolveDefault(value, element.Get(Type)!, places.Of(Default.Name, () => SqlTree.ParseNode(value))));
        }

        if (element.Get(Generated) is { } expression)
        {
            element.Set(Generated, new ExpressionResolver(element, table, context, mustBeImmutable: true).Resolve(expression, places.Of(Generated.Name, () => SqlTree.ParseNode(expression))));
        }
    }

    /// <summary>PostgreSQL adds casts to a default value, up to the type of the column.</summary>
    public ComparisonResult? Compare(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(context);
        if (ReferenceEquals(definition, Type) && ViewDefinition.IsView((context.Source.ParentOf(source.Id) ?? context.Target.ParentOf(target.Id))?.Id.Kind))
        {
            // The comparison of the queries says it, and a type can be unknown.
            return ComparisonResult.Equal;
        }

        if (CompareCopies(definition, source, target, context) is { } copied)
        {
            return copied;
        }

        if (ReferenceEquals(definition, Storage))
        {
            return ColumnStorage.Compare(source, target, context);
        }

        if (ReferenceEquals(definition, NotNullName) && source.Get(NotNullName) is { } name && target.Get(NotNullName) is null && NotNullNames.IsUsual(target.Id, name))
        {
            return ComparisonResult.Equal;
        }

        if (!ReferenceEquals(definition, Default) && !ReferenceEquals(definition, Generated))
        {
            return null;
        }

        var property = (ElementProperty<string?>)definition;
        if (source.Get(property) is not { } wanted || target.Get(property) is not { } current)
        {
            return null;
        }

        var type = TypeNames.BaseOf(source.Get(Type)!, context.Source);
        var currentType = TypeNames.BaseOf(target.Get(Type)!, context.Target);
        return ReferenceEquals(definition, Default) ? CompareDefaults(wanted, type, current, currentType, context)
            : ExpressionNormalizer.Compare(WithType(wanted, type), WithType(current, currentType), TypesFor(source, target, context) with { Result = type });
    }

    /// <summary>Whether the change of another table also makes the one of a column that comes from it.</summary>
    private static ComparisonResult? CompareCopies(ElementProperty definition, Element source, Element target, ComparisonContext context)
    {
        if (!TableInheritance.IsCopied(source, target, context))
        {
            return null;
        }

        if (ReferenceEquals(definition, Type) || ReferenceEquals(definition, Collation) || ReferenceEquals(definition, IsVirtual) || TableInheritance.Follows(source, target, definition, context))
        {
            // PostgreSQL only gives the rest to the columns that are there.
            return ReferenceEquals(definition, Compression) || ReferenceEquals(definition, Statistics) ? null : ComparisonResult.Equal;
        }

        // Another expression than the one of the table: PGDT does not write any, and nothing can remove the column.
        return ReferenceEquals(definition, Generated) ? ComparisonResult.Unverifiable : null;
    }

    /// <summary>The columns that come from another table follow it, unless this one has them by itself.</summary>
    public bool IsDecidedElsewhere(Element element, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(context);
        return element.ImpliedBy is { } origin && TableInheritance.StaysUnder(TableKind.IdOf(element.Id.Name.Qualifier!), TableKind.IdOf(origin.Name.Qualifier!), context)
            && !(element.Get(IsLocal) && context.Source.Find(element.Id) is null);
    }

    /// <summary>Compares two default values.</summary>
    /// <param name="wanted">The one of the Source.</param>
    /// <param name="type">The type of the column, or the one under its domain.</param>
    /// <param name="current">The one of the Target.</param>
    /// <param name="currentType">The type in the Target.</param>
    /// <param name="context">The two sides.</param>
    internal static ComparisonResult CompareDefaults(string wanted, string type, string current, string currentType, ComparisonContext context)
    {
        var result = ExpressionNormalizer.Compare(WithType(wanted, type), WithType(current, currentType), TypeNames.WithDomains(ExpressionTypes.None with { Result = type }, context));

        // With another type, the plan sets the default value again anyway.
        return result == ComparisonResult.Unverifiable && type != currentType ? ComparisonResult.Different : result;
    }

    /// <summary>The types that the expressions of a column or of a constraint start from: those of the database, which added the casts.</summary>
    internal static ExpressionTypes TypesFor(Element source, Element target, ComparisonContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var table = context.IsTargetProject ? context.Source.ParentOf(source.Id) ?? context.Source.Find(source.Id) : context.Target.ParentOf(target.Id) ?? context.Target.Find(target.Id);
        return TypeNames.WithDomains(TypesOf(table?.Children ?? []), context);
    }

    /// <summary>The types of the columns of a table, for its expressions.</summary>
    internal static ExpressionTypes TypesOf(IEnumerable<Element> children) => new(children.Where(child => child.Id.Kind == KindId)
        .ToDictionary(column => column.Id.Name.Name, column => TypeNameNormalizer.Normalize(column.Get(Type)!), StringComparer.Ordinal));

    /// <summary>Compares the expressions of two constraints or indexes.</summary>
    internal static ComparisonResult CompareExpressions(string wanted, string current, Element source, Element target, ComparisonContext context)
    {
        var result = ExpressionNormalizer.Compare(wanted, current, TypesFor(source, target, context));

        // PostgreSQL reads the expression again when the type of a column changes: it can refuse it, or keep casts for the
        // type that the column had. It reads all the rows anyway.
        return result != ComparisonResult.Different && UsesChangedType(wanted, source, target, context) ? ComparisonResult.Different : result;
    }

    private static bool UsesChangedType(string expression, Element source, Element target, ComparisonContext context)
    {
        if ((context.Source.ParentOf(source.Id) ?? context.Source.Find(source.Id)) is not { } table || (context.Target.ParentOf(target.Id) ?? context.Target.Find(target.Id)) is not { } previous)
        {
            return false;
        }

        // The length counts for nothing in the casts.
        return SqlTree.Parse(expression)?.Columns().Select(column => IdOf(table.Id.Name, column.Name)).Distinct().Any(id =>
            table.Children.FirstOrDefault(child => child.Id.Equals(id)) is { } column && previous.Children.FirstOrDefault(child => child.Id.Equals(id)) is { } old
            && TypeOf(old, context.Target) != TypeOf(column, context.Source)) == true;

        static string TypeOf(Element column, Model model)
        {
            // A domain can have another type under the same name.
            var written = TypeNameNormalizer.Normalize(column.Get(Type)!);
            var type = TypeNames.BaseOf(written, model) is var under && under != written ? $"{written} {under}" : written;
            var (start, end) = (type.IndexOf('(', StringComparison.Ordinal), type.IndexOf(')', StringComparison.Ordinal));
            return start < 0 ? type : type.Remove(start, end - start + 1);
        }
    }

    /// <summary>PostgreSQL reads a text as a value of the type of the column, without its length.</summary>
    private static string WithType(string value, string type)
    {
        if (SqlTree.ParseNode(value) is not A_Const { ValCase: A_Const.ValOneofCase.Sval } || SqlTree.ParseNode($"NULL::{type}") is not TypeCast { TypeName: { } name })
        {
            return value;
        }

        name.Typmods.Clear();
        var withoutLength = SqlTree.NameOf(name);

        // The key word would mean bit(1).
        return $"{value}::{(withoutLength == "bit" ? "\"bit\"" : withoutLength)}";
    }

    /// <summary>The next row gets the same default value.</summary>
    public bool CanSetAgain(ElementProperty definition) => ReferenceEquals(definition, Default) || ReferenceEquals(definition, Storage);

    /// <summary>
    /// The values stay when only their type is replaced, or the collation of their domain. PostgreSQL computes those of a
    /// generated column again.
    /// </summary>
    public ImmutableArray<ElementProperty> GetReattached(Element current, Element replaced, bool isBeside, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(replaced);
        return current.Get(Generated) is not null ? []
            : TypeNames.IsAbout(current.Get(Type)!, replaced) ? isBeside ? [Type] : []
            : replaced.Id.Kind == CollationKind.KindId ? isBeside ? [Collation] : []
            : current.Get(Default) is not null ? [Default]
            : [];
    }

    /// <inheritdoc />
    public bool IsCreatedWithParent(Element child) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> PlanCreatedWithParent(Element child, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(context);
        if (child.ImpliedBy is not null && !child.Get(IsLocal))
        {
            return ColumnPlan.Override(child, context);
        }

        return [.. ColumnPlan.Complete(child, context), .. child.Comment is null ? [] : new[] { PlanComment(child) }];
    }

    /// <summary>
    /// The constraint that refuses NULL keeps its name, which then is not the usual one. Before PostgreSQL 18, there is no
    /// such name, and none in the Source either: nothing sees it.
    /// </summary>
    public void KeepNames(ElementBuilder renamed, Element before)
    {
        ArgumentNullException.ThrowIfNull(renamed);
        ArgumentNullException.ThrowIfNull(before);
        if (NotNullNames.Of(before) is { } name)
        {
            var isUsual = name == NotNullNames.Usual(renamed.Id);
            var isNumbered = !isUsual && NotNullNames.IsUsual(renamed.Id, name);
            renamed.Set(NotNullName, isUsual || isNumbered ? null : name).Set(NumberedNotNullName, isNumbered ? name : null);
        }
    }

    /// <inheritdoc />
    public void RewriteNames(ElementBuilder element, Element before, RenamedNames names)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(before);
        var sql = new SqlNames(names, before.Id.Name.Qualifier);
        element.Set(Default, sql.InExpression(element.Get(Default), before.Get(Type)))
            .Set(Generated, sql.InExpression(element.Get(Generated), before.Get(Type)))
            .Set(Type, sql.InType(element.Get(Type)))
            .Set(Collation, sql.InName("collation", element.Get(Collation)));
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);

        // ALTER TABLE is right for views too, materialized or not.
        return [new(newId, OperationKind.Rename, $"ALTER TABLE {element.Id.Name.Qualifier!.ToSql()} RENAME COLUMN {SqlIdentifier.Quote(element.Id.Name.Name)} TO {SqlIdentifier.Quote(newId.Name.Name)}", TableMessages.PlanRenameColumn(element.Id, newId))];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Plan(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        if (ViewDefinition.IsView((context.Source.ParentOf(difference.Id) ?? context.Target.ParentOf(difference.Id))?.Id.Kind))
        {
            // The statement of the view makes and removes them.
            return difference.Kind == DifferenceKind.Create ? PlanCreatedWithParent(difference.Source!, context)
                : difference.Kind == DifferenceKind.Alter && difference.Find(ElementProperty.Comment) is not null ? [PlanComment(difference.Source!)]
                : [];
        }

        return new ColumnPlan(difference, context).Operations();
    }

    /// <summary>The column as <c>CREATE TABLE</c> and <c>ADD COLUMN</c> say it.</summary>
    /// <param name="column">The column.</param>
    /// <param name="version">The PostgreSQL version of the server.</param>
    internal static string Definition(Element column, int version) => string.Concat(
        $"{SqlIdentifier.Quote(column.Id.Name.Name)} {column.Get(Type)}",
        column.Get(Storage) is { } storage && version >= StorageVersion ? $" STORAGE {storage.ToUpperInvariant()}" : "",
        column.Get(Compression) is { } compression ? $" COMPRESSION {SqlIdentifier.Quote(compression)}" : "",
        CollationOf(column),
        column.Get(Default) is { } value ? $" DEFAULT {DefaultOf(value)}" : "",
        column.Get(Generated) is { } expression ? $" GENERATED ALWAYS AS ({expression}) {(column.Get(IsVirtual) ? "VIRTUAL" : "STORED")}" : "",
        column.Get(Identity) is null ? "" : $" {IdentityOf(column)}",
        !column.Get(IsNotNull) ? "" : column.Get(NotNullName) is { } name ? $" CONSTRAINT {SqlIdentifier.Quote(name)} NOT NULL" : column.Get(Identity) is null ? " NOT NULL" : "");

    /// <summary>A default value as <c>DEFAULT</c> accepts it: only simple expressions can be without parentheses.</summary>
    internal static string DefaultOf(string value) =>
        SqlTree.ParseNode(value) is A_Const or FuncCall { Funcformat: not CoercionForm.CoerceSqlSyntax } or SQLValueFunction or TypeCast { Arg.AConst: not null } ? value : $"({value})";

    /// <summary>Whether a column of a project cannot have NULL, before its names are resolved.</summary>
    internal static bool RefusesNull(Element column, Element table) => column.Get(IsNotNull)
        || table.Children.Any(child => child.Get(ConstraintKind.Type) == ConstraintKind.PrimaryKey && child.Get(ConstraintKind.Columns).Contains(column.Id));

    /// <summary>The type and the collation.</summary>
    internal static string TypeOf(Element column) => column.Get(Type) + CollationOf(column);

    /// <summary>The first version where the definition of a column can say <c>STORAGE</c>.</summary>
    internal const int StorageVersion = 16;

    private static string CollationOf(Element column) => column.Get(Collation) is { } collation ? $" COLLATE {QualifiedName.Parse(collation).ToSql()}" : "";

    /// <summary>The clause that makes an identity column.</summary>
    internal static string IdentityOf(Element column)
    {
        var options = column.Get(IdentityOptions);
        return $"GENERATED {column.Get(Identity)!.ToUpperInvariant()} AS IDENTITY{(options.IsEmpty ? "" : $" ({string.Join(' ', options)})")}";
    }

    /// <summary>The statement for the comment of a column.</summary>
    internal static Operation PlanComment(Element column) => new(
        column.Id, OperationKind.Alter, $"COMMENT ON COLUMN {column.Id.Name.ToSql()} IS {SqlLiteral.Quote(column.Comment)}", TableMessages.PlanCommentColumn(column.Id));

    private static void BindIdentity(ElementBuilder column, string type, Constraint constraint, ParsedStatement statement, BindingContext context)
    {
        // The sequence has the type of the column; another type gets an error of its own.
        var name = TypeNameNormalizer.Normalize(type);
        if (name is not ("smallint" or "integer" or "bigint"))
        {
            context.Diagnostics.Add(new(WrongIdentityType, column.Origin, TableMessages.PGDT1023(column.Id.Name.Name)));
            name = SequenceOptions.DefaultType;
        }

        var options = SequenceOptions.Read(StatementOptions.Read(constraint.Options, statement, context), name, statement, context);
        column.Set(Identity, constraint.GeneratedWhen == "a" ? AlwaysIdentity : DefaultIdentity).Set(IdentityOptions, [.. options.ToSql(hasType: false)]);
    }

    /// <summary>A default value that is NULL is no default value. PostgreSQL stores it only when it has another type.</summary>
    internal static bool IsNull(string expression)
    {
        if (!expression.Contains("NULL", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var node = SqlTree.ParseNode(expression);
        while (node is TypeCast cast)
        {
            node = cast.Arg.Unwrap();
        }

        return node is A_Const { Isnull: true };
    }
}
