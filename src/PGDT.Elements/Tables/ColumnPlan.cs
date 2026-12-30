using System.Collections.Immutable;
using System.Globalization;
using PGDT.Catalogs;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Tables;

/// <summary>The statements that change a column.</summary>
internal sealed class ColumnPlan(Difference difference, PlanningContext context)
{
    // Every value of a type is also one of those that follow it.
    private static readonly ImmutableArray<string> Numbers = ["smallint", "integer", "bigint", "numeric"];

    // A new column of a partition has no copies yet, or they say themselves what they are.
    private bool _isAlone;

    private readonly ElementId _id = difference.Id;
    private readonly string _table = $"ALTER TABLE {difference.Id.Name.Qualifier!.ToSql()}";
    private readonly string _column = SqlIdentifier.Quote(difference.Id.Name.Name);

    /// <summary>The operations, in order.</summary>
    public IEnumerable<Operation> Operations() => difference switch
    {
        { Kind: DifferenceKind.Create, Source: { } wanted } => Create(wanted, null),
        { Kind: DifferenceKind.Drop, Target: { } current } => Drop(current, null),
        { Source: { } wanted, Target: { } current } => MustRecreate(wanted, current)
            ? [.. Drop(current, TableMessages.ReasonGeneratedColumn(), comesBack: true), .. Create(wanted, TableMessages.ReasonGeneratedColumn())]
            : Alter(wanted, current),
        _ => [],
    };

    /// <summary>What <c>ALTER COLUMN</c> cannot do with a generated column.</summary>
    private bool MustRecreate(Element wanted, Element current)
    {
        var (expression, previous) = (wanted.Get(ColumnKind.Generated), current.Get(ColumnKind.Generated));
        return (expression is not null && previous is null)
            || (expression is null && previous is not null && current.Get(ColumnKind.IsVirtual))
            || (expression is not null && difference.Find(ColumnKind.IsVirtual) is not null)

            // PostgreSQL would convert the values of the old expression.
            || (expression is not null && difference.Find(ColumnKind.Generated) is not null && difference.Find(ColumnKind.Type) is not null)
            || (expression is not null && difference.Find(ColumnKind.Generated) is not null && context.PostgresVersion < 17);
    }

    private IEnumerable<Operation> Create(Element wanted, Message? reason)
    {
        var needsValue = wanted.Get(ColumnKind.IsNotNull)
            && wanted.Get(ColumnKind.Default) is null && wanted.Get(ColumnKind.Generated) is null && wanted.Get(ColumnKind.Identity) is null;
        foreach (var operation in ReleaseName(wanted))
        {
            yield return operation;
        }

        yield return new(_id, OperationKind.Create, $"{_table} ADD COLUMN {ColumnKind.Definition(wanted, context.PostgresVersion)}", TableMessages.PlanCreateColumn(_id))
        {
            Reason = reason,

            // PostgreSQL computes a value for each row, except for a constant or a virtual column.
            RequiresExclusiveLock = wanted.Get(ColumnKind.Identity) is not null
                || (wanted.Get(ColumnKind.Generated) is not null && !wanted.Get(ColumnKind.IsVirtual))
                || (wanted.Get(ColumnKind.Default) is { } value && !IsConstant(value)),
            DataLoss = needsValue ? TableMessages.RiskNoValue(_id) : null,
            DataLossCondition = needsValue ? $"EXISTS (SELECT FROM {TargetTable().ToSql()})" : null,
            DataLossTables = needsValue ? [TargetTable()] : [],
        };
        foreach (var operation in Complete(wanted, context))
        {
            yield return operation;
        }

        // The other tables that now have it can say something else.
        foreach (var operation in Copies(_id).SelectMany(copy => Override(copy, context)))
        {
            yield return operation with { Element = _id };
        }

        if (wanted.Comment is not null)
        {
            yield return ColumnKind.PlanComment(wanted);
        }
    }

    /// <summary>What <c>CREATE TABLE</c> says about a column that the table gets from another one, or <see langword="null"/> when it says the same.</summary>
    public static string? DefinitionOfCopy(Element column, PlanningContext context)
    {
        if (context.Source.Find(column.ImpliedBy!) is not { } origin)
        {
            return null;
        }

        var hasOtherDefault = !Equals(column.ValueOf(ColumnKind.Default), origin.ValueOf(ColumnKind.Default));
        var isStricter = column.Get(ColumnKind.IsNotNull) && !origin.Get(ColumnKind.IsNotNull);
        return !hasOtherDefault && !isStricter ? null : string.Concat(
            SqlIdentifier.Quote(column.Id.Name.Name),
            context.Source.ParentOf(column.Id)?.Get(TableKind.PartitionOf) is null ? $" {ColumnKind.TypeOf(column)}" : "",
            hasOtherDefault ? $" DEFAULT {(column.Get(ColumnKind.Default) is { } value ? ColumnKind.DefaultOf(value) : "NULL")}" : "",
            !isStricter ? "" : column.Get(ColumnKind.NotNullName) is { } name ? $" CONSTRAINT {SqlIdentifier.Quote(name)} NOT NULL" : " NOT NULL");
    }

    /// <summary>What a table says about a column that it just got from another one, with the values of that one.</summary>
    public static IEnumerable<Operation> Override(Element column, PlanningContext context)
    {
        if (context.Source.Find(column.ImpliedBy!) is not { } origin)
        {
            return [];
        }

        // Nobody wants to lose data that is not there yet.
        ImmutableArray<ElementProperty> given = context.IsDefinition ? [ColumnKind.Storage, ColumnKind.Compression] : [ColumnKind.Default, ColumnKind.Storage, ColumnKind.Compression, ColumnKind.IsNotNull];
        ImmutableArray<PropertyDifference> properties = [.. given.Concat([ColumnKind.Statistics, ElementProperty.Comment])
            .Select(property => new PropertyDifference(property, column.ValueOf(property), given.Contains(property) ? origin.ValueOf(property) : null)).Where(item => !Equals(item.Source, item.Target))];
        var before = column.ToBuilder();
        before.Comment = null;
        before.Set(ColumnKind.Default, origin.Get(ColumnKind.Default)).Set(ColumnKind.Storage, origin.Get(ColumnKind.Storage)).Set(ColumnKind.Compression, origin.Get(ColumnKind.Compression))
            .Set(ColumnKind.IsNotNull, origin.Get(ColumnKind.IsNotNull)).Set(ColumnKind.Statistics, null);
        return properties.IsEmpty ? [] : new ColumnPlan(new(DifferenceKind.Alter, column, before.Build(), properties, []), context) { _isAlone = true }.Operations()
            .Select(operation => operation with { DataLoss = null, DataLossCondition = null, DataLossTables = [] });
    }

    /// <summary>The same column in the tables that get it from this one, now and after the deployment.</summary>
    private IEnumerable<Element> Copies(ElementId column) => _isAlone ? [] : context.Source.Dependencies.DependentsOf(column).Select(dependency => context.Source.Find(dependency.Dependent)).OfType<Element>().Distinct()
        .Where(copy => column.Equals(copy.ImpliedBy) && TableInheritance.StaysUnder(TableKind.IdOf(copy.Id.Name.Qualifier!), TableKind.IdOf(column.Name.Qualifier!), context.Comparison))
        .SelectMany(copy => Copies(copy.Id).Prepend(copy));

    /// <summary>Whether a column had and will have what the changed one has, through all the tables between them.</summary>
    private bool Follows(Element copy, ElementProperty property) => context.Target.Find(copy.Id) is { } current && TableInheritance.Follows(copy, current, property, context.Comparison)
        && (copy.ImpliedBy!.Equals(_id) || Follows(context.Source.Find(copy.ImpliedBy)!, property));

    /// <summary>Changes the column, and those of the other tables that follow it. The rest stays.</summary>
    /// <param name="property">What changes.</param>
    /// <param name="action">The end of the statement.</param>
    /// <param name="description">What it does.</param>
    /// <param name="mustSetAll">Whether something before this one also changed the others.</param>
    private IEnumerable<Operation> Spread(ElementProperty property, Func<Element, string?> action, Message description, bool mustSetAll = false)
    {
        var copies = Copies(_id).ToList();
        if (copies.TrueForAll(copy => Follows(copy, property)))
        {
            return action(difference.Source!) is { } text ? [Change(text, description)] : [];
        }

        return copies.Where(copy => mustSetAll || Follows(copy, property)).Prepend(difference.Source!).Select(column => (column.Id, Action: action(column))).Where(item => item.Action is not null)
            .Select(item => new Operation(_id, OperationKind.Alter, $"ALTER TABLE ONLY {item.Id.Name.Qualifier!.ToSql()} ALTER COLUMN {_column} {item.Action}", description));
    }

    /// <summary>What the definition of a new column cannot say.</summary>
    public static IEnumerable<Operation> Complete(Element column, PlanningContext context)
    {
        if (column.Get(ColumnKind.Storage) is { } storage && context.PostgresVersion < ColumnKind.StorageVersion)
        {
            yield return Change(column.Id, $"SET STORAGE {storage.ToUpperInvariant()}", TableMessages.PlanSetStorage(column.Id));
        }

        if (column.Get(ColumnKind.Statistics) is { } statistics)
        {
            yield return Change(column.Id, string.Create(CultureInfo.InvariantCulture, $"SET STATISTICS {statistics}"), TableMessages.PlanSetStatistics(column.Id));
        }
    }

    /// <summary>Drops the column, and the ones of other tables that come from it, except those that the project keeps.</summary>
    /// <param name="current">The column.</param>
    /// <param name="reason">Why, if the project still has it.</param>
    /// <param name="comesBack">Whether a new one replaces it, also in the other tables.</param>
    private IEnumerable<Operation> Drop(Element current, Message? reason, bool comesBack = false)
    {
        var isOnly = !comesBack && IsKeptBelow(current);
        yield return DropOne(current, reason, isOnly);
        foreach (var copy in CopiesNow(current))
        {
            if (comesBack ? copy.Get(ColumnKind.IsLocal) : isOnly && !copy.Get(ColumnKind.IsLocal) && context.Source.Find(copy.Id) is null)
            {
                foreach (var operation in Drop(copy, reason, comesBack))
                {
                    yield return operation with { Element = _id };
                }
            }
        }
    }

    /// <summary>The columns of other tables that come from this one, before the deployment.</summary>
    private IEnumerable<Element> CopiesNow(Element column) => context.Target.OfKind(ColumnKind.KindId)
        .Where(other => column.Id.Equals(other.ImpliedBy) && TableInheritance.StaysUnder(TableKind.IdOf(other.Id.Name.Qualifier!), TableKind.IdOf(column.Id.Name.Qualifier!), context.Comparison));

    /// <summary>Whether another table keeps the column, and would lose it too.</summary>
    private bool IsKeptBelow(Element column) => CopiesNow(column).Any(copy => !copy.Get(ColumnKind.IsLocal) && (context.Source.Find(copy.Id) is not null || IsKeptBelow(copy)));

    private Operation DropOne(Element current, Message? reason, bool isOnly)
    {
        // PostgreSQL can compute the values of a generated column again. Not those in the rows that other columns have.
        var isComputed = current.Get(ColumnKind.Generated) is not null;
        var holders = TypeNames.FindColumns(context.Target.ParentOf(current.Id)!, context);
        var hasData = !isComputed || !holders.IsEmpty;

        var isLocal = current.ImpliedBy is not null && current.Id.Equals(_id) && current.Get(ColumnKind.IsLocal)
            && TableInheritance.StaysUnder(TableKind.IdOf(_id.Name.Qualifier!), TableKind.IdOf(current.ImpliedBy.Name.Qualifier!), context.Comparison);
        return new(_id, OperationKind.Drop, $"ALTER TABLE {(isOnly ? "ONLY " : "")}{current.Id.Name.Qualifier!.ToSql()} DROP COLUMN {_column}", TableMessages.PlanDropColumn(current.Id))
        {
            // PostgreSQL refuses it while the other table has the column.
            Phase = isLocal ? OperationPhase.Late : OperationPhase.Main,
            Reason = reason,
            DataLoss = hasData ? TableMessages.RiskValues(current.Id) : null,
            DataLossCondition = hasData ? string.Join(" OR ", holders.Select(holder => HasValue(holder, "IS DISTINCT FROM NULL")).Prepend(isComputed ? null : HasValue(current, "IS NOT NULL", isOnly)).OfType<string>()) : null,
            DataLossTables = hasData ? [.. holders.Prepend(current).Select(column => column.Id.Name.Qualifier!).Distinct()] : [],
        };
    }

    private IEnumerable<Operation> Alter(Element wanted, Element current)
    {
        var (value, previousValue) = (wanted.Get(ColumnKind.Default), current.Get(ColumnKind.Default));
        var (identity, previousIdentity) = (wanted.Get(ColumnKind.Identity), current.Get(ColumnKind.Identity));
        var changesType = difference.Find(ColumnKind.Type) is not null || difference.Find(ColumnKind.Collation) is not null;
        var changesDefault = difference.Find(ColumnKind.Default) is not null;

        // PostgreSQL would convert the default value too, and it cannot always.
        var left = difference.Find(ColumnKind.Default)?.Leaves ?? [];
        var dropsDefault = previousValue is not null && (value is null ? changesDefault : changesType || !left.IsEmpty);
        if (changesType && (dropsDefault || Copies(_id).Any(copy => context.Target.Find(copy.Id)?.Get(ColumnKind.Default) is not null)))
        {
            yield return Change("DROP DEFAULT", TableMessages.PlanDropDefault(_id)) with { Leaves = left };
        }
        else if (dropsDefault)
        {
            foreach (var operation in Spread(ColumnKind.Default, _ => "DROP DEFAULT", TableMessages.PlanDropDefault(_id), mustSetAll: !left.IsEmpty))
            {
                yield return operation with { Leaves = left };
            }
        }

        if (previousIdentity is not null && identity is null)
        {
            // Its sequence has a name that another one can take.
            yield return Change("DROP IDENTITY", TableMessages.PlanDropIdentity(_id)) with { Phase = OperationPhase.Early };
        }

        if (current.Get(ColumnKind.Generated) is not null && wanted.Get(ColumnKind.Generated) is null)
        {
            yield return Change("DROP EXPRESSION", TableMessages.PlanDropExpression(_id));
        }

        if (changesType)
        {
            yield return ChangeType(wanted, current) with { Reattaches = true };
        }

        if (difference.Find(ColumnKind.Generated) is not null && wanted.Get(ColumnKind.Generated) is { } expression)
        {
            yield return Change($"SET EXPRESSION AS ({expression})", TableMessages.PlanSetExpression(_id)) with { RequiresExclusiveLock = !wanted.Get(ColumnKind.IsVirtual) };
        }

        if (value is not null && (changesDefault || dropsDefault))
        {
            var reason = difference.Find(ColumnKind.Default) is { IsUnverifiable: true } ? TableMessages.ReasonUnsureDefault() : null;
            foreach (var operation in Spread(ColumnKind.Default, column => column.Get(ColumnKind.Default) is { } text ? $"SET DEFAULT {ColumnKind.DefaultOf(text)}" : null, TableMessages.PlanSetDefault(_id), mustSetAll: changesType || !left.IsEmpty))
            {
                yield return operation with { Reason = reason };
            }
        }
        else if (changesType)
        {
            foreach (var copy in Copies(_id).Where(copy => copy.Get(ColumnKind.Default) is not null))
            {
                yield return new(_id, OperationKind.Alter, $"ALTER TABLE ONLY {copy.Id.Name.Qualifier!.ToSql()} ALTER COLUMN {_column} SET DEFAULT {ColumnKind.DefaultOf(copy.Get(ColumnKind.Default)!)}", TableMessages.PlanSetDefault(copy.Id));
            }
        }

        // Another type starts with its own way to store long values.
        if (difference.Find(ColumnKind.Storage) is { } storage ? storage.Source is not null || !changesType : changesType && wanted.Get(ColumnKind.Storage) is not null)
        {
            foreach (var operation in Spread(ColumnKind.Storage, column => $"SET STORAGE {StorageOf(column).ToUpperInvariant()}", TableMessages.PlanSetStorage(_id), mustSetAll: changesType))
            {
                yield return operation;
            }
        }

        if (difference.Find(ColumnKind.Compression) is not null || (changesType && wanted.Get(ColumnKind.Compression) is not null))
        {
            yield return Change($"SET COMPRESSION {(wanted.Get(ColumnKind.Compression) is { } compression ? SqlIdentifier.Quote(compression) : "DEFAULT")}", TableMessages.PlanSetCompression(_id));
        }

        if (difference.Find(ColumnKind.Statistics) is not null)
        {
            yield return Change(string.Create(CultureInfo.InvariantCulture, $"SET STATISTICS {wanted.Get(ColumnKind.Statistics) ?? -1}"), TableMessages.PlanSetStatistics(_id), isOnly: Copies(_id).Any());
        }

        if (difference.Find(ColumnKind.IsNotNull) is null && wanted.Get(ColumnKind.IsNotNull) && difference.Find(ColumnKind.NotNullName) is not null
            && wanted.Get(ColumnKind.NotNullName) is { } name)
        {
            foreach (var operation in ReleaseName(wanted))
            {
                yield return operation;
            }

            yield return new(_id, OperationKind.Alter, $"{_table} RENAME CONSTRAINT {SqlIdentifier.Quote(NotNullNames.After(current, context))} TO {SqlIdentifier.Quote(name)}", TableMessages.PlanRenameNotNull(_id));
        }

        if (difference.Find(ColumnKind.IsNotNull) is not null && wanted.Get(ColumnKind.IsNotNull))
        {
            foreach (var operation in ReleaseName(wanted))
            {
                yield return operation;
            }

            var setNotNull = Change("SET NOT NULL", TableMessages.PlanSetNotNull(_id));
            yield return (wanted.Get(ColumnKind.NotNullName) is { } newName
                ? setNotNull with { Sql = $"{_table} ADD CONSTRAINT {SqlIdentifier.Quote(newName)} NOT NULL {_column}" }
                : setNotNull) with
            {
                RequiresExclusiveLock = true,
                DataLoss = TableMessages.RiskNull(_id),
                DataLossCondition = HasValue(current, "IS NULL"),
                DataLossTables = [current.Id.Name.Qualifier!],
            };
        }

        if (identity is not null && previousIdentity is null)
        {
            yield return Change($"ADD {ColumnKind.IdentityOf(wanted)}", TableMessages.PlanAddIdentity(_id));
        }
        else if (identity is not null && (difference.Find(ColumnKind.Identity) is not null || difference.Find(ColumnKind.IdentityOptions) is not null))
        {
            // The value that it had cannot be right any more when the two ranges have nothing in common.
            var (options, previousOptions) = (OptionsOf(wanted), OptionsOf(current));
            var restart = previousOptions.Maximum < options.Minimum || previousOptions.Minimum > options.Maximum ? " RESTART" : "";
            yield return Change($"SET GENERATED {identity.ToUpperInvariant()} {options.ToFullSql("SET ")}{restart}", TableMessages.PlanAlterIdentity(_id));
        }

        // An identity column cannot accept NULL.
        if (difference.Find(ColumnKind.IsNotNull) is not null && !wanted.Get(ColumnKind.IsNotNull))
        {
            yield return Change("DROP NOT NULL", TableMessages.PlanDropNotNull(_id));
            foreach (var copy in Copies(_id).Where(copy => copy.Get(ColumnKind.IsNotNull)))
            {
                yield return new(_id, OperationKind.Alter, $"ALTER TABLE {copy.Id.Name.Qualifier!.ToSql()} ALTER COLUMN {_column} SET NOT NULL", TableMessages.PlanSetNotNull(copy.Id)) { RequiresExclusiveLock = true };
            }
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return ColumnKind.PlanComment(wanted);
        }
    }

    private IEnumerable<Operation> ReleaseName(Element wanted) =>
        wanted.Get(ColumnKind.NotNullName) is { } name ? NotNullNames.Release(_id, name, context) : [];

    private string StorageOf(Element column) => column.Get(ColumnKind.Storage)
        ?? (context.PostgresVersion < ColumnKind.StorageVersion ? ColumnStorage.UsualOf(column.Get(ColumnKind.Type)!, context.Source) ?? ColumnStorage.Extended : "default");

    private Operation Change(string action, Message description, bool isOnly = false) => Change(_id, action, description, isOnly);

    private static Operation Change(ElementId column, string action, Message description, bool isOnly = false) =>
        new(column, OperationKind.Alter, $"ALTER TABLE {(isOnly ? "ONLY " : "")}{column.Name.Qualifier!.ToSql()} ALTER COLUMN {SqlIdentifier.Quote(column.Name.Name)} {action}", description);

    private Operation ChangeType(Element wanted, Element current)
    {
        var (type, previous) = (TypeNameNormalizer.Normalize(wanted.Get(ColumnKind.Type)!), TypeNameNormalizer.Normalize(current.Get(ColumnKind.Type)!));

        if (type == previous && difference.Find(ColumnKind.Type) is not null)
        {
            var loss = TypeConversion.LossOf(current, previous, context);
            return Change($"TYPE {ColumnKind.TypeOf(wanted)} USING {_column}::text::{type}", TableMessages.PlanReattachColumn(_id, type)) with
            {
                RequiresExclusiveLock = true,
                BreaksDependents = true,
                Reason = TableMessages.ReasonReplacedType(type),
                DataLoss = loss is null ? null : TableMessages.RiskReplacedType(_id, type),
                DataLossCondition = loss,
                DataLossTables = loss is null ? [] : [current.Id.Name.Qualifier!],
            };
        }

        // What a domain adds to its type does not count: PostgreSQL stops when a value breaks a condition.
        var (baseType, previousBase) = (TypeNames.BaseOf(type, context.Source), TypeNames.BaseOf(previous, context.Target));

        // PostgreSQL refuses USING for a generated column: it computes it again.
        var isGenerated = wanted.Get(ColumnKind.Generated) is not null;

        // Nobody but the user knows how one value becomes several, or several become one.
        var isLost = !isGenerated && Parse(previousBase).IsArray != Parse(baseType).IsArray && !IsText(Parse(baseType)) && !IsText(Parse(previousBase));
        var conversion = isGenerated || type == previous ? "" : isLost ? $" USING NULL::{type}" : $" USING {_column}::{(HasCast(previousBase, baseType) ? "" : "text::")}{type}";
        var isSafe = isGenerated || IsWider(previousBase, baseType) || (TypeNames.IsEnum(previousBase, context.Target) && IsWider("text", baseType));
        return Change($"TYPE {ColumnKind.TypeOf(wanted)}{conversion}", type == previous ? TableMessages.PlanAlterCollation(_id) : TableMessages.PlanAlterType(_id, previous, type)) with
        {
            BreaksDependents = true,
            RequiresExclusiveLock = true,
            DataLoss = isSafe ? null : isLost ? TableMessages.RiskValues(_id) : TableMessages.RiskConversion(_id, previous, type),
            DataLossCondition = isSafe ? null : HasValue(current, "IS NOT NULL"),
            DataLossTables = isSafe ? [] : [current.Id.Name.Qualifier!],
        };
    }

    /// <summary>Whether PostgreSQL converts between two types. It always does from and to text.</summary>
    private bool HasCast(string from, string to)
    {
        var (source, target) = (Parse(from), Parse(to));
        if (source.Name.Equals(target.Name) || IsText(source) || IsText(target))
        {
            return true;
        }

        var version = Math.Clamp(context.PostgresVersion, Core.Options.ProjectOptions.MinimumPostgresVersion, Core.Options.ProjectOptions.MaximumPostgresVersion);
        return source.IsArray == target.IsArray && CatalogPacks.PostgreSql(version).FindCasts(source.Name, target.Name).IsFound;
    }

    private static bool IsText((QualifiedName Name, ImmutableArray<int> Modifiers, bool IsArray) type) =>
        !type.IsArray && type.Name is { Parts: [CatalogPack.SystemSchema, "text" or "varchar" or "bpchar"] };

    /// <summary>Whether every value of a type stays the same in another one.</summary>
    internal static bool IsWider(string from, string to)
    {
        if (from == to)
        {
            return true;
        }

        var (source, target) = (Parse(from), Parse(to));
        if (source.IsArray != target.IsArray)
        {
            return false;
        }

        var (first, second) = (SqlTypeNames.ToDisplay(source.Name), SqlTypeNames.ToDisplay(target.Name));
        if (Numbers.IndexOf(first) is >= 0 and var low && Numbers.IndexOf(second) is >= 0 and var high && low < high)
        {
            return target.Modifiers.IsEmpty;
        }

        return (first, second) switch
        {
            ("real", "double precision") => true,
            ("character varying", "text") => true,
            ("text", "character varying") => target.Modifiers.IsEmpty,
            ("character varying", "character varying") => target.Modifiers.IsEmpty || (source.Modifiers is [var length] && length <= target.Modifiers[0]),

            // As many digits before the point, and as many after.
            ("numeric", "numeric") => target.Modifiers.IsEmpty || (source.Modifiers is [var precision, var scale]
                && scale <= target.Modifiers[1] && precision - scale <= target.Modifiers[0] - target.Modifiers[1]),
            _ => false,
        };
    }

    private static (QualifiedName Name, ImmutableArray<int> Modifiers, bool IsArray) Parse(string type)
    {
        if (SqlTree.ParseNode($"NULL::{type}") is not TypeCast { TypeName: { } name })
        {
            return (new(type), [], false);
        }

        var parts = new QualifiedName([.. name.Names.Select(part => part.String.Sval)]);
        ImmutableArray<int> modifiers = [.. name.Typmods.Select(modifier => modifier.AConst?.Ival?.Ival ?? 0)];
        return (parts.Parts.Length == 1 ? new(CatalogPack.SystemSchema, parts.Name) : parts,
            parts.Name == "numeric" && modifiers.Length == 1 ? modifiers.Add(0) : modifiers, name.ArrayBounds.Count > 0);
    }

    private static bool IsConstant(string expression)
    {
        var node = SqlTree.ParseNode(expression);
        while (node is TypeCast cast)
        {
            node = cast.Arg.Unwrap();
        }

        return node is A_Const;
    }

    /// <summary>The options of the sequence, those that are not said included.</summary>
    private static Sequences.SequenceOptions OptionsOf(Element column)
    {
        var type = TypeNameNormalizer.Normalize(column.Get(ColumnKind.Type)!);
        var written = column.Get(ColumnKind.IdentityOptions).ToDictionary(
            option => option.Contains(' ', StringComparison.Ordinal) ? option[..option.LastIndexOf(' ')] : option,
            option => long.TryParse(option.Split(' ')[^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : 1, StringComparer.Ordinal);
        var defaults = Sequences.SequenceOptions.Default(type, written.GetValueOrDefault("INCREMENT BY", 1));
        var (minimum, maximum) = (written.GetValueOrDefault("MINVALUE", defaults.Minimum), written.GetValueOrDefault("MAXVALUE", defaults.Maximum));
        return defaults with
        {
            Minimum = minimum,
            Maximum = maximum,
            Start = written.GetValueOrDefault("START WITH", defaults.Increment > 0 ? minimum : maximum),
            Cache = written.GetValueOrDefault("CACHE", 1),
            IsCycle = written.ContainsKey("CYCLE"),
        };
    }

    /// <summary>A condition on the rows, with the names that the table has before any change.</summary>
    internal static string HasValue(Element current, string condition, bool isOnly = false) =>
        $"EXISTS (SELECT FROM {(isOnly ? "ONLY " : "")}{current.Id.Name.Qualifier!.ToSql()} WHERE {SqlIdentifier.Quote(current.Id.Name.Name)}{(condition.StartsWith(':') ? "" : " ")}{condition})";

    /// <summary>The name that the table has now.</summary>
    private QualifiedName TargetTable() =>
        context.Target.Elements.First(element => element.Id.Kind == TableKind.KindId && element.Id.Name.Equals(_id.Name.Qualifier)).Id.Name;
}
