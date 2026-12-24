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
        var elements = new ToyAssembler(Kinds, options, diagnostics).Assemble(bound);

        // Names, once everything is known.
        var symbols = new SymbolTable(Kinds, elements);
        var builder = new ModelBuilder();
        foreach (var element in elements)
        {
            builder.TryAdd(element);
            Resolve(builder.Element(element.Id), parent: null);
        }

        var model = builder.Build();
        var validation = new ValidationContext(model, options);
        foreach (var element in model.Elements.SelectMany(element => element.SelfAndDescendants()))
        {
            foreach (var validator in Kinds.PartsOf(element.Id.Kind).OfType<IElementValidator>())
            {
                validator.Validate(element, validation);
            }
        }

        diagnostics.AddRange(validation.Diagnostics.ToImmutable());
        return (model, diagnostics.ToImmutable(options.Diagnostics));

        void Resolve(ElementBuilder element, Element? parent)
        {
            var context = new ResolutionContext(symbols, options, parent);
            foreach (var resolver in Kinds.PartsOf(element.Id.Kind).OfType<IReferenceResolver>())
            {
                resolver.Resolve(element, context);
            }

            diagnostics.AddRange(context.Diagnostics.ToImmutable());
            foreach (var dependency in context.Dependencies)
            {
                builder.Add(dependency);
            }

            foreach (var child in element.Children.ToArray())
            {
                Resolve(child, symbols.Find(element.Id));
            }
        }
    }

    /// <summary>Compares two Models. The names in <paramref name="renames"/> go from the Target to the Source.</summary>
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
            .. Compare(comparison)
                .OrderBy(difference => difference.Kind == DifferenceKind.Drop
                    ? removal.IndexOf(difference.Target!.Id) - removal.Count
                    : creation.IndexOf(difference.Id))
                .SelectMany(difference => context.Plan(difference))
                .OrderBy(operation => operation.Phase),
        ];
    }

    private static ComparisonContext Context(Model source, Model target, OptionSet? options, (ElementId From, ElementId To)[] renames) =>
        new(source, target, options, renames.Select(rename => KeyValuePair.Create(rename.From, rename.To)));

    private static ImmutableArray<Difference> Compare(ComparisonContext context)
    {
        var targets = context.Target.Elements.Where(element => element.IsDeployed).ToDictionary(element => context.ToSource(element.Id));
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

    private static ImmutableArray<BoundElement> Bind(string path, SourceText text, ProjectOptions options, DiagnosticBag diagnostics)
    {
        var elements = ImmutableArray.CreateBuilder<BoundElement>();
        var script = PostgresSqlParser.Instance.ParseScript(text);
        diagnostics.AddRange(NameDiagnostics.CheckScript(script, path));
        foreach (var statement in script.Statements)
        {
            var context = new BindingContext(path, text, options);
            var binders = Kinds.FindBinders(statement, out var unsupported);
            foreach (var shape in unsupported)
            {
                diagnostics.Add(new(Toy.Unsupported, context.Locate(statement.Span), ToyMessages.PGDT9004(shape.ToString())));
            }

            foreach (var binder in binders)
            {
                binder.Bind(statement, context);
            }

            elements.AddRange(context.Elements);
            diagnostics.AddRange(context.Diagnostics.ToImmutable());
        }

        return elements.ToImmutable();
    }
}
