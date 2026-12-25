using System.Collections.Immutable;
using System.Text.Json;
using PGDT.Catalogs;
using PGDT.Core.Diagnostics;
using PGDT.Core.Kinds;
using PGDT.Core.Modeling;
using PGDT.Core.Refactoring;
using PGDT.Package;

namespace PGDT.Compilation;

/// <summary>Finds what the references of a manifest name. What cannot be used is reported and left out.</summary>
internal sealed class ReferenceLoader(BuildManifest manifest, string directory, ElementKindRegistry kinds, DiagnosticBag diagnostics, Func<string, byte[]?>? findPackage)
{
    private readonly Dictionary<string, ReferencedExtension> _extensions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ReferencedPackage> _packages = new(StringComparer.Ordinal);
    private readonly List<PackageReference> _references = [];
    private readonly List<Refactorlog> _refactorlogs = [];

    public IEnumerable<ReferencedExtension> Extensions => _extensions.Values;

    public IEnumerable<ReferencedPackage> Packages => _packages.Values;

    /// <summary>What the Package of the project says that it needs.</summary>
    public ImmutableArray<PackageReference> References => [.. _references];

    /// <summary>The names that the elements of the merged Packages had.</summary>
    public IEnumerable<Refactorlog> Refactorlogs => _refactorlogs;

    public void Load(IEnumerable<ManifestReference> references)
    {
        var all = references.ToLookup(reference => reference.Kind);
        foreach (var reference in all[ManifestReferenceKind.Extension])
        {
            if (FindPack(reference) is { } extension)
            {
                _extensions[extension.Name] = extension;
            }
        }

        // Both are in the file of the project, so the order of the messages is the one of the user.
        var needed = new List<(string Package, PackageReferenceMode Mode, PackageReference Reference)>();
        foreach (var file in all[ManifestReferenceKind.Package].GroupBy(reference => BuildManifest.Identify(reference.Path!, directory)))
        {
            // Twice with another mode is a contradiction, reported as two packages of the same name.
            foreach (var reference in file.DistinctBy(reference => reference.Mode))
            {
                LoadPackage(reference, needed);
            }
        }

        _references.InsertRange(0, _extensions.Values.Select(extension =>
            new PackageReference(PackageReferenceKind.Extension, extension.Name, extension.Info.ExtensionVersion)));
        foreach (var (package, mode, reference) in needed.Where(item => item.Reference.Kind == PackageReferenceKind.Extension))
        {
            AddNeededExtension(package, reference.Name);
            if (mode == PackageReferenceMode.Merge && !_references.Any(known => IsSame(known, reference)))
            {
                _references.Add(reference);
            }
        }

        // What a merged Package needs, the project needs.
        _references.AddRange(needed
            .Where(item => item is { Mode: PackageReferenceMode.Merge, Reference: { Kind: PackageReferenceKind.Package, Mode: PackageReferenceMode.External, RequiredBy: null } })
            .Select(item => item.Reference).DistinctBy(reference => reference.Name)
            .Where(reference => !_references.Any(known => IsSame(known, reference))).ToArray());

        // Only to say it: the project cannot use them (ADR 0011).
        _references.AddRange(needed
            .Where(item => item is { Mode: PackageReferenceMode.External, Reference: { Kind: PackageReferenceKind.Package, Mode: PackageReferenceMode.External } })
            .Select(item => item.Reference with { RequiredBy = item.Package }).OrderBy(reference => reference.RequiredBy, StringComparer.Ordinal).DistinctBy(reference => reference.Name)
            .Where(reference => !_references.Any(known => IsSame(known, reference))).ToArray());

        static bool IsSame(PackageReference left, PackageReference right) => left.Kind == right.Kind && left.Name == right.Name;
    }

    private void LoadPackage(ManifestReference reference, List<(string Package, PackageReferenceMode Mode, PackageReference Reference)> needed)
    {
        var path = reference.Path!;
        var fullPath = Path.GetFullPath(path, directory);
        var bytes = findPackage?.Invoke(fullPath);
        if (bytes is null && !SourceFile.TryReadBytes(fullPath, path, out bytes, diagnostics))
        {
            return;
        }

        try
        {
            using var reader = PackageReader.Open(new MemoryStream(bytes));
            var name = reader.Manifest.Name;
            if (name == manifest.Name || _packages.ContainsKey(name))
            {
                Report(CompilationDiagnostics.SamePackageName, CompilationMessages.PGDT3013(name));
                return;
            }

            if (reader.Manifest.PostgresVersion > manifest.Options.PostgresVersion)
            {
                Report(CompilationDiagnostics.PackageOfNewerPostgres,
                    CompilationMessages.PGDT3014(name, reader.Manifest.PostgresVersion, manifest.Options.PostgresVersion));
                return;
            }

            var model = reader.ReadModel();
            if (model.Elements.SelectMany(element => element.SelfAndDescendants()).Select(element => element.Id.Kind)
                .FirstOrDefault(kind => !kinds.Contains(kind)) is { } unknown)
            {
                Report(CompilationDiagnostics.InvalidPackage, CompilationMessages.PGDT3011(CompilationMessages.PackageUnknownKind(unknown)));
                return;
            }

            needed.AddRange(reader.ReadReferences().Select(item => (name, reference.Mode, item)));
            _packages.Add(name, new(name, reference.Mode, model));
            _references.Add(new(PackageReferenceKind.Package, name, reader.Manifest.Version, reference.Mode, reference.NuGetId));
            if (reference.Mode == PackageReferenceMode.Merge)
            {
                _refactorlogs.Add(reader.ReadRefactorlog(diagnostics));
            }
        }
        catch (InvalidPackageException exception)
        {
            Report(CompilationDiagnostics.InvalidPackage, CompilationMessages.PGDT3011(exception.Reason));
        }

        void Report(DiagnosticDescriptor descriptor, Core.Messages.Message message) => diagnostics.Add(new(descriptor, SourceFile.Start(path), message));
    }

    /// <summary>The objects of an extension are not in the Package that needs it.</summary>
    private void AddNeededExtension(string package, string name)
    {
        if (_extensions.ContainsKey(name))
        {
            return;
        }

        if (ReferencedExtension.BuiltIn(manifest.Options.PostgresVersion, name) is { } extension)
        {
            _extensions.Add(name, extension);
            return;
        }

        diagnostics.Add(new(CompilationDiagnostics.UnknownExtensionOfPackage, null, CompilationMessages.PGDT3015(package, name)));
    }

    private ReferencedExtension? FindPack(ManifestReference reference)
    {
        ReferencedExtension? extension;
        SourceLocation? location = null;
        if (string.IsNullOrEmpty(reference.Path))
        {
            extension = ReferencedExtension.BuiltIn(manifest.Options.PostgresVersion, reference.Name!);
            if (extension is null)
            {
                diagnostics.Add(new(BuildManifest.NoBuiltInPack, null, CompilationMessages.PGDT3007(reference.Name!, manifest.Options.PostgresVersion)));
                return null;
            }
        }
        else
        {
            location = SourceFile.Start(reference.Path);
            if (!SourceFile.TryReadBytes(Path.GetFullPath(reference.Path, directory), reference.Path, out var bytes, diagnostics))
            {
                return null;
            }

            try
            {
                extension = ReferencedExtension.Read(bytes);
            }
            catch (JsonException)
            {
                diagnostics.Add(new(BuildManifest.InvalidPack, location, CompilationMessages.PGDT3005()));
                return null;
            }

            if (extension.Info.PostgresVersion != manifest.Options.PostgresVersion)
            {
                diagnostics.Add(new(BuildManifest.PackOfOtherVersion, location,
                    CompilationMessages.PGDT3006(extension.Name, extension.Info.PostgresVersion, manifest.Options.PostgresVersion)));
                return null;
            }
        }

        if (reference.Version is { Length: > 0 } version && extension.Info.ExtensionVersion is { } known && version != known)
        {
            diagnostics.Add(new(CompilationDiagnostics.PackOfOtherExtensionVersion, location, CompilationMessages.PGDT3016(version, extension.Name, known)));
        }

        return extension;
    }
}
