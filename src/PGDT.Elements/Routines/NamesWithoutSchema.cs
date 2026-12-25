using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>The names in the text of a function that only mean something with the right search path.</summary>
internal sealed class NamesWithoutSchema
{
    private readonly HashSet<string> _relations = new(StringComparer.Ordinal), _types = new(StringComparer.Ordinal), _functions = new(StringComparer.Ordinal), _operators = new(StringComparer.Ordinal);

    /// <summary>Reads the names, before anything gives them a schema.</summary>
    public NamesWithoutSchema(IEnumerable<IMessage> statements)
    {
        foreach (var node in statements.SelectMany(statement => statement.Walk()).Select(visit => visit.Node))
        {
            switch (node)
            {
                case RangeVar { Schemaname: "" } relation:
                    _relations.Add(relation.Relname);
                    break;
                case TypeName type:
                    Add(_types, type.Names);
                    break;
                case FuncCall function:
                    Add(_functions, function.Funcname);
                    break;
                case A_Expr expression:
                    Add(_operators, expression.Name);
                    break;
            }
        }

        static void Add(HashSet<string> names, RepeatedField<Node> parts)
        {
            if (parts is [{ String.Sval: { } name }])
            {
                names.Add(name);
            }
        }
    }

    /// <summary>Whether something is not in the schema of PostgreSQL, which it always finds.</summary>
    /// <param name="catalog">What is known.</param>
    /// <param name="dependencies">What the text uses.</param>
    public bool NeedPath(ICatalog catalog, IEnumerable<Dependency> dependencies)
    {
        var all = _relations.Concat(_types).Concat(_functions).ToHashSet(StringComparer.Ordinal);
        return dependencies.Any(dependency => all.Contains(dependency.DependsOn.Name.Name))
            || _relations.Any(name => !catalog.FindRelations(In(name)).IsFound)
            || _types.Any(name => !catalog.FindTypes(In(name)).IsFound)
            || _functions.Any(name => !catalog.FindRoutines(In(name)).IsFound)
            || _operators.Any(name => !catalog.FindOperators(In(name)).IsFound);

        static QualifiedName In(string name) => new(CatalogPack.SystemSchema, name);
    }
}
