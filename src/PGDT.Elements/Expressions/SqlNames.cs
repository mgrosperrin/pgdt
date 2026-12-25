using System.Collections;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using Google.Protobuf.Collections;
using PGDT.Comparison.Normalization;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Elements.Routines;
using PGDT.Elements.Tables;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PgSqlParser;

namespace PGDT.Elements.Expressions;

/// <summary>
/// Writes new names in the expressions and types of a resolved element, as PostgreSQL shows them once something is
/// renamed. A text that has none of the names stays exactly as it is.
/// </summary>
internal sealed class SqlNames(RenamedNames names, QualifiedName? table = null, bool areCallsDone = false)
{
    // Their argument is the name of a sequence, which PostgreSQL stores as a number.
    private static readonly ImmutableHashSet<string> SequenceFunctions = ["nextval", "currval", "setval"];

    // Only the types of a call tell which function it means.
    private readonly bool _hasOverloads = Overloads.Exist(names);

    private bool _isChanged;

    /// <summary>An expression.</summary>
    /// <param name="sql">The expression.</param>
    /// <param name="type">The type that a constant has without a cast, if any.</param>
    [return: NotNullIfNotNull(nameof(sql))]
    public string? InExpression(string? sql, string? type = null)
    {
        if (sql is null || !names.CanBeIn(sql) || SqlTree.ParseNode(sql) is not { } node)
        {
            return sql;
        }

        _isChanged = _hasOverloads && !areCallsDone && Overloads.Rename(node, names, Overloads.TypesOf(names, table));

        // A constant has no parent to hold it.
        if (node is A_Const constant && type is not null && TypeNames.Parse(type) is { } known)
        {
            RenameLabel(constant, known);
        }

        Visit(node);
        return _isChanged ? PostgresSqlParser.Instance.Deparse(node) : sql;
    }

    /// <summary>A whole statement, which it changes.</summary>
    public void InStatement(IMessage statement)
    {
        if (_hasOverloads && !areCallsDone)
        {
            Overloads.Rename(statement, names, Overloads.TypesOf(names, table));
        }

        Visit(statement);
    }

    /// <summary>A type, with its length or its brackets.</summary>
    [return: NotNullIfNotNull(nameof(type))]
    public string? InType(string? type)
    {
        if (type is null || !names.CanBeIn(type) || TypeNames.Parse(type) is not { } name)
        {
            return type;
        }

        _isChanged = false;
        Visit(name);
        return _isChanged ? SqlTree.NameOf(name) : type;
    }

    /// <summary>The complete name of something, such as a collation. An operator is <c>app.=</c>.</summary>
    /// <param name="scope">The set of names, or any text when only the schema can have another name.</param>
    /// <param name="name">The name.</param>
    [return: NotNullIfNotNull(nameof(name))]
    public string? InName(string scope, string? name)
    {
        if (name is null || !names.CanBeIn(name))
        {
            return name;
        }

        if (QualifiedName.TryParse(name, out var parsed))
        {
            return names.Find(scope, parsed) is var found && found.Equals(parsed) ? name : found.ToString();
        }

        return name.LastIndexOf('.') is > 0 and var dot && QualifiedName.TryParse(name[..dot], out var schema) && names.Find(scope, schema.Append("x")).Qualifier is { } renamed && !renamed.Equals(schema)
            ? renamed + name[dot..]
            : name;
    }

    private void Visit(IMessage node)
    {
        if (!DeepRecursion.HasRoom)
        {
            DeepRecursion.Run(() =>
            {
                Visit(node);
                return true;
            });
            return;
        }

        switch (node)
        {
            case TypeName type:
                Rename(TypeNames.Scope, type.Names);
                break;
            case ColumnRef column:
                Rename(column);
                return;
            case FuncCall function:
                if (SequenceFunctions.Contains(function.Funcname[^1].String.Sval) && function.Args is [{ AConst: { ValCase: A_Const.ValOneofCase.Sval } sequence }, ..])
                {
                    RenameRelation(sequence);
                }

                Rename(RangeTypeKind.ConstructorScope, function.Funcname);
                if (!_hasOverloads)
                {
                    Rename(RoutineDefinition.Scope, function.Funcname);
                }

                break;
            case A_Expr expression:
                Rename("operator", expression.Name);
                break;
            case CollateClause collate:
                Rename("collation", collate.Collname);
                break;
            case TypeCast { Arg.AArrayExpr: not null, TypeName.ArrayBounds.Count: > 0 } cast:
                foreach (var label in Labels.InArray(cast.Arg))
                {
                    RenameLabel(label.AConst, cast.TypeName, isItem: true);
                }

                break;
            case TypeCast { Arg.AConst: { ValCase: A_Const.ValOneofCase.Sval } constant } cast:
                if (cast.TypeName is { ArrayBounds.Count: 0, Names: [.., { String.Sval: "regclass" }] })
                {
                    RenameRelation(constant);
                }
                else if (cast.TypeName is { ArrayBounds.Count: 0, Names: [.., { String.Sval: "regproc" }] })
                {
                    // PostgreSQL refuses the name of several functions.
                    if (!_hasOverloads && QualifiedName.TryParse(constant.Sval.Sval, out var name) && names.Find(RoutineDefinition.Scope, name) is var renamed && !renamed.Equals(name))
                    {
                        Set(constant.Sval, renamed.ToString());
                    }
                }
                else if (cast.TypeName is { ArrayBounds.Count: 0, Names: [.., { String.Sval: "regtype" }] } && TypeNames.Parse(constant.Sval.Sval) is { } type)
                {
                    var before = SqlTree.NameOf(type);
                    Rename(TypeNames.Scope, type.Names);
                    Set(constant.Sval, SqlTree.NameOf(type) is var after && after != before ? after : constant.Sval.Sval);
                }
                else
                {
                    RenameLabel(constant, cast.TypeName);
                }

                break;
            case A_Indirection { Indirection: var fields } when names.From.Kind == AttributeKind.KindId:
                // Only the server knows the type of the value. Another attribute of this name would be read wrong: at
                // worst, a deployment writes the same expression again.
                foreach (var field in fields.Where(field => field.String?.Sval == names.From.Name.Name))
                {
                    Set(field.String, names.To.Name.Name);
                }

                break;
        }

        foreach (var field in node.Descriptor.Fields.InFieldNumberOrder())
        {
            switch (field.Accessor.GetValue(node))
            {
                case IMessage message:
                    Visit(message);
                    break;
                case IList list:
                    foreach (var item in list.OfType<IMessage>())
                    {
                        Visit(item);
                    }

                    break;
            }
        }
    }

    private void Rename(string scope, RepeatedField<Node> parts)
    {
        if (parts.Count != 2 || parts.Any(part => part.String is null))
        {
            return;
        }

        var name = new QualifiedName(parts[0].String.Sval, parts[1].String.Sval);
        var renamed = names.Find(scope, name);
        Set(parts[0].String, renamed.Parts[0]);
        Set(parts[1].String, renamed.Parts[1]);
    }

    /// <summary>A column of the table, or its whole row: <c>a</c>, <c>t.a</c> or <c>t.*</c>.</summary>
    private void Rename(ColumnRef column)
    {
        if (table is null)
        {
            return;
        }

        ImmutableArray<PgSqlParser.String> parts = [.. column.Fields.Select(field => field.String).Where(part => part is not null)];
        var hasStar = parts.Length < column.Fields.Count;
        if (hasStar ? parts.Length > 0 : parts.Length > 1)
        {
            Set(parts[hasStar ? ^1 : ^2], names.Find(TableKind.IdOf(table)).Name.Name);
        }

        if (!hasStar)
        {
            Set(parts[^1], names.Find(ColumnKind.IdOf(table, parts[^1].Sval)).Name.Name);
        }
    }

    private void RenameRelation(A_Const constant)
    {
        if (QualifiedName.TryParse(constant.Sval.Sval, out var name) && names.Find(TableKind.RelationScope, name) is var renamed && !renamed.Equals(name))
        {
            Set(constant.Sval, renamed.ToString());
        }
    }

    /// <summary>A value of an enumeration, alone or in the text of an array.</summary>
    /// <param name="constant">The text.</param>
    /// <param name="type">The type of the cast.</param>
    /// <param name="isItem">Whether the text is one item of the array that the type is about.</param>
    private void RenameLabel(A_Const constant, TypeName type, bool isItem = false)
    {
        if (names.From.Kind != EnumKind.LabelKind || constant.ValCase != A_Const.ValOneofCase.Sval || type.Names.Count != 2
            || !new QualifiedName(type.Names[0].String.Sval, type.Names[1].String.Sval).Equals(names.From.Name.Qualifier))
        {
            return;
        }

        var (from, to) = (names.From.Name.Name, names.To.Name.Name);
        var text = constant.Sval.Sval;
        if (isItem || type.ArrayBounds.Count == 0)
        {
            Set(constant.Sval, text == from ? to : text);
        }
        else if (text is ['{', .. var items, '}'] && !text.AsSpan(1).ContainsAny("{\"\\"))
        {
            Set(constant.Sval, $"{{{string.Join(',', items.Split(',').Select(item => item.Trim() == from ? $"\"{to.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)}\"" : item))}}}");
        }
    }

    private void Set(PgSqlParser.String text, string value)
    {
        _isChanged |= text.Sval != value;
        text.Sval = value;
    }
}
