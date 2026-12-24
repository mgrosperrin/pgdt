using Google.Protobuf;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>Turns a parse tree into SQL, and works around what the deparser of libpg_query 18.1 gets wrong.</summary>
/// <remarks>
/// It writes some names without their quotes, which gives invalid SQL or another name. This is fixed in the library
/// after 18.1.0: when it is updated, the corpus tests fail on doubled quotes and this class goes away.
/// </remarks>
internal static class Deparser
{
    public static Result<string> Deparse(IMessage node)
    {
        // The parameter name is lost, and the statement written is another one.
        if (AllNodes(node).Any(item => item is GrantStmt { Objtype: ObjectType.ObjectParameterAcl }))
        {
            throw new ArgumentException("The deparser cannot write GRANT ON PARAMETER.", nameof(node));
        }

        return Parser.DeparseNode(AllNodes(node).Any(item => QuoteNames(item, isDryRun: true)) ? Quoted(node) : node);
    }

    private static IMessage Quoted(IMessage node)
    {
        var copy = node.Descriptor.Parser.ParseFrom(node.ToByteArray());
        foreach (var item in AllNodes(copy))
        {
            QuoteNames(item, isDryRun: false);
        }

        return copy;
    }

    /// <summary>A node and everything below it: <c>Walk</c> leaves out the node it starts from.</summary>
    private static IEnumerable<IMessage> AllNodes(IMessage node) =>
        node.Walk().Select(visit => visit.Node).Prepend((node as Node)?.Unwrap() ?? node);

    /// <summary>Quotes the names of a node that the library leaves as they are.</summary>
    /// <returns>Whether a name needs quotes.</returns>
    private static bool QuoteNames(IMessage node, bool isDryRun)
    {
        switch (node)
        {
            case FunctionParameter parameter:
                return Quote(parameter.Name, name => parameter.Name = name);
            case NamedArgExpr argument:
                return Quote(argument.Name, name => argument.Name = name);
            case WindowDef window:
                return Quote(window.Name, name => window.Name = name);
            case StatsElem column:
                return Quote(column.Name, name => column.Name = name);
            case JoinExpr { JoinUsingAlias: { } alias }:
                return Quote(alias.Aliasname, name => alias.Aliasname = name);
            case DropSubscriptionStmt subscription:
                return Quote(subscription.Subname, name => subscription.Subname = name);
            case AlterObjectDependsStmt { Extname: { } extension }:
                return Quote(extension.Sval, name => extension.Sval = name);
            case Constraint { FkDelSetCols: { Count: > 0 } columns }:
                return columns.Aggregate(
                    false, (found, column) => Quote(column.String.Sval, name => column.String.Sval = name) || found);
            default:
                return false;
        }

        bool Quote(string name, Action<string> set)
        {
            if (string.IsNullOrEmpty(name) || !PgIdentifier.NeedsQuoting(name))
            {
                return false;
            }

            if (!isDryRun)
            {
                set(PgIdentifier.Quote(name));
            }

            return true;
        }
    }
}
