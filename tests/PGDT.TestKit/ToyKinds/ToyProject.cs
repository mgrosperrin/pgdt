using System.Collections.Immutable;
using System.Globalization;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Parsing;
using PGDT.Text;

namespace PGDT.TestKit.ToyKinds;

/// <summary>
/// A tiny compiler, comparison and planner that call the contract of element kinds in the right order. The real ones
/// are steps 05, 08 and 09.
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
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(scripts);
        var diagnostics = new DiagnosticBag();
        var bound = scripts.SelectMany((script, index) => Bind(
            string.Create(CultureInfo.InvariantCulture, $"{index + 1}.sql"), SourceText.From(script), options, diagnostics)).ToArray();

        // Definitions first: a supplement can come before the statement that it completes.
        var builder = new ModelBuilder();
        foreach (var definition in bound.Where(element => !element.IsSupplement))
        {
            Merge(builder.Element(definition.Element.Id), definition.Element, diagnostics);
        }

        foreach (var supplement in bound.Where(element => element.IsSupplement))
        {
            var element = builder.Element(supplement.ParentId ?? supplement.Element.Id);
            Merge(supplement.ParentId is null ? element : element.Child(supplement.Element.Id), supplement.Element, diagnostics);
        }

        foreach (var element in builder.Build().Elements)
        {
            foreach (var implicitElement in (Kinds.Get(element.Id.Kind) as IImplicitElementSource)?.GetImplicitElements(element) ?? [])
            {
                builder.TryAdd(implicitElement.Build());
            }
        }

        var unresolved = builder.Build();
        var symbols = new SymbolTable(unresolved.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => element.Id));
        foreach (var element in unresolved.Elements)
        {
            if (Kinds.Get(element.Id.Kind) is IReferenceResolver resolver)
            {
                var context = new ResolutionContext(symbols, options);
                resolver.Resolve(builder.Element(element.Id), context);
                diagnostics.AddRange(context.Diagnostics.ToImmutable());
                foreach (var dependency in context.Dependencies)
                {
                    builder.Add(dependency);
                }
            }
        }

        var model = builder.Build();
        var validation = new ValidationContext(model, options);
        foreach (var element in model.Elements)
        {
            (Kinds.Get(element.Id.Kind) as IElementValidator)?.Validate(element, validation);
        }

        diagnostics.AddRange(validation.Diagnostics.ToImmutable());
        return (model, diagnostics.ToImmutable(options.Diagnostics));
    }

    /// <summary>Compares two Models. The names in <paramref name="renames"/> go from the Target to the Source.</summary>
    public static ImmutableArray<Difference> Compare(Model source, Model target, params (ElementId From, ElementId To)[] renames)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(target);
        var newNames = renames.ToDictionary(rename => rename.From, rename => rename.To);
        var targets = target.Elements.Where(element => element.IsDeployed)
            .ToDictionary(element => newNames.GetValueOrDefault(element.Id, element.Id));
        var comparer = new ElementComparer(Kinds);
        var differences = source.Elements.Where(element => element.IsDeployed)
            .Select(element => comparer.Compare(element, targets.Remove(element.Id, out var match) ? match : null))
            .ToList();
        return
        [
            .. differences.Concat(targets.Values.Select(element => comparer.Compare(null, element)))
                .OfType<Difference>().OrderBy(difference => difference.Id),
        ];
    }

    /// <summary>The operations for the differences between two Models, by phase and then by dependency.</summary>
    public static ImmutableArray<Operation> Plan(Model source, Model target, OptionSet? options = null, params (ElementId From, ElementId To)[] renames)
    {
        var context = new PlanningContext(Kinds, source, target, 18, options ?? OptionSet.Default);
        var creation = source.CreationOrder().Order;
        var removal = target.CreationOrder().Order.Reverse().ToList();
        return
        [
            .. Compare(source, target, renames)
                .OrderBy(difference => difference.Kind == DifferenceKind.Drop
                    ? removal.IndexOf(difference.Id) - removal.Count
                    : creation.IndexOf(difference.Id))
                .SelectMany(context.Plan)
                .OrderBy(operation => operation.Phase),
        ];
    }

    private static ImmutableArray<BoundElement> Bind(string path, SourceText text, ProjectOptions options, DiagnosticBag diagnostics)
    {
        var elements = ImmutableArray.CreateBuilder<BoundElement>();
        var script = PostgresSqlParser.Instance.ParseScript(text);
        diagnostics.AddRange(NameDiagnostics.CheckScript(script, path));
        foreach (var statement in script.Statements)
        {
            var binder = Kinds.FindBinder(statement)
                ?? throw new InvalidOperationException($"No toy kind reads {StatementShape.Of(statement)}.");
            var context = new BindingContext(path, text, options);
            binder.Bind(statement, context);
            elements.AddRange(context.Elements);
            diagnostics.AddRange(context.Diagnostics.ToImmutable());
        }

        return elements.ToImmutable();
    }

    private static void Merge(ElementBuilder element, Element addition, DiagnosticBag diagnostics)
    {
        foreach (var property in element.Merge(addition))
        {
            diagnostics.Add(new(Toy.Conflict, addition.Origin, Toy.ConflictMessage(property, element.Id)));
        }
    }
}
