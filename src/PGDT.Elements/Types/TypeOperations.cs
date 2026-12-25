using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Types;

/// <summary>The operations that are the same for every sort of type.</summary>
internal static class TypeOperations
{
    /// <summary>Gives a type its new name and its comment.</summary>
    /// <param name="difference">A creation or a change.</param>
    /// <param name="statement"><c>TYPE</c> or <c>DOMAIN</c>.</param>
    public static IEnumerable<Operation> RenameAndComment(Difference difference, string statement)
    {
        var id = difference.Id;
        if (difference.RenamedFrom is { } previous)
        {
            yield return new(id, OperationKind.Rename, $"ALTER {statement} {previous.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(id.Name.Name)}", TypeMessages.PlanRenameType(previous, id));
        }

        if (difference.Kind == DifferenceKind.Create ? difference.Source!.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON {statement} {id.Name.ToSql()} IS {SqlLiteral.Quote(difference.Source!.Comment)}", TypeMessages.PlanCommentType(id));
        }
    }
}
