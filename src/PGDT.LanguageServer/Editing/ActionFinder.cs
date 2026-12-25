using System.Collections.Concurrent;
using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.LanguageServer.Editing;

/// <summary>Something that the server can write for the user.</summary>
/// <param name="Title">What it does.</param>
/// <param name="Changes">The changes of files, by complete path. Offsets are those of the text that the server knows.</param>
/// <param name="NewFiles">The files to create, by complete path.</param>
/// <param name="Diagnostic">What it repairs, or nothing when the script is right already.</param>
/// <param name="IsPreferred">Whether it is the one that a user most likely wants.</param>
/// <param name="Disabled">Why it cannot be done.</param>
internal sealed record ScriptAction(
    Message Title, ImmutableArray<(string Path, TextSpan Span, string Text)> Changes, ImmutableArray<(string Path, string Text)> NewFiles, Diagnostic? Diagnostic = null, bool IsPreferred = false, Message? Disabled = null);

/// <summary>Finds what the server can write at a place. It only describes the changes: the editor makes them.</summary>
/// <param name="project">The project.</param>
/// <param name="file">The file, as the project names it.</param>
/// <param name="projectText">The text of the project file now.</param>
internal sealed class ActionFinder(ProjectSnapshot project, string file, string projectText)
{
    private const string UnknownSchema = "PGDT2005";
    private const string UnknownType = "PGDT2010";
    private const string UnknownRoutine = "PGDT2011";
    private const string UnknownRelation = "PGDT2014";
    private const string UnknownRole = "PGDT2072";
    private const string UnknownExtension = "PGDT3001";

    private static readonly string[] Relations = ["table", "view", "materialized-view", "sequence"];
    private static readonly string[] Types = ["enum", "domain", "composite-type", "range-type"];
    private static readonly string[] Routines = ["function", "procedure", "aggregate"];

    // Reading all the packs takes a moment, and they never change.
    private static readonly ConcurrentDictionary<int, Lazy<ILookup<(bool IsType, string Name), string>>> Extensions = new();

    private readonly FileSymbols _symbols = project.SymbolsOf(file);

    /// <summary>Finds what repairs or improves a part of the file.</summary>
    public IEnumerable<ScriptAction> Find(TextSpan range)
    {
        var repairs = project.Diagnostics.Where(diagnostic => diagnostic.Location?.Path == file).DistinctBy(diagnostic => (diagnostic.Code, diagnostic.Location, NameIn(diagnostic))).SelectMany(diagnostic => Repair(diagnostic, range));
        return repairs.Concat(RemoveSchema(range)).Concat(UseIdentity(range));
    }

    private static bool Touches(TextSpan left, TextSpan right) => left.Start <= right.End && right.Start <= left.End;

    /// <summary>What a Diagnostic is about.</summary>
    private static string NameIn(Diagnostic diagnostic) => diagnostic.Message.Arguments.Select(item => item.Value.ToString()).FirstOrDefault() ?? "";

    private IEnumerable<ScriptAction> Repair(Diagnostic diagnostic, TextSpan range)
    {
        var isHere = Touches(diagnostic.Location!.Span, range);
        var argument = NameIn(diagnostic);
        switch (diagnostic.Code)
        {
            case UnknownRole when isHere:
                return AddItem("RoleReference", argument, diagnostic, LanguageServerMessages.ActionRole(argument)) is { } role ? [role] : [];
            case UnknownExtension when isHere && PartsOf(argument) is [var extension]:
                return CatalogPacks.Extensions(project.Manifest.Options.PostgresVersion).Contains(extension)
                    ? AddItem("ExtensionReference", extension, diagnostic, LanguageServerMessages.ActionExtensionReference(extension)) is { } reference ? [reference] : []
                    : [new(LanguageServerMessages.ActionExtensionReference(extension), [], [], diagnostic, Disabled: LanguageServerMessages.ActionNoPack(extension, $"pgdt catalog extract --extension {extension}"))];
            case UnknownSchema when isHere && PartsOf(argument) is [var schema]:
                return [new(LanguageServerMessages.ActionCreate(argument), [], [NewFile("schema", new(schema), $"CREATE SCHEMA {argument};\n")], diagnostic, true)];
            case UnknownRelation or UnknownType or UnknownRoutine when PartsOf(argument) is { Length: 1 or 2 } name && PlacesOf(diagnostic, name) is var places && (isHere || places.Any(place => Touches(place.Span, range))):
                return RepairName(diagnostic, name, places);
            default:
                return [];
        }
    }

    /// <summary>The parts of a name that a Diagnostic has as in a script.</summary>
    private static ImmutableArray<string> PartsOf(string name)
    {
        var tokens = Parsing.PostgresSqlParser.Instance.Scan(SourceText.From(name));
        return ReadName(tokens, 0) is var (parts, next) && next == tokens.Count ? parts : [];
    }

    /// <summary>The name that starts at a token, and the token after it.</summary>
    private static (ImmutableArray<string> Name, int Next)? ReadName(Parsing.TokenList tokens, int index)
    {
        var parts = ImmutableArray.CreateBuilder<string>();
        while (FileSymbols.NameAt(tokens, index) is { } part)
        {
            parts.Add(part);
            index++;
            if (!tokens.IsSymbol(index, "."))
            {
                return (parts.ToImmutable(), index);
            }

            index++;
        }

        return null;
    }

    /// <summary>
    /// The places that write a name: a Diagnostic is about what the statement defines, not about the exact word. A body
    /// between quotes gives none.
    /// </summary>
    private (TextSpan Span, int Next)[] PlacesOf(Diagnostic diagnostic, ImmutableArray<string> name)
    {
        var tokens = _symbols.Tokens;
        var statement = _symbols.Statements.FirstOrDefault(statement => statement.Contains(diagnostic.Location!.Span.Start));
        var places = new List<(TextSpan Span, int Next, bool IsSure)>();
        for (var index = tokens.IndexAt(statement.Start); index < tokens.Count && tokens[index].Span.Start < statement.End; index++)
        {
            if (!tokens.IsSymbol(index - 1, ".") && ReadName(tokens, index) is var (found, next) && found.SequenceEqual(name))
            {
                // A column can have the same name as its table.
                var isSure = diagnostic.Code switch
                {
                    UnknownRelation => Cursor.Find(_symbols.Text, tokens[index].Span.Start + 1) is { } cursor && new QueryScope(cursor, _ => null).IsRelationExpected(cursor.Index),
                    UnknownRoutine => tokens.IsSymbol(next, "("),
                    _ => tokens.IsSymbol(index - 1, "::") || tokens.IsWord(index - 1, "AS") || (FileSymbols.NameAt(tokens, index - 1) is not null && !tokens.IsSymbol(next, "(")),
                };
                places.Add((TextSpan.FromBounds(tokens[index].Span.Start, tokens[next - 1].Span.End), next, isSure));
            }
        }

        return [.. places.Where(place => place.IsSure || (diagnostic.Code != UnknownRelation && !places.Exists(other => other.IsSure))).Select(place => (place.Span, place.Next))];
    }

    private IEnumerable<ScriptAction> RepairName(Diagnostic diagnostic, ImmutableArray<string> name, (TextSpan Span, int Next)[] places)
    {
        var tokens = _symbols.Tokens;
        var kinds = diagnostic.Code == UnknownRelation ? Relations : diagnostic.Code == UnknownType ? [.. Types, .. Relations] : Routines;
        var others = project.Model.Elements.Select(element => element.Id).Where(id => id.Name.Parts.Length == 2 && id.Name.Name == name[^1] && kinds.Contains(id.Kind) && !(name.Length == 2 && id.Name.Parts[0] == name[0]))
            .Select(id => id.Name).Distinct().Order().ToArray();

        // The same name can be there with other arguments: then the schema is not the problem.
        var isHidden = name.Length == 2 || !others.Any(other => project.Manifest.Options.SearchPath.Contains(other.Parts[0]));
        foreach (var other in others.Where(_ => isHidden && places.Length > 0))
        {
            yield return new(LanguageServerMessages.ActionQualify(other), [.. places.Select(place => (project.FullPathOf(file), place.Span, other.ToString()))], [], diagnostic, others.Length == 1);
        }

        if (name.Length == 1 && diagnostic.Code != UnknownRelation)
        {
            var known = project.Loaded.References.Select(reference => reference.Name).ToHashSet(StringComparer.Ordinal);
            foreach (var extension in ExtensionsWith(project.Manifest.Options.PostgresVersion, diagnostic.Code == UnknownType, name[0]).Where(extension => !known.Contains(extension)))
            {
                if (AddItem("ExtensionReference", extension, diagnostic, LanguageServerMessages.ActionExtension(extension)) is { } action)
                {
                    var schema = CatalogPacks.Extension(project.Manifest.Options.PostgresVersion, extension)?.Info.FixedSchema is null ? $" SCHEMA {SqlIdentifier.ToDisplay(project.Manifest.Options.DefaultSchema)}" : "";
                    yield return action with { NewFiles = [NewFile("extension", new(extension), $"CREATE EXTENSION {SqlIdentifier.ToDisplay(extension)}{schema};\n")] };
                }
            }
        }

        if (others.Length > 0 && isHidden)
        {
            yield break;
        }

        var complete = name.Length == 2 ? new QualifiedName(name) : new QualifiedName(project.Manifest.Options.DefaultSchema, name[0]);
        if (diagnostic.Code == UnknownRelation)
        {
            yield return Create("table", LanguageServerMessages.ActionCreateTable(complete), $"CREATE TABLE {complete} (\n    id bigint GENERATED ALWAYS AS IDENTITY,\n    CONSTRAINT {SqlIdentifier.ToDisplay($"{complete.Name}_pkey")} PRIMARY KEY (id)\n);\n");
            yield return Create("view", LanguageServerMessages.ActionCreateView(complete), $"CREATE VIEW {complete} AS\nSELECT 1 AS id;\n");
        }
        else if (diagnostic.Code == UnknownRoutine && places.Length > 0 && tokens.IsSymbol(places[0].Next, "(") && !project.Named(name).Any(id => Routines.Contains(id.Kind)))
        {
            var isTrigger = tokens.IsWord(tokens.IndexAt(places[0].Span.Start) - 2, "EXECUTE");
            var arguments = string.Join(", ", Enumerable.Range(1, CountArguments(tokens, places[0].Next)).Select(number => $"argument{number} text"));
            yield return Create("function", LanguageServerMessages.ActionCreateFunction(complete), isTrigger
                ? $"CREATE FUNCTION {complete}() RETURNS trigger\nLANGUAGE plpgsql\nAS $$\nBEGIN\n    RETURN NEW;\nEND\n$$;\n"
                : $"CREATE FUNCTION {complete}({arguments}) RETURNS text\nLANGUAGE sql\nRETURN NULL;\n");
        }

        ScriptAction Create(string kind, Message title, string text) => new(title, [], [NewFile(kind, complete, text)], diagnostic);
    }

    private static int CountArguments(Parsing.TokenList tokens, int opening)
    {
        if (tokens.IsSymbol(opening + 1, ")"))
        {
            return 0;
        }

        var (count, depth) = (1, 0);
        for (var index = opening; index < tokens.Count; index++)
        {
            depth += tokens.IsSymbol(index, "(") || tokens.IsSymbol(index, "[") ? 1 : tokens.IsSymbol(index, ")") || tokens.IsSymbol(index, "]") ? -1 : 0;
            if (depth == 0)
            {
                break;
            }

            count += depth == 1 && tokens.IsSymbol(index, ",") ? 1 : 0;
        }

        return count;
    }

    /// <summary>A schema that PostgreSQL would find alone. In the body of a routine, it depends on who calls.</summary>
    private IEnumerable<ScriptAction> RemoveSchema(TextSpan range)
    {
        var tokens = _symbols.Tokens;
        var search = project.Manifest.Options.SearchPath;
        foreach (var occurrence in _symbols.Occurrences.Where(occurrence => !occurrence.IsDefinition && occurrence.Id.Name.Parts.Length == 2))
        {
            var index = tokens.IndexAt(occurrence.Span.Start);
            var schema = occurrence.Id.Name.Parts[0];

            // Not a.b.c, nor what another schema or PostgreSQL has under the same name.
            if (tokens[index].Span != occurrence.Span || !tokens.IsSymbol(index - 1, ".") || FileSymbols.NameAt(tokens, index - 2) != schema || tokens.IsSymbol(index - 3, ".") || tokens.IsSymbol(index + 1, ".")
                || !Touches(TextSpan.FromBounds(tokens[index - 2].Span.Start, occurrence.Span.End), range) || !search.Contains(schema) || IsInStatement(occurrence) || search.TakeWhile(other => other != schema).Prepend(CatalogPack.SystemSchema).Any(other => Exists(new(other, occurrence.Id.Name.Name))))
            {
                continue;
            }

            yield return new(LanguageServerMessages.ActionRemoveSchema(schema), [(project.FullPathOf(file), TextSpan.FromBounds(tokens[index - 2].Span.Start, occurrence.Span.Start), "")], []);
        }

        // WITH can give this name to a query, and then it is not the table.
        bool IsInStatement(Occurrence occurrence)
        {
            var statement = _symbols.Statements.FirstOrDefault(statement => statement.Contains(occurrence.Span.Start));
            var words = Enumerable.Range(0, tokens.Count).Where(index => statement.Contains(tokens[index].Span.Start)).ToArray();
            return Array.Exists(words, index => tokens.IsWord(index, "WITH")) && Array.Exists(words, index => !tokens.IsSymbol(index - 1, ".") && FileSymbols.NameAt(tokens, index) == occurrence.Id.Name.Name);
        }

        bool Exists(QualifiedName name) => project.Named(name.Parts).Any(id => id.Name.Equals(name))
            || !project.Result.Catalog.FindRelations(name).Items.IsEmpty || !project.Result.Catalog.FindTypes(name).Items.IsEmpty || !project.Result.Catalog.FindRoutines(name).Items.IsEmpty;
    }

    /// <summary>The standard way to number rows, instead of <c>serial</c>.</summary>
    private IEnumerable<ScriptAction> UseIdentity(TextSpan range)
    {
        var tokens = _symbols.Tokens;
        for (var index = Math.Max(tokens.IndexAt(range.Start) - 1, 0); index < tokens.Count && tokens[index].Span.Start <= range.End; index++)
        {
            var type = Touches(tokens[index].Span, range) && FileSymbols.NameAt(tokens, index - 1) is not null && !tokens.IsSymbol(index + 1, "(") && !tokens.IsWord(index + 1, "NULL")
                ? FileSymbols.NameAt(tokens, index) switch
                {
                    "serial" or "serial4" => "integer",
                    "bigserial" or "serial8" => "bigint",
                    "smallserial" or "serial2" => "smallint",
                    _ => null,
                } : null;
            var place = tokens[index].Span;

            // Only a column of a table: the word can also be the name of something.
            if (type is not null && _symbols.Elements.Any(element => element.Id.Kind == "column" && element.Origin!.Span.Contains(tokens[index - 1].Span.Start) && element.Id.Name.Name == FileSymbols.NameAt(tokens, index - 1)))
            {
                yield return new(LanguageServerMessages.ActionIdentity(), [(project.FullPathOf(file), place, $"{type} GENERATED BY DEFAULT AS IDENTITY")], []);
            }
        }
    }

    private ScriptAction? AddItem(string item, string include, Diagnostic diagnostic, Message title) => ProjectFile.AddItem(projectText, item, include) is var (span, text)
        ? new(title, [(project.Path, span, text)], [], diagnostic, true) : null;

    /// <summary>A file next to those that define the same kind of thing.</summary>
    private (string Path, string Text) NewFile(string kind, QualifiedName name, string text)
    {
        var similar = project.Model.OfKind(kind).Where(element => element is { Provider: null, Origin: not null }).OrderBy(element => !(element.Id.Name.Parts.Length == 2 && element.Id.Name.Parts[0] == name.Parts[0])).ThenBy(element => element.Id).FirstOrDefault();
        var folder = Path.GetDirectoryName(similar is null ? project.Path : project.FullPathOf(similar.Origin!.Path))!;

        // A name can have characters that a file cannot.
        string[] names = [name.Name, .. name.Parts.Length > 1 ? [name.ToString().Replace("\"", "", StringComparison.Ordinal)] : Array.Empty<string>(), $"{name.Name}-{kind}"];
        var paths = names.Select(candidate => Path.Combine(folder, string.Concat(candidate.Select(character => Path.GetInvalidFileNameChars().Contains(character) || character is ':' or '*' or '?' or '"' or '<' or '>' or '|' or '\\' or '/' ? '_' : character)) + ".sql")).ToArray();
        return (Array.Find(paths, path => !File.Exists(path)) ?? paths[^1], text);
    }

    private static IEnumerable<string> ExtensionsWith(int postgresVersion, bool isType, string name) => Extensions.GetOrAdd(postgresVersion, version => new(() =>
        CatalogPacks.Extensions(version).Where(extension => extension != CatalogPacks.DefaultExtension).Select(extension => CatalogPacks.Extension(version, extension)).OfType<CatalogPack>()
            .SelectMany(pack => pack.Types.Select(type => (IsType: true, type.Name.Name)).Concat(pack.Routines.Select(routine => (IsType: false, routine.Name.Name))).Distinct().Select(item => (item, Extension: pack.Info.Extension!)))
            .ToLookup(item => item.item, item => item.Extension))).Value[(isType, name)].Order(StringComparer.Ordinal);
}
