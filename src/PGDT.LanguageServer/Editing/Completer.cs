using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Modeling;
using PGDT.Elements.Tables;

namespace PGDT.LanguageServer.Editing;

/// <summary>What can be written at a place.</summary>
[Flags]
internal enum Expected
{
    Nothing = 0,
    Relation = 1,
    Column = 1 << 1,
    Type = 1 << 2,
    Routine = 1 << 3,
    Role = 1 << 4,
    Schema = 1 << 5,
    Extension = 1 << 6,
    Parameter = 1 << 7,
    Language = 1 << 8,
    Collation = 1 << 9,

    /// <summary>A type of the project, and not one of PostgreSQL.</summary>
    OwnType = 1 << 10,
    Sequence = 1 << 11,
    Index = 1 << 12,
    Other = 1 << 13,

    /// <summary>What an expression is made of.</summary>
    Operand = Column | Routine,
}

/// <summary>Something to propose.</summary>
/// <param name="Name">What the user looks for.</param>
/// <param name="Text">What to write.</param>
/// <param name="Kind">The kind of the protocol, for an icon.</param>
/// <param name="Rank">0 for what is the nearest.</param>
/// <param name="Id">The element.</param>
/// <param name="IsBuiltIn">Whether PostgreSQL or an extension has it.</param>
/// <param name="Order">What comes first in a rank, before the order of the names.</param>
internal sealed record Proposal(string Name, string Text, int Kind, int Rank, ElementId? Id = null, bool IsBuiltIn = false, int Order = 0);

/// <summary>
/// Finds what the user can write at a place. The tokens before it say what is expected, and the last known Model has
/// the names: a statement that nobody finished never waits for a compilation.
/// </summary>
internal sealed class Completer
{
    private const int KeywordItem = 14;
    private const int FieldItem = 5;
    private const int VariableItem = 6;
    private const int FunctionItem = 3;
    private const int SchemaItem = 9;
    private const int StructItem = 22;
    private const int ClassItem = 7;
    private const int ConstantItem = 21;
    private const int PropertyItem = 10;

    private static readonly string[] RelationKinds = ["table", "view", "materialized-view"];
    private static readonly string[] RoutineKinds = ["function", "procedure", "aggregate"];
    private static readonly string[] TypeKinds = ["enum", "domain", "composite-type", "range-type"];

    // The words that end a value: after them comes an operator or the next clause.
    private static readonly string[] Operands = ["NULL", "TRUE", "FALSE", "END", "CURRENT_DATE", "CURRENT_TIMESTAMP", "CURRENT_USER", "CURRENT_TIME", "SESSION_USER"];

    private readonly ProjectSnapshot _project;
    private readonly string _file;
    private readonly Cursor _cursor;
    private readonly QueryScope _scope;

    /// <param name="project">The project, as it was last understood.</param>
    /// <param name="file">The file, as the project names it.</param>
    /// <param name="cursor">The place.</param>
    public Completer(ProjectSnapshot project, string file, Cursor cursor)
    {
        (_project, _file, _cursor) = (project, file, cursor);
        _scope = new(cursor, ColumnsOf);
    }

    /// <summary>The proposals, without order, for the word that the user started.</summary>
    public IEnumerable<Proposal> Find() => FindAll().Where(proposal => IsAbout(proposal.Name, _cursor.Prefix)).DistinctBy(proposal => proposal.Text);

    /// <summary>Whether the letters are in a name, in this order: clients do the same with what follows.</summary>
    internal static bool IsAbout(string name, string letters)
    {
        var next = 0;
        foreach (var letter in name)
        {
            if (next < letters.Length && char.ToUpperInvariant(letter) == char.ToUpperInvariant(letters[next]))
            {
                next++;
            }
        }

        return next == letters.Length;
    }

    private IEnumerable<Proposal> FindAll()
    {
        var qualifier = _cursor.QualifierBefore(_cursor.Index);
        var (expected, words) = Expect(_cursor.Index - (2 * qualifier.Length));
        if (!qualifier.IsEmpty)
        {
            return InQualifier(qualifier, expected);
        }

        // A number, or an operator with a dot.
        if (_cursor.IsSymbol(_cursor.Index - 1, "."))
        {
            return [];
        }

        IEnumerable<Proposal> found = [];
        if (expected.HasFlag(Expected.Column))
        {
            found = found.Concat(Columns()).Concat(Variables());
        }

        found = found.Concat(Elements(expected)).Concat(BuiltIns(expected));
        return _cursor.IsQuoted ? found : found.Concat(words.Select((word, index) => new Proposal(word, _cursor.IsLowerCase() ? word.ToLowerInvariant() : word, KeywordItem, 5, Order: index)));
    }

    /// <summary>What the words before a place call for.</summary>
    private (Expected Expected, IEnumerable<string> Words) Expect(int index)
    {
        var before = index - 1;
        var first = _cursor.First;
        if (before < first)
        {
            return (Expected.Nothing, _cursor.IsProcedural ? IsDeclaration(index) ? [] : Keywords.Procedural : _cursor.Outer is null ? Keywords.Statements : Keywords.Queries);
        }

        if (_scope.IsRelationExpected(index))
        {
            return (Expected.Relation | Expected.Schema | (_cursor.IsOneOf(before, "FROM", "JOIN") || _cursor.IsSymbol(before, ",") ? Expected.Routine : 0), _cursor.IsOneOf(before, "FROM", "JOIN") ? ["LATERAL", "ONLY"] : []);
        }

        if (_cursor.IsOneOf(before, "SETOF", "RETURNS") || _cursor.IsSymbol(before, "::") || IsType(index))
        {
            return (Expected.Type | Expected.Schema, _cursor.Is(before, "RETURNS") ? ["TABLE", "SETOF"] : []);
        }

        if (IsRole(index))
        {
            return (Expected.Role, _cursor.IsOneOf(first, "GRANT", "REVOKE", "CREATE") ? Keywords.Roles : []);
        }

        if (_cursor.Is(before, "COLLATE"))
        {
            return (Expected.Collation | Expected.Schema, []);
        }

        if (_cursor.Is(before, "LANGUAGE"))
        {
            return (Expected.Language, []);
        }

        var isCreation = _cursor.Is(first, "CREATE");
        if (before == first)
        {
            switch (_cursor.TextAt(first).ToUpperInvariant())
            {
                case "CREATE": return (Expected.Nothing, Keywords.Created);
                case "ALTER": return (Expected.Nothing, Keywords.Changed);
                case "COMMENT": return (Expected.Nothing, ["ON"]);
                case "GRANT" or "REVOKE": return (Expected.Nothing, Keywords.Privileges);
                case "SET": return (Expected.Parameter, []);
                case "CALL": return (Expected.Routine | Expected.Schema, []);
            }
        }

        if (_cursor.Is(before, "ON") && _cursor.Is(first, "COMMENT") && before == first + 1)
        {
            return (Expected.Nothing, Keywords.Commented);
        }

        if (_cursor.IsOneOf(first, "GRANT", "REVOKE"))
        {
            return _cursor.Is(before, "ON") ? (Expected.Relation | Expected.Schema, Keywords.Granted)
                : NamedKind(before) is not Expected.Nothing and var granted ? (granted | Expected.Schema, [])
                : _cursor.IsSymbol(before, ",") ? Enumerable.Range(first, before - first).Any(word => _cursor.Is(word, "ON")) ? (Expected.Relation | Expected.Schema, []) : (Expected.Nothing, Keywords.Privileges)
                : _cursor.IsSymbol(before, "(") ? (Expected.Column, [])
                : (Expected.Nothing, ["ON", "TO", "FROM", "WITH GRANT OPTION", "GRANTED BY"]);
        }

        if (_cursor.IsOneOf(before, "FUNCTION", "PROCEDURE") && _cursor.Is(before - 1, "EXECUTE"))
        {
            return (Expected.Routine | Expected.Schema, []);
        }

        if (_cursor.Is(before, "SCHEMA") && !isCreation)
        {
            return (Expected.Schema, []);
        }

        // CREATE EXTENSION names what exists somewhere else, and CREATE TABLE something new.
        if (NamedKind(before) is not Expected.Nothing and var named && (!isCreation || named == Expected.Extension) && _scope.Depth == 0)
        {
            return (named | (named is Expected.Extension or Expected.Schema ? 0 : Expected.Schema), []);
        }

        if (isCreation && before <= first + 2 && (NamedKind(before) != Expected.Nothing || _cursor.IsOneOf(before, "SCHEMA", "TRIGGER", "POLICY", "STATISTICS")))
        {
            return (Expected.Nothing, []);
        }

        if (isCreation && before <= first + 2 && _cursor.IsOneOf(before, "UNIQUE", "UNLOGGED", "MATERIALIZED", "CONSTRAINT", "EVENT", "TEMPORARY"))
        {
            return (Expected.Nothing, ["INDEX", "TABLE", "VIEW", "TRIGGER"]);
        }

        if (_cursor.Is(before, "SCHEMA") || (isCreation && _cursor.Is(before, "IN") && _cursor.Is(first + 1, "EXTENSION")))
        {
            return (Expected.Schema, []);
        }

        if (_cursor.Is(before, "SET") && !Enumerable.Range(first, before - first).Any(word => _cursor.Is(word, "UPDATE") && !_cursor.Is(word - 1, "ON")))
        {
            return (_cursor.IsOneOf(first + 1, "FUNCTION", "PROCEDURE", "ROUTINE") || Enumerable.Range(first, before - first).Any(word => _cursor.Is(word, "RETURNS")) ? Expected.Parameter : 0, ["SCHEMA", "NOT NULL", "DEFAULT"]);
        }

        if (_scope.IsTableDefinition && _scope.Depth == 1 && ListOf(_scope.Opening) is Expected.Nothing)
        {
            return ExpectInTable(index);
        }

        if (IsArguments() && _scope.Depth == 1)
        {
            return IsItemStart(index) ? (Expected.Type | Expected.Schema, Keywords.ArgumentModes) : (Expected.Routine, ["DEFAULT"]);
        }

        // The user names something: an alias, a column of a view.
        if (_cursor.Is(before, "AS"))
        {
            return (Expected.Nothing, ["SELECT", "WITH", "ENUM", "RANGE"]);
        }

        if (IsOperandExpected(before))
        {
            return (Expected.Operand | Expected.Schema, Keywords.BeforeOperand);
        }

        return (Expected.Nothing, isCreation && _scope.Depth == 0 && Clauses(first) is { } clauses ? clauses.Concat(Keywords.AfterOperand) : Keywords.AfterOperand);
    }

    private string[]? Clauses(int first)
    {
        for (var index = first + 1; index <= first + 3; index++)
        {
            switch (index < _cursor.Count ? _cursor.TextAt(index).ToUpperInvariant() : "")
            {
                case "FUNCTION" or "PROCEDURE": return Keywords.RoutineClauses;
                case "TRIGGER": return Keywords.TriggerClauses;
                case "POLICY": return Keywords.PolicyClauses;
            }
        }

        return null;
    }

    private (Expected Expected, IEnumerable<string> Words) ExpectInTable(int index)
    {
        if (IsItemStart(index))
        {
            // The name of a new column is for the user to find.
            return (Expected.Nothing, Keywords.TableItems);
        }

        return IsOperandExpected(index - 1) ? (Expected.Operand | Expected.Schema, Keywords.BeforeOperand) : (Expected.Nothing, Keywords.AfterType);
    }

    /// <summary>Whether a word is the first one of an item between commas.</summary>
    private bool IsItemStart(int index) => (index - 1 == _scope.Opening || _cursor.IsSymbol(index - 1, ",")) && _scope.IsHere(index - 1) | index - 1 == _scope.Opening;

    /// <summary>Whether the parentheses have the arguments of a routine that the statement creates.</summary>
    private bool IsArguments()
    {
        var opening = _scope.Opening;
        var name = opening - 1;
        while (_cursor.IsSymbol(name - 1, "."))
        {
            name -= 2;
        }

        return _cursor.IsOneOf(name - 1, "FUNCTION", "PROCEDURE", "AGGREGATE") && !_cursor.Is(name - 2, "EXECUTE") || _cursor.Is(opening - 1, "TABLE") && _cursor.Is(opening - 2, "RETURNS");
    }

    private bool IsType(int index)
    {
        var before = index - 1;
        if (_cursor.Is(before, "AS") && _cursor.Is(_cursor.First, "CREATE") && _cursor.Is(_cursor.First + 1, "DOMAIN") && _scope.Depth == 0)
        {
            return true;
        }

        if (_cursor.Is(before, "AS") && _scope.Opening > 0 && _cursor.Is(_scope.Opening - 1, "CAST"))
        {
            return true;
        }

        if (_cursor.Is(before, "TYPE") && _cursor.Is(_cursor.First, "ALTER") && before > _cursor.First + 1)
        {
            return true;
        }

        if (_cursor.IsProcedural && IsDeclaration(index))
        {
            return before == _cursor.First || (before == _cursor.First + 1 && _cursor.Is(before, "CONSTANT"));
        }

        // The second word of an item: a column, or an argument after its mode.
        if (_scope.Depth != 1 || _cursor.NameAt(before) is null)
        {
            return false;
        }

        if (IsArguments())
        {
            var start = _cursor.IsOneOf(before - 1, "IN", "OUT", "INOUT", "VARIADIC") ? before - 1 : before;
            return IsItemStart(start) || (_cursor.IsOneOf(before, "IN", "OUT", "INOUT", "VARIADIC") && IsItemStart(before));
        }

        return _scope.IsTableDefinition && ListOf(_scope.Opening) is Expected.Nothing && IsItemStart(before) && !_cursor.IsOneOf(before, "CONSTRAINT", "PRIMARY", "UNIQUE", "CHECK", "FOREIGN", "EXCLUDE", "LIKE");
    }

    /// <summary>Whether a place is where PL/pgSQL declares variables.</summary>
    private bool IsDeclaration(int index)
    {
        for (var before = index - 1; before >= 0; before--)
        {
            if (_cursor.IsOneOf(before, "DECLARE", "BEGIN"))
            {
                return _cursor.Is(before, "DECLARE");
            }
        }

        return false;
    }

    private bool IsRole(int index)
    {
        var before = index - 1;
        while (_cursor.IsSymbol(before, ",") && _cursor.NameAt(before - 1) is not null)
        {
            before -= 2;
        }

        return _cursor.Is(before, "TO") ? _cursor.Is(before - 1, "OWNER") || _cursor.IsOneOf(_cursor.First, "GRANT") || Enumerable.Range(_cursor.First, 4).Any(word => _cursor.IsOneOf(word, "POLICY", "DEFAULT"))
            : _cursor.Is(before, "FROM") ? _cursor.Is(_cursor.First, "REVOKE") || (_cursor.Is(_cursor.First, "ALTER") && _cursor.Is(_cursor.First + 1, "DEFAULT"))
            : _cursor.Is(before, "BY") ? _cursor.Is(before - 1, "GRANTED")
            : _cursor.Is(before, "AUTHORIZATION") || (_cursor.IsOneOf(before, "ROLE", "USER") && _cursor.Is(before - 1, "FOR"));
    }

    /// <summary>What comes after the word for a kind of object.</summary>
    private Expected NamedKind(int index) => index >= 0 && index < _cursor.Count ? _cursor.TextAt(index).ToUpperInvariant() switch
    {
        "TABLE" or "VIEW" or "COLUMN" => Expected.Relation,
        "FUNCTION" or "PROCEDURE" or "AGGREGATE" or "ROUTINE" => Expected.Routine,
        "TYPE" or "DOMAIN" => Expected.OwnType,
        "SEQUENCE" => Expected.Sequence,
        "INDEX" => Expected.Index,
        "EXTENSION" => Expected.Extension,
        "SCHEMA" => Expected.Schema,
        "STATISTICS" => Expected.Other,
        _ => Expected.Nothing,
    } : Expected.Nothing;

    /// <summary>What a list between parentheses is made of, when the words before it say it.</summary>
    private Expected ListOf(int opening) => _cursor.IsOneOf(opening - 1, "KEY", "UNIQUE", "INCLUDE", "CHECK") || (_scope.EndingAt(opening) is { } relation && _cursor.IsOneOf(relation.Start - 1, "REFERENCES", "INTO")) ? Expected.Column : Expected.Nothing;

    /// <summary>Whether a value comes after a word.</summary>
    private bool IsOperandExpected(int before) => _cursor.KindAt(before) switch
    {
        Parsing.SqlTokenKind.Operator => !_cursor.IsSymbol(before, "*") || !_cursor.IsOneOf(before - 1, "SELECT", "DISTINCT") && !_cursor.IsSymbol(before - 1, ".") && !_cursor.IsSymbol(before - 1, ",") && !_cursor.IsSymbol(before - 1, "("),
        Parsing.SqlTokenKind.Punctuation => !_cursor.IsSymbol(before, ")") && !_cursor.IsSymbol(before, "]") && !_cursor.IsSymbol(before, "."),
        Parsing.SqlTokenKind.Keyword => _cursor.NameAt(before) is null
            ? !Array.Exists(Operands, word => _cursor.Is(before, word)) && !_cursor.IsOneOf(before, "FROM", "AS", "WITH", "FOR", "TO", "GROUP", "ORDER", "UNION", "INTERSECT", "EXCEPT", "CREATE", "TABLE", "CONSTRAINT", "PRIMARY", "FOREIGN", "REFERENCES", "INTO", "LATERAL", "ONLY", "ASC", "DESC", "UNIQUE")
            : _cursor.IsOneOf(before, "SET", "BY", "RETURN", "PERFORM", "IF", "ELSIF", "WHILE", "OF", "BETWEEN", "ESCAPE", "VALUES", "COALESCE", "NULLIF", "GREATEST", "LEAST"),
        _ => _cursor.IsProcedural && _cursor.IsOneOf(before, "PERFORM", "ELSIF", "RETURN"),
    };

    private IEnumerable<Proposal> InQualifier(ImmutableArray<string> qualifier, Expected expected)
    {
        // The alias of a table wins over everything.
        if (qualifier is [var alias])
        {
            if (_scope.Visible.FirstOrDefault(relation => relation.Alias == alias) is { } relation)
            {
                return _scope.ColumnsOf(relation).Select(ToProposal);
            }

            if (alias is "new" or "old" && RowsOfTrigger() is { } columns)
            {
                return columns.Select(ToProposal);
            }
        }

        var found = ColumnsOf(qualifier)?.Select(ToProposal) ?? [];
        if (qualifier is [var schema] && !(expected == Expected.Column && _cursor.IsOneOf(_cursor.First, "GRANT", "REVOKE")))
        {
            // In an expression, a schema can also start the name of a table.
            expected = expected is Expected.Nothing ? Expected.Relation | Expected.Routine | Expected.OwnType | Expected.Sequence : expected.HasFlag(Expected.Column) ? expected | Expected.Relation : expected;
            found = found.Concat(Elements(expected & ~Expected.Schema, schema)).Concat(BuiltIns(expected & ~Expected.Schema, schema));
        }

        return found;
    }

    private IEnumerable<Proposal> Columns()
    {
        var own = _scope.OwnColumns();
        var opening = _scope.Opening;

        // INSERT INTO t (, REFERENCES t (: only the columns of t.
        if (opening > 0 && _scope.EndingAt(opening) is { } target && _cursor.IsOneOf(target.Start - 1, "INTO", "REFERENCES"))
        {
            return _scope.ColumnsOf(target).Concat(own.Where(_ => _cursor.Is(target.Start - 1, "REFERENCES") && IsOwnName(target.Name))).Select(ToProposal);
        }

        if (_cursor.IsOneOf(_cursor.First, "GRANT", "REVOKE"))
        {
            var on = Enumerable.Range(_cursor.First, _cursor.End - _cursor.First).FirstOrDefault(index => _cursor.Is(index, "ON"), -1);
            return on < 0 ? [] : (ColumnsOf(_cursor.NameFrom(_cursor.Is(on + 1, "TABLE") ? on + 2 : on + 1).Parts) ?? []).Select(ToProposal);
        }

        var visible = _scope.Visible.Where(relation => !_cursor.IsOneOf(relation.Start - 1, "REFERENCES", "LIKE")).ToArray();
        return own.Concat(visible.SelectMany(relation => _scope.ColumnsOf(relation))).Select(ToProposal)

            // A.b, when the user starts with the alias.
            .Concat(visible.Select(relation => relation.Alias).OfType<string>().Distinct(StringComparer.Ordinal).Select(alias => new Proposal(alias, Write(alias), StructItem, 0)));
    }

    private bool IsOwnName(ImmutableArray<string> name) => Enumerable.Range(_cursor.First, 4).Any(index => _cursor.Is(index, "TABLE") && _cursor.NameFrom(index + 1).Parts.SequenceEqual(name));

    /// <summary>The arguments of the routine and what it declares.</summary>
    private IEnumerable<Proposal> Variables()
    {
        if (_cursor.Outer is not { } outer)
        {
            return [];
        }

        var names = new List<string>();
        var (depth, isStart) = (0, false);
        for (var index = outer.First; index < outer.Index; index++)
        {
            if (outer.IsSymbol(index, "("))
            {
                (depth, isStart) = (depth + 1, true);
                continue;
            }

            if (depth == 1 && isStart)
            {
                index = outer.IsOneOf(index, "IN", "OUT", "INOUT", "VARIADIC") ? index + 1 : index;

                // A single word is a type.
                if (outer.NameAt(index) is { } name && !outer.IsSymbol(index + 1, ",") && !outer.IsSymbol(index + 1, ")") && !outer.IsSymbol(index + 1, ".") && !outer.IsSymbol(index + 1, "("))
                {
                    names.Add(name);
                }
            }

            depth = outer.IsSymbol(index, ")") ? depth - 1 : depth;
            isStart = outer.IsSymbol(index, ",");
        }

        var isDeclaration = false;
        for (var index = 0; index < _cursor.Index; index++)
        {
            if ((isDeclaration && _cursor.IsSymbol(index - 1, ";")) || _cursor.Is(index - 1, "DECLARE"))
            {
                if (_cursor.NameAt(index) is { } name && !_cursor.Is(index, "BEGIN"))
                {
                    names.Add(name);
                }
            }

            isDeclaration = _cursor.Is(index, "DECLARE") || (isDeclaration && !_cursor.Is(index, "BEGIN"));
        }

        if (_cursor.IsProcedural && Enumerable.Range(outer.First, outer.End - outer.First).Any(index => outer.Is(index, "RETURNS") && outer.Is(index + 1, "TRIGGER")))
        {
            names.AddRange(["new", "old", "tg_op", "tg_table_name", "tg_name"]);
        }

        return names.Select(name => new Proposal(name, Write(name), VariableItem, 0));
    }

    /// <summary>The columns of the tables whose triggers call the function of this body.</summary>
    private ImmutableArray<ScopeColumn>? RowsOfTrigger()
    {
        if (_cursor.Outer is not { } outer || !Enumerable.Range(outer.First, 5).Any(index => outer.Is(index, "FUNCTION")))
        {
            return null;
        }

        var word = Enumerable.Range(outer.First, 5).First(index => outer.Is(index, "FUNCTION"));
        var tables = _project.Named(outer.NameFrom(word + 1).Parts).Where(id => id.Kind == "function").SelectMany(id => _project.Model.Dependencies.DependentsOf(id))
            .Select(dependency => dependency.Dependent).Where(id => id.Kind == "trigger").Select(id => id.Name.Qualifier).OfType<QualifiedName>().Distinct();
        return [.. tables.SelectMany(table => ColumnsOf(table.Parts) ?? []).DistinctBy(column => column.Name)];
    }

    private ImmutableArray<ScopeColumn>? ColumnsOf(ImmutableArray<string> name)
    {
        if (name.IsEmpty)
        {
            return null;
        }

        if (_project.Named(name).Where(id => Array.IndexOf(RelationKinds, id.Kind) >= 0 || id.Kind == "composite-type").Select(_project.Model.Find).FirstOrDefault(element => element is not null) is { } element)
        {
            return [.. element.Children.Where(child => child.Id.Kind is ColumnKind.KindId or "attribute").OrderBy(child => child.Origin?.Span.Start ?? 0).Select(child => new ScopeColumn(child.Id.Name.Name, child.Id))];
        }

        var qualified = name is [var only] ? new QualifiedName(CatalogPack.SystemSchema, only) : new(name);
        return _project.Result.Catalog.FindRelations(qualified).Items is [var relation, ..] ? [.. relation.Columns.Select(column => new ScopeColumn(column.Name))] : null;
    }

    private IEnumerable<Proposal> Elements(Expected expected, string? schema = null)
    {
        if (expected.HasFlag(Expected.Relation) && schema is null)
        {
            foreach (var name in _scope.WithQueries)
            {
                yield return new(name, Write(name), StructItem, 0);
            }
        }

        var model = _project.Model;
        if (expected.HasFlag(Expected.Schema))
        {
            foreach (var element in model.OfKind("schema"))
            {
                yield return new(element.Id.Name.Name, Write(element.Id.Name.Name), SchemaItem, 3, element.Id);
            }
        }

        var kinds = KindsOf(expected);
        foreach (var element in model.Elements.Where(element => kinds.Contains(element.Id.Kind) && element.Id.Name.Parts.Length == 2 && (schema is null || element.Id.Name.Parts[0] == schema)))
        {
            if (IsAbout(element.Id.Name.Name, _cursor.Prefix))
            {
                var (container, name) = (element.Id.Name.Parts[0], element.Id.Name.Name);
                yield return new(name, schema is not null || _project.Manifest.Options.SearchPath.Contains(container) ? Write(name) : $"{SqlIdentifier.ToDisplay(container)}.{Write(name)}",
                    RoutineKinds.Contains(element.Id.Kind) ? FunctionItem : TypeKinds.Contains(element.Id.Kind) ? ClassItem : StructItem,
                    element.Provider is not null ? 3 : element.Origin?.Path == _file ? 1 : 2, element.Id,

                    // Rows come from tables first, and from functions sometimes.
                    Order: expected.HasFlag(Expected.Relation) && RoutineKinds.Contains(element.Id.Kind) ? 1 : 0);
            }
        }

        if (schema is null && expected.HasFlag(Expected.Role))
        {
            foreach (var role in _project.Manifest.Options.Roles)
            {
                yield return new(role, Write(role), ConstantItem, 1);
            }
        }

        if (schema is null && expected.HasFlag(Expected.Extension))
        {
            foreach (var extension in _project.Loaded.References.Where(reference => reference.Kind == Package.PackageReferenceKind.Extension).Select(reference => reference.Name))
            {
                yield return new(extension, Write(extension), ConstantItem, 1);
            }

            foreach (var extension in CatalogPacks.Extensions(_project.Manifest.Options.PostgresVersion))
            {
                yield return new(extension, Write(extension), ConstantItem, 4);
            }
        }
    }

    private static HashSet<string> KindsOf(Expected expected)
    {
        var kinds = new HashSet<string>(StringComparer.Ordinal);
        void Add(Expected flag, params ReadOnlySpan<string> names)
        {
            if ((expected & flag) != 0)
            {
                kinds.UnionWith(names.ToArray());
            }
        }

        Add(Expected.Relation, RelationKinds);
        Add(Expected.Routine, RoutineKinds);
        Add(Expected.Type | Expected.OwnType, TypeKinds);
        Add(Expected.Type, RelationKinds);
        Add(Expected.Sequence, "sequence");
        Add(Expected.Index, "index");
        Add(Expected.Collation, "collation");
        Add(Expected.Other, "statistics");
        return kinds;
    }

    private IEnumerable<Proposal> BuiltIns(Expected expected, string? schema = null)
    {
        foreach (var pack in _project.Result.Catalog.Packs)
        {
            IEnumerable<(QualifiedName Name, int Kind)> names = [];
            if (expected.HasFlag(Expected.Type))
            {
                // Arrays and the types of PostgreSQL itself are never what a user looks for.
                names = names.Concat(pack.Types.Where(type => type.Name.Name[0] != '_' && !type.Name.Name.StartsWith("pg_", StringComparison.Ordinal)).Select(type => (type.Name, ClassItem)));
            }

            if (expected.HasFlag(Expected.Routine))
            {
                names = names.Concat(pack.Routines.Where(IsForUsers).Select(routine => (routine.Name, FunctionItem)));
            }

            if (expected.HasFlag(Expected.Relation) && (schema is not null || _cursor.Prefix.StartsWith("pg_", StringComparison.OrdinalIgnoreCase)))
            {
                names = names.Concat(pack.Relations.Select(relation => (relation.Name, StructItem)));
            }

            foreach (var (name, kind) in names.Where(item => schema is null || item.Name.Parts[0] == schema))
            {
                var isStandard = name.Parts[0] == CatalogPack.SystemSchema;

                // The type int8 is called bigint.
                if (!IsAbout(name.Name, _cursor.Prefix) && !(kind == ClassItem && isStandard && IsAbout(SqlTypeNames.ToDisplay(name), _cursor.Prefix)))
                {
                    continue;
                }

                var text = kind == ClassItem && isStandard ? SqlTypeNames.ToDisplay(name) : schema is not null || isStandard || _project.Manifest.Options.SearchPath.Contains(name.Parts[0]) ? Write(name.Name) : $"{SqlIdentifier.ToDisplay(name.Parts[0])}.{Write(name.Name)}";
                yield return new(kind == ClassItem && isStandard && schema is null ? text : name.Name, schema is null ? text : Write(name.Name), kind, 4, IsBuiltIn: true);
            }

            foreach (var (flag, catalogue) in new[] { (Expected.Parameter, CatalogNameKind.Parameter), (Expected.Language, CatalogNameKind.Language), (Expected.Collation, CatalogNameKind.Collation) })
            {
                if (expected.HasFlag(flag) && schema is null)
                {
                    foreach (var name in pack.NamesOf(catalogue))
                    {
                        yield return new(name.Name, flag == Expected.Parameter ? name.Name : Write(name.Name), flag == Expected.Parameter ? PropertyItem : ConstantItem, 4);
                    }
                }
            }
        }
    }

    // The functions that types and indexes call have arguments that no expression can have.
    private static bool IsForUsers(CatalogRoutine routine) => routine.Name.Name[0] != '_' && routine.Returns?.Name is not ("internal" or "cstring")
        && !routine.Arguments.Any(argument => argument.Type.Name is "internal" or "cstring");

    private Proposal ToProposal(ScopeColumn column) => new(column.Name, Write(column.Name), FieldItem, 0, column.Id);

    private string Write(string name) => _cursor.IsQuoted ? $"\"{name.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : SqlIdentifier.ToDisplay(name);
}
