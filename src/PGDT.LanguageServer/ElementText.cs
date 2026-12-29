using System.Globalization;
using System.Text;
using PGDT.Catalogs;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Elements;
using PGDT.Elements.Tables;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.LanguageServer;

/// <summary>Writes elements for people, in one language.</summary>
internal sealed class ElementText(MessageCatalog catalog, CultureInfo culture)
{
    private const int MaximumLines = 30;

    /// <summary>A message in this language.</summary>
    public string Text(Message message) => catalog.Render(message, culture);

    /// <summary>The name of a kind.</summary>
    public string KindOf(ElementId id) => Text(ElementKinds.All.Get(id.Kind).DisplayName);

    /// <summary>What to show about an element, in Markdown.</summary>
    public string Describe(ProjectSnapshot project, Element element)
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"**{Escape(KindOf(element.Id))}** `{element.Id.ToDisplay().Replace('`', '\'')}`\n\n");
        text.Append(Code(DeclarationOf(project, element)));
        if (element.Comment is { Length: > 0 } comment)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n{Escape(comment)}\n");
        }

        var provider = project.Model.Find(project.Model.TopLevelOf(element.Id))?.Provider;
        var origin = provider switch
        {
            null => LanguageServerMessages.HoverProject(project.Name),
            { Kind: ElementProviderKind.Reference } => LanguageServerMessages.HoverPackage(provider.Name),
            _ => LanguageServerMessages.HoverExtension(provider.Name),
        };
        text.Append(CultureInfo.InvariantCulture, $"\n{Escape(Text(origin))}\n");
        return text.ToString();
    }

    /// <summary>What PostgreSQL or an extension gives, in Markdown, or <see langword="null"/> when it has nothing of this name.</summary>
    public string? DescribeBuiltIn(int postgresVersion, string name, string? schema, bool isCall)
    {
        if (schema is not null and not CatalogPack.SystemSchema)
        {
            return null;
        }

        var catalogue = CatalogPacks.NewDatabase(postgresVersion);
        var qualified = new QualifiedName(CatalogPack.SystemSchema, name);
        var routines = catalogue.FindRoutines(qualified).Items;
        string? lines = null;
        if (isCall && routines.Length > 0)
        {
            lines = string.Join('\n', routines.Take(MaximumLines).Select(Signature));
        }
        else if ((SqlTypeNames.FromSql(name) is { } standard ? catalogue.FindTypes(standard) : catalogue.FindTypes(qualified)).Items is [var type, ..])
        {
            lines = SqlTypeNames.ToDisplay(type.Name);
        }

        return lines is null ? null : $"{Code(lines)}\n{Escape(Text(LanguageServerMessages.HoverBuiltIn(postgresVersion)))}\n";
    }

    /// <summary>The statements that create an element.</summary>
    public static string ScriptOf(ProjectSnapshot project, Element element)
    {
        var context = new PlanningContext(ElementKinds.All, new ComparisonContext(project.Model, TargetRenames.None(Model.Empty)), project.Manifest.Options.PostgresVersion);
        var operations = context.Plan(new(DifferenceKind.Create, element, null, [], []));
        return string.Concat(operations.OrderBy(operation => operation.Phase).Select(operation => operation.Sql.TrimEnd() + ";\n\n")).TrimEnd('\n') + "\n";
    }

    private static string Signature(CatalogRoutine routine)
    {
        var arguments = routine.Arguments.Where(argument => argument.Mode != CatalogArgumentMode.Table).Select(argument => string.Join(' ', new[]
        {
            argument.Mode switch { CatalogArgumentMode.Out => "OUT", CatalogArgumentMode.InOut => "INOUT", CatalogArgumentMode.Variadic => "VARIADIC", _ => "" },
            argument.Name ?? "", SqlTypeNames.ToDisplay(argument.Type),
        }.Where(part => part.Length > 0)));
        return $"{routine.Name.Name}({string.Join(", ", arguments)})"
            + (routine.Returns is { } result ? $" RETURNS {(routine.ReturnsSet ? "SETOF " : "")}{SqlTypeNames.ToDisplay(result)}" : "");
    }

    /// <summary>What an element is, without the text that computes it.</summary>
    private static string DeclarationOf(ProjectSnapshot project, Element element)
    {
        if (element.Id.Kind == ColumnKind.KindId)
        {
            return ColumnOf(element, element.Id.ToDisplay());
        }

        var columns = element.Children.Where(child => child.Id.Kind == ColumnKind.KindId).OrderBy(child => child.Get(ColumnKind.Position)).ToArray();
        if (columns.Length > 0)
        {
            return $"{element.Id.ToDisplay()} (\n{string.Join(",\n", columns.Take(MaximumLines).Select(column => "    " + ColumnOf(column, SqlIdentifier.ToDisplay(column.Id.Name.Name))))}{(columns.Length > MaximumLines ? ",\n    ..." : "")}\n)";
        }

        var own = element.Provider is null && element.Origin is { } origin && project.Compilation.GetText(origin.Path) is not null ? project.SymbolsOf(origin.Path) : null;
        if (own is not null && project.Model.ParentOf(element.Id) is null)
        {
            return Shorten(own.Text.GetText(own.StatementOf(element)));
        }

        // A part says enough with its name, except when it can be made alone.
        try
        {
            return project.Model.ParentOf(element.Id) is null ? Shorten(ScriptOf(project, element)) : element.Id.ToDisplay();
        }
        catch (InvalidOperationException)
        {
            return element.Id.ToDisplay();
        }
    }

    /// <summary>A statement until the word that starts its body, and only its first lines.</summary>
    private static string Shorten(string sql)
    {
        var tokens = PostgresSqlParser.Instance.Scan(SourceText.From(sql));
        for (var index = 0; index < tokens.Count; index++)
        {
            if (tokens.IsWord(index, "AS") && (tokens.IsWord(index + 1, "SELECT") || tokens.IsWord(index + 1, "WITH") || (index + 1 < tokens.Count && tokens[index + 1].Kind == SqlTokenKind.StringLiteral)))
            {
                sql = sql[..tokens[index].Span.Start];
                break;
            }
        }

        var lines = sql.TrimEnd().TrimEnd(';').ReplaceLineEndings("\n").Split('\n');
        return string.Join('\n', lines.Take(MaximumLines)) + (lines.Length > MaximumLines ? "\n..." : "");
    }

    private static string ColumnOf(Element column, string name) => $"{name} {column.Get(ColumnKind.Type)}{(column.Get(ColumnKind.IsNotNull) ? " NOT NULL" : "")}".TrimEnd();

    // A fence longer than any in the text.
    private static string Code(string sql) => sql.Contains("```", StringComparison.Ordinal) ? $"````sql\n{sql}\n````\n" : $"```sql\n{sql}\n```\n";

    /// <summary>A comment is a text, and not Markdown: it must not bring links or images.</summary>
    private static string Escape(string text)
    {
        var result = new StringBuilder();
        foreach (var character in text.ReplaceLineEndings("\n"))
        {
            result.Append(character is '\\' or '`' or '*' or '_' or '{' or '}' or '[' or ']' or '<' or '>' or '(' or ')' or '#' or '!' or '|' or '~' or '&' ? $"\\{character}" : character == '\n' ? "  \n" : character.ToString());
        }

        return result.ToString();
    }
}
