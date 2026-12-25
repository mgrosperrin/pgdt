using Google.Protobuf;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Queries;
using PGDT.Elements.Routines;
using PGDT.Elements.Types;
using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>Finds the calls that follow a function to its new name, when other functions keep the old one.</summary>
internal static class Overloads
{
    /// <summary>Whether several functions have the name of the one that is renamed: the name alone does not tell which one a call means.</summary>
    public static bool Exist(RenamedNames names) =>
        RoutineDefinition.IsRoutine(names.From.Kind) && QuerySources.Of(names.Before).Catalog.FindRoutines(names.From.Name).Items.Length > 1;

    /// <summary>Writes the new name in the calls that mean the function, if <see cref="Exist"/>.</summary>
    /// <param name="root">Resolved SQL, before any other change.</param>
    /// <param name="names">What has another name.</param>
    /// <param name="calls">The types of what is in the SQL, from <see cref="QuerySources.Of(Model)"/>.</param>
    /// <returns>Whether something changed.</returns>
    public static bool Rename(IMessage root, RenamedNames names, CallTypes calls)
    {
        if (!Exist(names))
        {
            return false;
        }

        // All of them before the first change: a call can be inside another one, whose type depends on it.
        var catalog = (ProjectCatalog)QuerySources.Of(names.Before).Catalog;
        var found = root.Walk().Select(visit => visit.Node).Prepend(root).OfType<FuncCall>().Where(Means).Distinct(ReferenceEqualityComparer.Instance).Cast<FuncCall>().ToList();
        foreach (var call in found)
        {
            call.Funcname[0].String.Sval = names.To.Name.Parts[0];
            call.Funcname[1].String.Sval = names.To.Name.Name;
        }

        return found.Count > 0;

        bool Means(FuncCall call)
        {
            if (call.Funcname is not [{ String.Sval: { } schema }, { String.Sval: { } name }] || !new QualifiedName(schema, name).Equals(names.From.Name))
            {
                return false;
            }

            // When nobody can tell, the caller sees that the SQL does not use the functions that it should.
            var candidates = calls.FindRoutines(call).Items;
            return (candidates is [var only] ? only : calls.Choose(candidates, call.Args)) is not { } chosen || names.From.Equals(catalog.FindOwner(chosen)?.Id);
        }
    }

    /// <summary>The types of an expression that only uses the columns of one table.</summary>
    /// <param name="names">What has another name.</param>
    /// <param name="table">The old name of the table, if any.</param>
    public static CallTypes TypesOf(RenamedNames names, QualifiedName? table) => new(QuerySources.Of(names.Before).Catalog, [],
        column => table is not null && column.Fields is [.., { String.Sval: { } name }] ? names.Before.Find(Tables.ColumnKind.IdOf(table, name))?.Get(Tables.ColumnKind.Type) : null);
}
