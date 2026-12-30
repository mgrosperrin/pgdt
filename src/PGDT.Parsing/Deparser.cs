using System.Collections;
using System.Globalization;
using Google.Protobuf;
using PgSqlParser;

namespace PGDT.Parsing;

/// <summary>Turns a parse tree into SQL, and works around what the deparser of libpg_query 18.1 gets wrong.</summary>
/// <remarks>
/// It writes some names without their quotes, which gives invalid SQL or another name. <see cref="QuoteNames"/> has all
/// the places of <c>postgres_deparse.c</c> where this happens. Versions after 18.1.0 fix some of them: the corpus tests
/// then fail on doubled quotes.
/// </remarks>
internal static class Deparser
{
    /// <exception cref="ArgumentException">The library cannot write it, or would write something else.</exception>
    public static string Deparse(IMessage node) => NativeThreads.Run(() => DeparseHere(node));

    private static string DeparseHere(IMessage node)
    {
        // The parameter name is lost, and the statement written is another one.
        if (AllNodes(node).Any(item => item is GrantStmt { Objtype: ObjectType.ObjectParameterAcl }))
        {
            throw new ArgumentException("The deparser cannot write GRANT ON PARAMETER.", nameof(node));
        }

        // The library does not see that the last character joins the closing $$.
        if (AllNodes(node).OfType<CreateFunctionStmt>().SelectMany(routine => routine.Options)
            .Any(option => option.DefElem is { Defname: "as", Arg.List: { } body } && body.Items.Any(item => item.String?.Sval.EndsWith('$') == true)))
        {
            throw new ArgumentException("The deparser cannot write a routine whose body ends with a dollar sign.", nameof(node));
        }

        if (!AllNodes(node).Any(item => QuoteNames(item, isDryRun: true) || IsPlainCharacter(item) || IsWrittenHere(item)))
        {
            return Call(node);
        }

        if (node is XmlExpr xml && IsWrittenHere(xml))
        {
            return Write(xml);
        }

        // The default limit is less than what the parser accepts.
        var copy = node.Descriptor.Parser.ParseFrom([]);
        copy.MergeFrom(CodedInputStream.CreateWithLimits(new MemoryStream(node.ToByteArray()), int.MaxValue, recursionLimit: 100_000));
        var written = Replace(copy);
        foreach (var item in AllNodes(copy))
        {
            QuoteNames(item, isDryRun: false);
            if (IsPlainCharacter(item))
            {
                ((TypeName)item).Names.RemoveAt(0);
            }
        }

        return written.Aggregate(Call(copy), (text, item) => text.Replace(item.Name, item.Sql, StringComparison.Ordinal));
    }

    private static string Call(IMessage node) => Parser.DeparseNode(node).TryGetValue(out var sql, out var error) ? sql
        // The library cannot read a tree that is too deep: on Windows, it can give some that it does not take back.
        : error.Message is { } message && (PostgresSqlParser.IsTooComplex(message) || message.StartsWith("could not parse protobuf", StringComparison.Ordinal))
            ? throw new TooComplexStatementException($"{node.Descriptor.Name} is too deep to be written as SQL: {error.Message}")
            : throw new ArgumentException($"{node.Descriptor.Name} cannot be written as SQL: {error.Message}", nameof(node));

    /// <summary><c>bpchar</c> has any length, and the library writes <c>char</c>, which has one character.</summary>
    private static bool IsPlainCharacter(IMessage node) => node is TypeName { Typmods.Count: 0, Names: [{ String.Sval: "pg_catalog" }, { String.Sval: "bpchar" }] };

    /// <summary>
    /// The library loses <c>PRESERVE WHITESPACE</c>, and only accepts a constant as the version of a document, even though
    /// PostgreSQL itself writes <c>'1.0'::text</c>.
    /// </summary>
    private static bool IsWrittenHere(IMessage node) => node is XmlExpr { Op: XmlExprOp.IsXmlparse, Args: [_, { AConst.Boolval.Boolval: true }] }
        or XmlExpr { Op: XmlExprOp.IsXmlroot, Args: [_, { NodeCase: not Node.NodeOneofCase.AConst }, _] };

    /// <summary>Puts the name of a column where something is written here, since that can be inside anything.</summary>
    /// <returns>The names, and what must be there.</returns>
    private static List<(string Name, string Sql)> Replace(IMessage root)
    {
        var written = new List<(string Name, string Sql)>();
        var next = new Stack<IMessage>([root]);
        while (next.TryPop(out var node))
        {
            if (node is Node { XmlExpr: { } xml } place && IsWrittenHere(xml))
            {
                var name = string.Create(CultureInfo.InvariantCulture, $"pgdt__written_{written.Count}_");
                written.Add((name, Write(xml)));
                place.ColumnRef = new() { Fields = { new Node { String = new() { Sval = name } } } };
                continue;
            }

            foreach (var value in node.Descriptor.Fields.InFieldNumberOrder().Select(field => field.Accessor.GetValue(node)))
            {
                foreach (var child in value is IMessage single ? [single] : value is IList list ? list.OfType<IMessage>() : [])
                {
                    next.Push(child);
                }
            }
        }

        return written;
    }

    private static string Write(XmlExpr xml)
    {
        var argument = DeparseHere(xml.Args[0]);
        if (xml.Op == XmlExprOp.IsXmlparse)
        {
            return $"xmlparse({(xml.Xmloption == XmlOptionType.XmloptionDocument ? "document" : "content")} {argument} PRESERVE WHITESPACE)";
        }

        var standalone = xml.Args[2].AConst.Ival?.Ival switch
        {
            1 => ", standalone no",
            2 => ", standalone no value",
            3 => "",
            _ => ", standalone yes",
        };
        return $"xmlroot({argument}, version {DeparseHere(xml.Args[1])}{standalone})";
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
            case StatsElem element:
                return Quote(element.Name, name => element.Name = name);
            case JoinExpr { JoinUsingAlias: { } alias }:
                return Quote(alias.Aliasname, name => alias.Aliasname = name);
            case DropSubscriptionStmt subscription:
                return Quote(subscription.Subname, name => subscription.Subname = name);
            case DropTableSpaceStmt tablespace:
                return Quote(tablespace.Tablespacename, name => tablespace.Tablespacename = name);
            case AlterTableMoveAllStmt move:
                return Quote(move.OrigTablespacename, name => move.OrigTablespacename = name)
                    | Quote(move.NewTablespacename, name => move.NewTablespacename = name);
            case ImportForeignSchemaStmt import:
                return Quote(import.RemoteSchema, name => import.RemoteSchema = name);
            case ColumnDef column:
                return Quote(column.StorageName, name => column.StorageName = name)
                    | Quote(column.Compression, name => column.Compression = name);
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
