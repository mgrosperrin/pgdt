using System.Collections.Immutable;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.Compilation;

/// <summary>
/// A file and what its statements say, whatever the other files contain: the phases that never run again as long as
/// the text does not change.
/// </summary>
internal sealed class BoundFile(string path, SourceText text, CompilationSettings settings)
{
    private readonly Lazy<BoundContent> _content = new(() => Bind(path, text, settings));

    public SourceText Text { get; } = text;

    public BoundContent GetContent() => _content.Value;

    private static BoundContent Bind(string path, SourceText text, CompilationSettings settings)
    {
        var script = PostgresSqlParser.Instance.ParseScript(text);
        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(StatementRules.CheckSyntax(script, path));
        diagnostics.AddRange(NameDiagnostics.CheckScript(script, path));
        var elements = ImmutableArray.CreateBuilder<BoundElement>();
        foreach (var statement in script.Statements)
        {
            var problem = StatementRules.CheckStatement(statement, path);
            if (problem is not null)
            {
                diagnostics.Add(problem);
                continue;
            }

            var binders = settings.Kinds.FindBinders(statement, out var unsupported);
            diagnostics.AddRange(unsupported.Select(shape => StatementRules.Reject(statement, shape, path)));
            var context = new BindingContext(path, text, settings.Options, settings.Services);
            try
            {
                foreach (var binder in binders)
                {
                    binder.Bind(statement, context);
                }
            }
            catch (TooComplexStatementException)
            {
                diagnostics.Add(StatementRules.RejectAsTooComplex(statement, path));
                continue;
            }

            elements.AddRange(context.Elements);
            diagnostics.AddRange(context.Diagnostics.ToImmutable());
        }

        return new(elements.ToImmutable(), diagnostics.ToImmutable());
    }
}

/// <summary>What the statements of a file say.</summary>
internal sealed record BoundContent(ImmutableArray<BoundElement> Elements, ImmutableArray<Diagnostic> Diagnostics);
