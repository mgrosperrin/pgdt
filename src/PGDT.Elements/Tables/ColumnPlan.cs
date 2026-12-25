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

    private readonly ElementId _id = difference.Id;
    private readonly string _table = $"ALTER TABLE {difference.Id.Name.Qualifier!.ToSql()}";
    private readonly string _column = SqlIdentifier.Quote(difference.Id.Name.Name);

    /// <summary>The operations, in order.</summary>
    public IEnumerable<Operation> Operations() => difference switch
    {
        { Kind: DifferenceKind.Create, Source: { } wanted } => Create(wanted, null),
        { Kind: DifferenceKind.Drop, Target: { } current } => [Drop(current, null)],
        { Source: { } wanted, Target: { } current } => Rename(current).Concat(
            MustRecreate(wanted, current) ? Create(wanted, TableMessages.ReasonGeneratedColumn()).Prepend(Drop(current, TableMessages.ReasonGeneratedColumn())) : Alter(wanted, current)),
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

    private IEnumerable<Operation> Rename(Element current)
    {
        if (difference.RenamedFrom is { } previous && !previous.Name.Name.Equals(_id.Name.Name, StringComparison.Ordinal))
        {
            yield return new(_id, OperationKind.Rename, $"{_table} RENAME COLUMN {SqlIdentifier.Quote(current.Id.Name.Name)} TO {_column}", TableMessages.PlanRenameColumn(previous, _id));
        }
    }

    private IEnumerable<Operation> Create(Element wanted, Message? reason)
    {
        var needsValue = wanted.Get(ColumnKind.IsNotNull)
            && wanted.Get(ColumnKind.Default) is null && wanted.Get(ColumnKind.Generated) is null && wanted.Get(ColumnKind.Identity) is null;
        foreach (var operation in ReleaseName(wanted))
        {
            yield return operation;
        }

        yield return new(_id, OperationKind.Create, $"{_table} ADD COLUMN {ColumnKind.Definition(wanted)}", TableMessages.PlanCreateColumn(_id))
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
        if (wanted.Comment is not null)
        {
            yield return ColumnKind.PlanComment(wanted);
        }
    }

    private Operation Drop(Element current, Message? reason)
    {
        // PostgreSQL can compute the values of a generated column again. Not those in the rows that other columns have.
        var isComputed = current.Get(ColumnKind.Generated) is not null;
        var holders = TypeNames.FindColumns(context.Target.ParentOf(current.Id)!, context);
        var hasData = !isComputed || !holders.IsEmpty;
        return new(_id, OperationKind.Drop, $"{_table} DROP COLUMN {_column}", TableMessages.PlanDropColumn(_id))
        {
            Reason = reason,
            DataLoss = hasData ? TableMessages.RiskValues(_id) : null,
            DataLossCondition = hasData ? string.Join(" OR ", holders.Select(holder => HasValue(holder, "IS DISTINCT FROM NULL")).Prepend(isComputed ? null : HasValue(current, "IS NOT NULL")).OfType<string>()) : null,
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
        var dropsDefault = previousValue is not null && (value is null ? changesDefault : changesType);
        if (dropsDefault)
        {
            yield return Change("DROP DEFAULT", TableMessages.PlanDropDefault(_id));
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
            yield return Change($"SET DEFAULT {ColumnKind.DefaultOf(value)}", TableMessages.PlanSetDefault(_id)) with
            {
                Reason = difference.Find(ColumnKind.Default) is { IsUnverifiable: true } ? TableMessages.ReasonUnsureDefault() : null,
            };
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
        }

        if (difference.Find(ElementProperty.Comment) is not null)
        {
            yield return ColumnKind.PlanComment(wanted);
        }
    }

    private IEnumerable<Operation> ReleaseName(Element wanted) =>
        wanted.Get(ColumnKind.NotNullName) is { } name ? NotNullNames.Release(_id, name, context) : [];

    private Operation Change(string action, Message description) =>
        new(_id, OperationKind.Alter, $"{_table} ALTER COLUMN {_column} {action}", description);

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
        return Change($"TYPE {ColumnKind.TypeOf(wanted)}{conversion}", TableMessages.PlanAlterType(_id, previous, type)) with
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
    internal static string HasValue(Element current, string condition) =>
        $"EXISTS (SELECT FROM {current.Id.Name.Qualifier!.ToSql()} WHERE {SqlIdentifier.Quote(current.Id.Name.Name)}{(condition.StartsWith(':') ? "" : " ")}{condition})";

    /// <summary>The name that the table has now.</summary>
    private QualifiedName TargetTable() =>
        context.Target.Elements.First(element => element.Id.Kind == TableKind.KindId && context.ToSource(element.Id).Name.Equals(_id.Name.Qualifier)).Id.Name;
}
