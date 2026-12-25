using System.Collections.Immutable;
using System.Text;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Types;

/// <summary>An enumeration: a type with a list of values.</summary>
public sealed class EnumKind : IElementKind, IStatementBinder, ICatalogReader, IElementPlanner, IElementRenamer, IPartRenamer
{
    /// <summary>The id of the kind.</summary>
    public const string KindId = "enum";

    /// <summary>The kind of a value in the id that a Refactorlog gives it. It is not an element.</summary>
    public const string LabelKind = "enum-value";

    /// <summary>The values, in the order that comparisons use.</summary>
    public static readonly ElementProperty<ImmutableArray<string>> Labels = ElementProperty.TextList("labels", TypeMessages.EnumPropertyLabels());

    /// <summary>Lets a deployment replace an enumeration, to remove or move values.</summary>
    public static readonly OptionDefinition<bool> ReplaceEnums = OptionDefinition.Flag("replaceEnums", OptionScope.Deployment, TypeMessages.OptionReplaceEnums());

    /// <summary>PGDT1039: a value that is there twice.</summary>
    public static readonly DiagnosticDescriptor RepeatedLabel = new("PGDT1039", DiagnosticSeverity.Error);

    /// <summary>PGDT1040: a value that is too long.</summary>
    public static readonly DiagnosticDescriptor LongLabel = new("PGDT1040", DiagnosticSeverity.Error);

    /// <summary>PGDT4014: values that go or move.</summary>
    public static readonly DiagnosticDescriptor CannotRemoveLabels = new("PGDT4014", DiagnosticSeverity.Error);

    /// <inheritdoc />
    public string Id => KindId;

    /// <inheritdoc />
    public Message DisplayName => TypeMessages.EnumDisplayName();

    /// <inheritdoc />
    public string NameScope => TypeNames.Scope;

    /// <inheritdoc />
    public ImmutableArray<ElementProperty> Properties => [Labels];

    /// <inheritdoc />
    public string DocumentationPage => TypeNames.DocumentationPage;

    /// <summary><c>COMMENT ON TYPE</c> is for all types: its target tells which one.</summary>
    public ImmutableArray<StatementShape> Statements => [StatementShape.Of<CreateEnumStmt>(), StatementShape.Of<CommentStmt>(ObjectType.ObjectType)];

    /// <inheritdoc />
    public ImmutableArray<CatalogQuery> Queries { get; } =
    [
        CatalogQuery.FromFile(typeof(EnumKind), "enums.sql", (row, context) =>
            context.Define(new(KindId, new(row.GetString(2), row.GetString(3))), new(row.GetFieldValue<uint>(0), row.GetFieldValue<uint>(1)))
                .Set(Labels, [.. row.GetFieldValue<string[]>(4)])
                .Comment = row.IsDBNull(5) ? null : row.GetString(5)),
    ];

    /// <inheritdoc />
    public void Bind(ParsedStatement statement, BindingContext context)
    {
        ArgumentNullException.ThrowIfNull(statement);
        ArgumentNullException.ThrowIfNull(context);
        if (statement.Statement is CommentStmt comment)
        {
            context.Supplement(TypeNames.TargetOf(comment.Object.TypeName), statement.GetNameSpanAfter("TYPE")).Comment = comment.Comment;
            return;
        }

        var create = (CreateEnumStmt)statement.Statement;
        var type = context.Define(new(KindId, TypeNames.Qualify(create.TypeName, context)), statement.GetNameSpanAfter("TYPE"));
        ImmutableArray<string> labels = [.. create.Vals.Select(value => value.String.Sval)];
        foreach (var label in labels.GroupBy(label => label, StringComparer.Ordinal).Where(group => group.Count() > 1).Select(group => group.Key))
        {
            context.Diagnostics.Add(new(RepeatedLabel, type.Origin, TypeMessages.PGDT1039(type.Id, label)));
        }

        foreach (var label in labels.Where(label => Encoding.UTF8.GetByteCount(label) > SqlIdentifier.MaximumBytes))
        {
            context.Diagnostics.Add(new(LongLabel, type.Origin, TypeMessages.PGDT1040(label, type.Id, SqlIdentifier.MaximumBytes)));
        }

        type.Set(Labels, labels);
    }

    /// <inheritdoc />
    public string PartKind => LabelKind;

    /// <inheritdoc />
    public ImmutableArray<string> GetPartNames(Element element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return element.Get(Labels);
    }

    /// <inheritdoc />
    public Operation RenamePart(Element element, string oldName, string newName)
    {
        ArgumentNullException.ThrowIfNull(element);
        return new(
            element.Id, OperationKind.Rename, $"ALTER TYPE {element.Id.Name.ToSql()} RENAME VALUE {SqlLiteral.Quote(oldName)} TO {SqlLiteral.Quote(newName)}",
            TypeMessages.PlanRenameLabel(oldName, element.Id, newName));
    }

    /// <inheritdoc />
    public void RenamePart(ElementBuilder element, string oldName, string newName)
    {
        ArgumentNullException.ThrowIfNull(element);
        element.Set(Labels, [.. element.Get(Labels).Select(label => label == oldName ? newName : label)]);
    }

    /// <summary>
    /// PostgreSQL can only add values, and only before any other change (<see cref="OperationPhase.First"/>): one that
    /// takes the old name of another one comes too soon.
    /// </summary>
    public bool MustReplace(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        return difference.Find(Labels) is not null
            && (!IsExtended(difference) || difference.RenamedParts.Any(part => difference.Source!.Get(Labels).Contains(part.From.Name.Name) && !difference.Target!.Get(Labels).Contains(part.From.Name.Name)));
    }

    /// <inheritdoc />
    public ReplacedElement? SetAside(Difference difference, PlanningContext context)
    {
        ArgumentNullException.ThrowIfNull(difference);
        ArgumentNullException.ThrowIfNull(context);
        var replaced = TypeNames.SetAside(difference, "TYPE", context);
        return difference.Find(Labels) is null || IsExtended(difference) || context.Options.Get(ReplaceEnums) ? replaced
            : replaced with { Operations = [.. replaced.Operations.Select(operation => operation with { Refusal = new(CannotRemoveLabels, null, TypeMessages.PGDT4014(difference.Id, ReplaceEnums.Name)) })] };
    }

    /// <inheritdoc />
    public bool CanMove(Element element) => true;

    /// <inheritdoc />
    public IEnumerable<Operation> Rename(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [TypeOperations.Rename(element, newId, "TYPE")];
    }

    /// <inheritdoc />
    public IEnumerable<Operation> Move(Element element, ElementId newId)
    {
        ArgumentNullException.ThrowIfNull(element);
        ArgumentNullException.ThrowIfNull(newId);
        return [TypeOperations.Move(element, newId, "TYPE")];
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

        var type = difference.Source!;
        var labels = type.Get(Labels);
        if (difference.Kind == DifferenceKind.Create)
        {
            yield return new(id, OperationKind.Create, $"CREATE TYPE {id.Name.ToSql()} AS ENUM ({string.Join(", ", labels.Select(label => SqlLiteral.Quote(label)))})", TypeMessages.PlanCreateType(id));
        }
        else if (difference.Find(Labels) is not null)
        {
            var known = difference.Target!.Get(Labels).ToHashSet(StringComparer.Ordinal);
            var database = context.ToDatabase(id).Name.ToSql();
            for (var index = 0; index < labels.Length; index++)
            {
                if (known.Add(labels[index]))
                {
                    // The one before is there already: it was, or it was just added. Nothing has its new name yet.
                    var place = index > 0 ? $" AFTER {OldLabel(labels[index - 1])}" : known.Count > 1 ? $" BEFORE {OldLabel(difference.Target.Get(Labels)[0])}" : "";
                    yield return new(id, OperationKind.Alter, $"ALTER TYPE {database} ADD VALUE {SqlLiteral.Quote(labels[index])}{place}", TypeMessages.PlanAddLabel(labels[index], id))
                    {
                        // PostgreSQL refuses to use the value before it is committed.
                        Phase = OperationPhase.First,
                    };
                }
            }
        }

        foreach (var operation in TypeOperations.Comment(difference, "TYPE"))
        {
            yield return operation;
        }

        string OldLabel(string label) => SqlLiteral.Quote(difference.RenamedParts.Where(part => part.To.Name.Name == label).Select(part => part.From.Name.Name).FirstOrDefault(label));
    }

    /// <summary>Whether the values of the Target are still there, in the same order.</summary>
    private static bool IsExtended(Difference difference)
    {
        var current = difference.Target!.Get(Labels);
        return difference.Source!.Get(Labels).Where(current.Contains).SequenceEqual(current, StringComparer.Ordinal);
    }
}
