using System.Collections;
using Google.Protobuf;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Queries;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>The statements inside a function.</summary>
internal static class RoutineQueries
{
    /// <summary>What the body of a function can use besides the tables.</summary>
    public static QueryParameters ParametersOf(Element routine) => new(
        routine.Id.Name.Name,
        [.. RoutineDefinition.ArgumentsOf(routine).Where(argument => argument.IsInput).Select(argument => new QueryColumn(argument.Name ?? "", argument.Type))]);

    /// <summary>The query that gives the value of <c>RETURN</c>, or the statement itself.</summary>
    public static IMessage ToQuery(IMessage statement) => statement is ReturnStmt result ? new SelectStmt { TargetList = { new Node { ResTarget = new() { Val = result.Returnval } } } } : statement;

    /// <summary>Compares two statements that PostgreSQL has read, which it changes.</summary>
    public static ComparisonResult Compare(IMessage wanted, Element source, Model sourceModel, IMessage current, Element target, Model targetModel)
    {
        if (wanted.GetType() != current.GetType())
        {
            return ComparisonResult.Different;
        }

        var (left, right) = (WithNumbers(ToQuery(wanted), source, sourceModel), WithNumbers(ToQuery(current), target, targetModel));
        return QueryAnalysis.CanRead(left) ? QueryComparison.Compare(left, sourceModel, right, targetModel, (ParametersOf(source), ParametersOf(target)))
            : PostgresSqlParser.Instance.Deparse(left) == PostgresSqlParser.Instance.Deparse(right) ? ComparisonResult.Equal
            : ComparisonResult.Unverifiable;
    }

    /// <summary>
    /// Everything in a statement, with what holds each part, so that another one can replace it: <c>Walk</c> only gives
    /// some of the holders. What the caller changes in one is not visited.
    /// </summary>
    /// <param name="statement">The statement.</param>
    /// <returns>The parts, each one time.</returns>
    public static IEnumerable<IMessage> NodesOf(IMessage statement)
    {
        // What was there at the start: (a, b) = (1, 2) has one source for two columns.
        var seen = new HashSet<IMessage>(ReferenceEqualityComparer.Instance);
        var next = new Stack<IMessage>([statement]);
        while (next.TryPop(out var node))
        {
            if (!seen.Add(node))
            {
                continue;
            }

            foreach (var value in node.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Accessor.GetValue(node)))
            {
                foreach (var child in value is IMessage message ? [message] : value is IList list ? list.OfType<IMessage>() : [])
                {
                    next.Push(child);
                }
            }
        }

        return seen;
    }

    /// <summary>
    /// Writes each parameter by its number and with its type: PostgreSQL adds the name of the function to some of them, and
    /// a query knows nothing of either.
    /// </summary>
    private static IMessage WithNumbers(IMessage statement, Element routine, Model model)
    {
        var parameters = ParametersOf(routine);
        var analysis = QueryAnalysis.Of(statement, QuerySources.Of(model), parameters);
        foreach (var node in NodesOf(statement))
        {
            if (node is Node { ColumnRef: { } column } holder && analysis.Uses.TryGetValue(column, out var use))
            {
                if (use.Item == analysis.ParameterItem && use.Index >= 0)
                {
                    Write(holder, use.Index);
                }
                else if (use.Item.Parameter > 0)
                {
                    // p.a is (p).a.
                    var whole = new Node();
                    Write(whole, use.Item.Parameter - 1);
                    if (use.Index >= 0)
                    {
                        holder.AIndirection = new() { Arg = whole, Indirection = { new Node { String = new() { Sval = use.Item.Output.Columns[use.Index].Name } } } };
                    }
                    else
                    {
                        holder.TypeCast = whole.TypeCast;
                    }
                }

                continue;
            }

            if (node is Node { ParamRef: { } number } reference && number.Number >= 1 && number.Number <= parameters.Columns.Length)
            {
                Write(reference, number.Number - 1);
            }
        }

        return statement;

        void Write(Node holder, int index)
        {
            var value = new Node { ParamRef = new() { Number = index + 1 } };
            if (parameters.Columns[index].Type is { } type && TypeNames.Parse(type) is { } name)
            {
                holder.TypeCast = new() { Arg = value, TypeName = name };
            }
            else
            {
                holder.ParamRef = value.ParamRef;
            }
        }
    }
}
