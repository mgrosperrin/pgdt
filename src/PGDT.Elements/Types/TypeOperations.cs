using PGDT.Core.Kinds;
using PGDT.Core.Modeling;

namespace PGDT.Elements.Types;

/// <summary>The operations that are the same for every sort of type.</summary>
internal static class TypeOperations
{
    /// <summary>Gives a type its new name.</summary>
    /// <param name="element">The type as it is.</param>
    /// <param name="newId">Its new id.</param>
    /// <param name="statement"><c>TYPE</c> or <c>DOMAIN</c>.</param>
    public static Operation Rename(Element element, ElementId newId, string statement) => new(
        newId, OperationKind.Rename, $"ALTER {statement} {element.Id.Name.ToSql()} RENAME TO {SqlIdentifier.Quote(newId.Name.Name)}", TypeMessages.PlanRenameType(element.Id, newId));

    /// <summary>Takes a type to another schema.</summary>
    /// <param name="element">The type as it is.</param>
    /// <param name="newId">Its new id.</param>
    /// <param name="statement"><c>TYPE</c> or <c>DOMAIN</c>.</param>
    public static Operation Move(Element element, ElementId newId, string statement) => new(
        newId, OperationKind.Rename, $"ALTER {statement} {element.Id.Name.ToSql()} SET SCHEMA {SqlIdentifier.Quote(newId.Name.Parts[0])}", TypeMessages.PlanMoveType(element.Id, newId));

    /// <summary>Gives a type its comment.</summary>
    /// <param name="difference">A creation or a change.</param>
    /// <param name="statement"><c>TYPE</c> or <c>DOMAIN</c>.</param>
    public static IEnumerable<Operation> Comment(Difference difference, string statement)
    {
        var id = difference.Id;
        if (difference.Kind == DifferenceKind.Create ? difference.Source!.Comment is not null : difference.Find(ElementProperty.Comment) is not null)
        {
            yield return new(id, OperationKind.Alter, $"COMMENT ON {statement} {id.Name.ToSql()} IS {SqlLiteral.Quote(difference.Source!.Comment)}", TypeMessages.PlanCommentType(id));
        }
    }
}
