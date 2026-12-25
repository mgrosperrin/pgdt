using System.Collections.Immutable;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Options;
using PGDT.Text;

namespace PGDT.Compilation;

/// <summary>What a compilation gives.</summary>
public sealed class CompilationResult
{
    internal CompilationResult(Model model, ImmutableArray<Diagnostic> diagnostics, DependencyOrder creationOrder, ResolvedElements resolved)
    {
        Model = model;
        Diagnostics = diagnostics;
        CreationOrder = creationOrder;
        Resolved = resolved;
    }

    /// <summary>The Model. When there are errors, it has what could be understood: use it to help, never to deploy.</summary>
    public Model Model { get; }

    /// <summary>What was found, in the order of the files, after the project's severity settings.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; }

    /// <summary>The order in which the elements can be created.</summary>
    public DependencyOrder CreationOrder { get; }

    /// <summary>Whether the project cannot be deployed.</summary>
    public bool HasErrors => Diagnostics.Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    /// <summary>What PostgreSQL and the extensions of the project have.</summary>
    public ICatalog Catalog => Resolved.Provided.Services.Get<ICatalog>();

    /// <summary>The statements that say more about an element that another one defines, in the order of the files.</summary>
    public ImmutableArray<OtherStatement> OtherStatements { get; internal init; } = [];

    internal ResolvedElements Resolved { get; }
}

/// <summary>A statement that is not the one of <see cref="Element.Origin"/>, such as <c>COMMENT ON</c>.</summary>
/// <param name="Element">What it is about. The same statement can be there for several elements.</param>
/// <param name="Origin">The name of the element in the statement.</param>
/// <param name="IsDefinition">Whether it is one of several definitions, such as <c>ALTER DEFAULT PRIVILEGES</c>.</param>
public sealed record OtherStatement(ElementId Element, SourceLocation Origin, bool IsDefinition);

/// <summary>
/// The definition scripts of a project and what they mean. Immutable and safe to use from several threads: a change
/// gives another compilation, which keeps everything that the change does not touch.
/// </summary>
public sealed class ProjectCompilation
{
    private readonly CompilationSettings _settings;
    private readonly ImmutableSortedDictionary<string, BoundFile> _files;
    private readonly ResolvedElements? _previous;
    private CompilationResult? _result;

    private ProjectCompilation(CompilationSettings settings, ImmutableSortedDictionary<string, BoundFile> files, ResolvedElements? previous)
    {
        _settings = settings;
        _files = files;
        _previous = previous;
    }

    /// <summary>A compilation without files.</summary>
    /// <param name="kinds">The element kinds to read.</param>
    /// <param name="options">The settings of the project.</param>
    /// <param name="extensions">The extensions that the project references.</param>
    /// <param name="packages">The Packages that the project references. Each has another name.</param>
    public static ProjectCompilation Create(
        ElementKindRegistry kinds, ProjectOptions options, IEnumerable<ReferencedExtension>? extensions = null,
        IEnumerable<ReferencedPackage>? packages = null)
    {
        ArgumentNullException.ThrowIfNull(kinds);
        ArgumentNullException.ThrowIfNull(options);
        var services = KindServices.None
            .With(CatalogPacks.NewDatabase(options.PostgresVersion))
            .With(new ReferencedExtensions(options.PostgresVersion, extensions ?? []));
        return new(new(kinds, options, services, new(kinds, packages ?? [])), ImmutableSortedDictionary.Create<string, BoundFile>(StringComparer.Ordinal), previous: null);
    }

    /// <summary>The schemas where names are looked for.</summary>
    public ImmutableArray<string> SearchPath => _settings.Options.SearchPath;

    /// <summary>The files, sorted. The path is what Diagnostics show; its case matters.</summary>
    public IEnumerable<string> Paths => _files.Keys;

    /// <summary>The text of a file, or <see langword="null"/>.</summary>
    public SourceText? GetText(string path) => _files.GetValueOrDefault(path)?.Text;

    /// <summary>The same project and one more file.</summary>
    /// <exception cref="ArgumentException">The project has this file.</exception>
    public ProjectCompilation WithAddedFile(string path, SourceText text) => WithAddedFiles([KeyValuePair.Create(path, text)]);

    /// <summary>The same project and more files.</summary>
    /// <exception cref="ArgumentException">The project has one of the files, or it is given twice.</exception>
    public ProjectCompilation WithAddedFiles(IEnumerable<KeyValuePair<string, SourceText>> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        var all = _files.ToBuilder();
        foreach (var (path, text) in files)
        {
            all.Add(path, new(path, text, _settings));
        }

        return With(all.ToImmutable());
    }

    /// <summary>The same project with another text in a file.</summary>
    /// <exception cref="ArgumentException">The project does not have this file.</exception>
    public ProjectCompilation WithChangedFile(string path, SourceText text)
    {
        CheckExists(path);
        return With(_files.SetItem(path, new(path, text, _settings)));
    }

    /// <summary>The same project without a file.</summary>
    /// <exception cref="ArgumentException">The project does not have this file.</exception>
    public ProjectCompilation WithRemovedFile(string path)
    {
        CheckExists(path);
        return With(_files.Remove(path));
    }

    /// <summary>
    /// The Model and the Diagnostics. Computed once, except when several threads ask at the same time; a cancelled call
    /// leaves nothing behind but the files that it has read.
    /// </summary>
    /// <exception cref="OperationCanceledException">The caller changed its mind.</exception>
    public CompilationResult GetResult(CancellationToken cancellationToken = default)
    {
        var result = Volatile.Read(ref _result);
        if (result is null)
        {
            result = Compute(cancellationToken);
            result = Interlocked.CompareExchange(ref _result, result, null) ?? result;
        }

        return result;
    }

    internal BoundFile GetFile(string path) => _files[path];

    private CompilationResult Compute(CancellationToken cancellationToken)
    {
        var parallel = new ParallelOptions { CancellationToken = cancellationToken };
        Parallel.ForEach(_files.Values, parallel, file => file.GetContent());

        var diagnostics = new DiagnosticBag();
        diagnostics.AddRange(_settings.Packages.Diagnostics);
        var bound = ImmutableArray.CreateBuilder<BoundElement>();
        foreach (var file in _files.Values)
        {
            diagnostics.AddRange(file.GetContent().Diagnostics);
            bound.AddRange(file.GetContent().Elements);
        }

        var services = ProvidedCatalogs.Add(_settings, bound, _previous);
        cancellationToken.ThrowIfCancellationRequested();
        var assembler = new Assembler(_settings with { Services = services.Services }, diagnostics, ReferenceEquals(_previous?.Provided, services) ? _previous.Expansions : null);
        var elements = assembler.Assemble(bound, cancellationToken);
        var resolved = ResolvedElements.Resolve(elements, _settings, services, assembler.Expansions, _previous, parallel);
        diagnostics.AddRange(resolved.Diagnostics);
        var model = Model.Create(resolved.Elements, resolved.Dependencies);
        Validate(model, resolved, services.Services, diagnostics, parallel);

        var order = model.CreationOrder();
        foreach (var cycle in order.Cycles)
        {
            var names = string.Join(" → ", cycle.Append(cycle[0]).Select(id => id.ToDisplay()));
            diagnostics.Add(new(CompilationDiagnostics.DependencyCycle, model.Find(cycle[0])?.Origin, CompilationMessages.PGDT2006(names)));
        }

        return new(model, diagnostics.ToImmutable(_settings.Options.Diagnostics), order, resolved) { OtherStatements = assembler.OtherStatements };
    }

    private void Validate(Model model, ResolvedElements resolved, KindServices services, DiagnosticBag diagnostics, ParallelOptions parallel)
    {
        var context = new ValidationContext(model, _settings.Options, services);
        Parallel.ForEach(model.Elements.Where(element => resolved.HasPartOfProject(element.Id)), parallel, element =>
        {
            foreach (var part in element.SelfAndDescendants())
            {
                foreach (var validator in _settings.Kinds.PartsOf(part.Id.Kind).OfType<IElementValidator>())
                {
                    validator.Validate(part, context);
                }
            }
        });
        diagnostics.AddRange(context.Diagnostics.ToImmutable());
    }

    // The last results that exist, not the last compilation: a chain of compilations would keep every version of every file.
    private ProjectCompilation With(ImmutableSortedDictionary<string, BoundFile> files) =>
        new(_settings, files, Volatile.Read(ref _result)?.Resolved ?? _previous);

    private void CheckExists(string path)
    {
        if (!_files.ContainsKey(path))
        {
            throw new ArgumentException($"The project does not have the file {path}.", nameof(path));
        }
    }
}

/// <summary>What does not change from one version of a project to the next.</summary>
internal sealed record CompilationSettings(ElementKindRegistry Kinds, ProjectOptions Options, KindServices Services, ReferencedPackages Packages);
