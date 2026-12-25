using System.Collections.Immutable;
using PGDT.Compilation;
using PGDT.Core.Diagnostics;
using PGDT.Core.Modeling;
using PGDT.Text;

namespace PGDT.LanguageServer;

/// <summary>A project at one moment. Immutable: a request works on one from start to end.</summary>
/// <param name="path">The complete path of the project file.</param>
/// <param name="manifest">What MSBuild says.</param>
/// <param name="loaded">What was read with it.</param>
/// <param name="loadDiagnostics">The problems of this reading.</param>
/// <param name="compilation">The scripts.</param>
/// <param name="result">What they mean.</param>
/// <param name="files">From the complete path of each script to the one that the compiler uses.</param>
/// <param name="version">Greater than the one of each older snapshot.</param>
internal sealed class ProjectSnapshot(
    string path, BuildManifest manifest, LoadedProject loaded, ImmutableArray<Diagnostic> loadDiagnostics, ProjectCompilation compilation, CompilationResult result, IReadOnlyDictionary<string, string> files, long version)
{
    private readonly Lazy<(ILookup<string, Element> Elements, ILookup<string, Dependency> Uses)> _places = new(() =>
    (
        // What a Package gives has its place in the files of the Package.
        result.Model.Elements.Where(element => element.Provider is null).SelectMany(element => element.SelfAndDescendants())
            .Where(element => element is { Origin: not null, ImpliedBy: null }).ToLookup(element => element.Origin!.Path, StringComparer.Ordinal),
        result.Model.Dependencies.Dependencies.Where(dependency => dependency.Location is not null && result.Model.Find(result.Model.TopLevelOf(dependency.Dependent))?.Provider is null)
            .ToLookup(dependency => dependency.Location!.Path, StringComparer.Ordinal)));

    private readonly Lazy<ILookup<QualifiedName, ElementId>> _names = new(() =>
        result.Model.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => element.Id).ToLookup(id => id.Name));

    private readonly Dictionary<string, FileSymbols> _symbols = new(StringComparer.Ordinal);

    /// <summary>The complete path of the project file.</summary>
    public string Path { get; } = path;

    public string Name => Manifest.Name;

    public long Version { get; } = version;

    public BuildManifest Manifest { get; } = manifest;

    public LoadedProject Loaded { get; } = loaded;

    public ProjectCompilation Compilation { get; } = compilation;

    public CompilationResult Result { get; } = result;

    public Model Model => Result.Model;

    /// <summary>Everything that is wrong, with the paths that <see cref="FullPathOf"/> completes.</summary>
    public ImmutableArray<Diagnostic> Diagnostics { get; } = [.. loadDiagnostics, .. result.Diagnostics];

    /// <summary>The complete path of a file of the project.</summary>
    public string FullPathOf(string relative) => System.IO.Path.GetFullPath(relative, Manifest.Directory);

    /// <summary>The path of a script as the compiler uses it, or <see langword="null"/> for a file that the project does not have.</summary>
    public string? FileOf(string fullPath) => files.GetValueOrDefault(fullPath);

    /// <summary>What the names of a file mean.</summary>
    public FileSymbols SymbolsOf(string relative)
    {
        lock (_symbols)
        {
            if (!_symbols.TryGetValue(relative, out var symbols))
            {
                _symbols.Add(relative, symbols = new(Compilation.GetText(relative) ?? SourceText.From(""), this, [.. _places.Value.Elements[relative]], [.. _places.Value.Uses[relative]]));
            }

            return symbols;
        }
    }

    /// <summary>The elements that a file defines, and what is in them.</summary>
    public IEnumerable<Element> ElementsOf(string relative) => _places.Value.Elements[relative];

    /// <summary>The elements of a name, or of a name in one of the schemas where PostgreSQL looks.</summary>
    public IEnumerable<ElementId> Named(ImmutableArray<string> parts)
    {
        var found = _names.Value[new([.. parts])].Concat(Manifest.Options.SearchPath.SelectMany(schema => _names.Value[new([schema, .. parts])]));
        return found.OrderByDescending(id => Model.Dependencies.DependentsOf(id).Any());
    }

    /// <summary>
    /// The files that can mention an element. The compiler does not remember all the places, such as the one of a
    /// comment: a file with the name, and the one of the table for a column, is worth a look.
    /// </summary>
    public IEnumerable<string> FilesAbout(ElementId id)
    {
        string[] names = Model.ParentOf(id) is { } parent ? [id.Name.Name, parent.Id.Name.Name] : [id.Name.Name];
        return Compilation.Paths.Where(path => Compilation.GetText(path) is { } text && Array.TrueForAll(names, name => text.Text.Contains(name.Replace("\"", "\"\"", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal);
    }
}
