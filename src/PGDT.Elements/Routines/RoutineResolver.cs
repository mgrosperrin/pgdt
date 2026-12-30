using System.Collections.Immutable;
using Google.Protobuf;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Messages;
using PGDT.Core.Modeling;
using PGDT.Elements.Expressions;
using PGDT.Elements.Queries;
using PGDT.Elements.Types;
using PGDT.Parsing;
using PGDT.Text;
using PgSqlParser;

namespace PGDT.Elements.Routines;

/// <summary>Finds what a routine uses: types, functions, and what its body says when PostgreSQL also reads it.</summary>
internal static class RoutineResolver
{
    /// <summary>PGDT2059: a result that is not the one of the <c>OUT</c> arguments.</summary>
    public static readonly DiagnosticDescriptor OtherResult = new("PGDT2059", DiagnosticSeverity.Error);

    /// <summary>PGDT2060: a language that does not exist.</summary>
    public static readonly DiagnosticDescriptor UnknownLanguage = new("PGDT2060", DiagnosticSeverity.Error);

    /// <summary>PGDT2064: a type that the language refuses at this place.</summary>
    public static readonly DiagnosticDescriptor WrongType = new("PGDT2064", DiagnosticSeverity.Error);

    /// <summary>PGDT2065: a body that does not give the result of the function.</summary>
    public static readonly DiagnosticDescriptor WrongResult = new("PGDT2065", DiagnosticSeverity.Error);

    private const string UserSchema = "$user";

    private static readonly ImmutableHashSet<string> KnownLanguages = ["sql", "plpgsql", "c", "internal"];

    /// <summary>The types of a signature with complete names, and without any length.</summary>
    public static string ResolveSignature(string signature, ResolutionContext context)
    {
        var resolver = new ExpressionResolver(new ElementBuilder(new(FunctionKind.KindId, new QualifiedName("signature"))), table: null, context);
        return string.Join(", ", RoutineDefinition.Split(signature).Select(type => RoutineDefinition.WithoutLength(resolver.ResolveType(type))));
    }

    /// <summary>Gives complete names to a routine, and records what it uses.</summary>
    public static void Resolve(ElementBuilder routine, ResolutionContext context)
    {
        var values = new ExpressionResolver(routine, table: null, context);
        ImmutableArray<RoutineArgument> arguments = [.. RoutineArgument.Read(routine.Get(RoutineDefinition.Arguments)).Select(argument =>
        {
            var type = RoutineDefinition.WithoutLength(values.ResolveType(argument.Type));
            return argument with { Type = type, Default = argument.Default is null ? null : values.ResolveDefault(argument.Default, type) };
        })];
        routine.Set(RoutineDefinition.Arguments, RoutineArgument.ToValue(arguments));
        if (routine.Get(RoutineDefinition.Returns) is { } written)
        {
            var returned = RoutineDefinition.WithoutLength(values.ResolveType(written));
            routine.Set(RoutineDefinition.Returns, returned);
            if (RoutineBinder.OutputOf(arguments) is { } output && output != returned)
            {
                Report(OtherResult, RoutineMessages.PGDT2059(routine.Id, output, returned));
            }
        }

        routine.Set(RoutineDefinition.Transforms, [.. routine.Get(RoutineDefinition.Transforms).Select(type => RoutineDefinition.WithoutLength(values.ResolveType(type)))]);
        var catalog = new ProjectCatalog(routine, context);
        ResolveSupport(routine, catalog, context);
        var language = routine.Get(RoutineDefinition.Language)!;
        if (language.Length == 0)
        {
            Report(UnknownLanguage, RoutineMessages.PGDT2060(routine.Id, "\"\""));
        }
        else if (!KnownLanguages.Contains(language))
        {
            var answer = catalog.ResolveName(CatalogNameKind.Language, new(language), context.Options.SearchPath);
            catalog.Use(answer);
            if (answer.IsAbsent)
            {
                Report(UnknownLanguage, RoutineMessages.PGDT2060(routine.Id, language));
            }
        }

        foreach (var (type, place) in RoutineTypes.FindWrong(routine.Get(RoutineDefinition.Returns), arguments, language, catalog))
        {
            Report(WrongType, RoutineMessages.PGDT2064(routine.Id, type, place));
        }

        if (language == "sql")
        {
            ResolveBody(routine, context);
        }
        else if (language == "plpgsql")
        {
            DeclaredTypes.Resolve(routine, context);
        }

        void Report(DiagnosticDescriptor descriptor, Message message) => context.Diagnostics.Add(new(descriptor, routine.Origin, message));
    }

    /// <summary>The schemas where the body finds the names that have none.</summary>
    /// <param name="routine">The function.</param>
    /// <param name="context">The project.</param>
    /// <returns>The schemas, and whether another one, which depends on the user, can hide them.</returns>
    public static (ImmutableArray<string> SearchPath, bool IsCertain) SearchPathOf(Element routine, ResolutionContext context)
    {
        var path = RoutineSettings.SearchPathOf(routine) ?? context.Options.SearchPath;
        return ([.. path.Where(schema => schema.Length > 0 && schema != UserSchema)], !path.Contains(UserSchema));
    }

    /// <summary>The new names in a body that PostgreSQL has read. It changes them itself, as in a view.</summary>
    public static string? Rewrite(Element before, ElementId after, RenamedNames names)
    {
        var name = before.Id.Name.Name;
        if (before.Get(RoutineDefinition.SqlBody) is not { } body)
        {
            return null;
        }

        if ((!names.CanBeIn(body) && name == after.Name.Name) || RoutineBody.Parse(body) is not { IsEmpty: false } statements)
        {
            return body;
        }

        var rewritten = statements.Select(statement => QueryNames.Rewrite(RoutineQueries.ToQuery(statement), names, RoutineQueries.ParametersOf(before)) is var query && statement is ReturnStmt
            ? new ReturnStmt { Returnval = ((SelectStmt)query).TargetList[0].ResTarget.Val } : query).ToImmutableArray();

        // The name of the function can come before the one of a parameter.
        foreach (var column in rewritten.SelectMany(statement => statement.Walk()).Select(visit => visit.Node).OfType<ColumnRef>())
        {
            if (name != after.Name.Name && column.Fields is [{ String.Sval: { } first }, _, ..] && first == name)
            {
                column.Fields[0].String.Sval = after.Name.Name;
            }
        }

        return RoutineBody.ToSql(rewritten);
    }

    private static void ResolveSupport(ElementBuilder routine, ProjectCatalog catalog, ResolutionContext context)
    {
        if (routine.Get(RoutineDefinition.Support) is not { } written)
        {
            return;
        }

        var name = QualifiedName.Parse(written);
        var answer = catalog.ResolveRoutines(name, context.Options.SearchPath, 1);
        catalog.Use(answer);
        if (answer.IsFound)
        {
            routine.Set(RoutineDefinition.Support, answer.Items[0].Name.ToString());
            if (catalog.FindOwner(answer.Items[0]) is { } owner)
            {
                context.AddDependency(routine.Id, owner.Id, location: routine.Origin);
            }
        }
        else if (answer.IsAbsent)
        {
            context.Diagnostics.Add(new(ExpressionResolver.UnknownFunction, routine.Origin, ExpressionMessages.PGDT2011(name, 1)));
        }
    }

    private static void ResolveBody(ElementBuilder routine, ResolutionContext context)
    {
        var element = routine.Build();
        var isRead = element.Get(RoutineDefinition.SqlBody) is not null;
        ImmutableArray<IMessage> statements;
        Func<int, SourceLocation?> locate = _ => null;
        var text = SourceText.From(element.Get(RoutineDefinition.Body) ?? "");
        ParsedScript? script = null;
        if (element.Get(RoutineDefinition.SqlBody) is { } sql)
        {
            statements = RoutineBody.Parse(sql);
        }
        else
        {
            script = PostgresSqlParser.Instance.ParseScript(text);
            if (script.Errors.Count > 0)
            {
                // Reported with the script.
                return;
            }

            statements = [.. script.Statements.Select(statement => statement.Statement)];
        }

        // PostgreSQL reads SQL between BEGIN ATOMIC and END at once, with the names of the project.
        var (path, isCertain) = isRead ? (context.Options.SearchPath, true) : SearchPathOf(element, context);
        var position = BodyPosition.Parse(element.Get(RoutineDefinition.BodyPosition));
        var source = QuerySources.Of(context, path);
        var parameters = RoutineQueries.ParametersOf(element);
        var found = new ResolutionContext(context.Symbols, context.Options, context.Parent, context.Services);
        var problems = new HashSet<(DiagnosticDescriptor, Message)>();
        QueryAnalysis? last = null;
        var isKnown = true;
        var names = isRead ? null : new NamesWithoutSchema(statements);
        for (var index = 0; index < statements.Length; index++)
        {
            var statement = RoutineQueries.ToQuery(statements[index]);
            last = null;
            if (!QueryAnalysis.CanRead(statement))
            {
                isKnown = false;
                continue;
            }

            if (script is not null && position is not null && routine.Origin is { } origin)
            {
                var parsed = script.Statements[index];
                locate = location => (parsed.GetNameSpan(location) ?? parsed.GetTokenSpan(location)) is { } span ? position.Locate(text, span, origin) : null;
            }

            last = QueryAnalysis.Of(statement, source, parameters);
            foreach (var (descriptor, message, location) in last.Problems)
            {
                if (problems.Add((descriptor, message)))
                {
                    found.Diagnostics.Add(new(descriptor, locate(location) ?? routine.Origin, message));
                }
            }

            isKnown &= last.IsCertain;
            QueryResolver.AddDependencies(last, routine.Id, routine.Origin, found);
            foreach (var select in last.Outputs.Keys.OfType<SelectStmt>())
            {
                QueryResolver.ExpandStars(select, last);
            }

            new ExpressionResolver(routine, table: null, found, query: last, body: new(path, locate)).Resolve(statement);
        }

        if (RoutineResult.IsWrong(statements.IsEmpty ? null : statements[^1], last, element, source))
        {
            found.Diagnostics.Add(new(WrongResult, routine.Origin, RoutineMessages.PGDT2065(routine.Id, RoutineResult.Describe(element))));
        }

        foreach (var dependency in found.Dependencies)
        {
            // The text of a function is only a text for PostgreSQL. A function can also call itself.
            if (!dependency.DependsOn.Equals(routine.Id))
            {
                context.AddDependency(dependency.Dependent, dependency.DependsOn, isRead ? dependency.Kind : DependencyKind.Soft, dependency.IsBreakable, dependency.Location);
            }
        }

        if (isCertain)
        {
            context.Diagnostics.AddRange(found.Diagnostics.ToImmutable());
        }

        if (isRead)
        {
            routine.Set(RoutineDefinition.SqlBody, RoutineBody.ToSql(statements));
        }
        else
        {
            routine.Set(RoutineDefinition.ResolvedBody, isKnown && isCertain && !statements.IsEmpty ? RoutineBody.ToSql(statements) : null);
        }

        if (!isRead && RoutineSettings.SearchPathOf(element) is null && names!.NeedPath(source.Catalog, path, found.Dependencies))
        {
            routine.Set(RoutineDefinition.BodySearchPath, path);
        }
    }
}
