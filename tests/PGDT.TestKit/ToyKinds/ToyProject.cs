using System.Collections.Immutable;
using System.Globalization;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Core.Refactoring;
using PGDT.Text;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// Runs the compiler on toy kinds, and a tiny comparison and planner that call the contract of element kinds in the
/// right order. The real ones are in PGDT.Comparison and PGDT.Deployment.
/// </summary>
public static class ToyProject
{
    /// <summary>The toy kinds.</summary>
    public static ElementKindRegistry Kinds { get; } = new([typeof(ToyProject).Assembly]);

    /// <summary>Compiles scripts called <c>1.sql</c>, <c>2.sql</c> and so on, which must be valid.</summary>
    public static Model Compile(params string[] scripts)
    {
        var (model, diagnostics) = Analyze(new(), scripts);
        return diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            ? throw new InvalidOperationException(string.Join('\n', diagnostics))
            : model;
    }

    /// <summary>Compiles scripts called <c>1.sql</c>, <c>2.sql</c> and so on.</summary>
    public static (Model Model, ImmutableArray<Diagnostic> Diagnostics) Analyze(ProjectOptions options, params string[] scripts)
    {
        var result = Start(options, scripts).GetResult();
        return (result.Model, result.Diagnostics);
    }

    /// <summary>A compilation of scripts called <c>1.sql</c>, <c>2.sql</c> and so on.</summary>
    public static ProjectCompilation Start(ProjectOptions options, params string[] scripts) =>
        ProjectCompilation.Create(Kinds, options).WithAddedFiles(scripts.Select((script, index) =>
            KeyValuePair.Create(string.Create(CultureInfo.InvariantCulture, $"{index + 1}.sql"), SourceText.From(script))));

    /// <summary>Compares two Models, once the renames are done, one after the other, in the Target.</summary>
    public static ImmutableArray<Difference> Compare(Model source, Model target, params (ElementId From, ElementId To)[] renames) =>
        Compare(Context(source, target, null, renames));

    /// <summary>The operations for the differences between two Models, by phase and then by dependency.</summary>
    public static ImmutableArray<Operation> Plan(Model source, Model target, OptionSet? options = null, params (ElementId From, ElementId To)[] renames)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var comparison = Context(source, target, options, renames);
        var context = new PlanningContext(Kinds, comparison, 18);
        var creation = source.CreationOrder().Order;
        var removal = target.CreationOrder().Order.Reverse().ToList();
        return
        [
            .. comparison.Renames.Steps.SelectMany(step => Kinds.FindRenamer(step.From.Kind)!.Rename(step.Element, step.To)),
            .. Compare(comparison)
                .OrderBy(difference => difference.Kind == DifferenceKind.Drop
                    ? removal.IndexOf(difference.Target!.Id) - removal.Count
                    : creation.IndexOf(difference.Id))
                .SelectMany(difference => context.Plan(difference))
                .OrderBy(operation => operation.Phase),
        ];
    }

    private static ComparisonContext Context(Model source, Model target, OptionSet? options, (ElementId From, ElementId To)[] renames) =>
        new(source, renames.Aggregate(TargetRenames.None(target), (done, rename) => done.Then(Kinds, rename.From, rename.To)), options);

    private static ImmutableArray<Difference> Compare(ComparisonContext context)
    {
        var targets = context.Target.Elements.Where(element => element.IsDeployed).ToDictionary(element => element.Id);
        var comparer = new ElementComparer(Kinds, context);
        var differences = context.Source.Elements.Where(element => element.IsDeployed)
            .Select(element => comparer.Compare(element, targets.Remove(element.Id, out var match) ? match : null))
            .ToList();
        return
        [
            .. differences.Concat(targets.Values.Select(element => comparer.Compare(null, element)))
                .OfType<Difference>().OrderBy(difference => difference.Id),
        ];
    }
}
