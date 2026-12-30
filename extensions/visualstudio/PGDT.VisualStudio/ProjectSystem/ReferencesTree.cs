using System.Collections.Immutable;
using System.ComponentModel.Composition;
using System.Threading.Tasks.Dataflow;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Imaging.Interop;
using Microsoft.VisualStudio.ProjectSystem;
using Microsoft.VisualStudio.ProjectSystem.Properties;

namespace PGDT.VisualStudio.ProjectSystem;

/// <summary>
/// The node "Database References" of Solution Explorer: the references that only a database project has. Projects and NuGet
/// packages are in the node Dependencies, which comes from Visual Studio.
/// </summary>
[Export(ExportContractNames.ProjectTreeProviders.PhysicalViewRootGraft, typeof(IProjectTreeProvider))]
[AppliesTo(PgdtPackage.Capability)]
internal sealed class ReferencesTree : ProjectTreeProviderBase
{
    private const string PackageFile = "ArtifactReference";
    private const string Extension = "ExtensionReference";
    private const string Role = "RoleReference";

    private static readonly ProjectTreeFlags RootFlags = ProjectTreeFlags.Create(ProjectTreeFlags.Common.BubbleUp | ProjectTreeFlags.Common.VirtualFolder);
    private static readonly ProjectTreeFlags GroupFlags = ProjectTreeFlags.Create(ProjectTreeFlags.Common.VirtualFolder);
    private static readonly ProjectTreeFlags ReferenceFlags = ProjectTreeFlags.Create("PgdtReference");

    private readonly IActiveConfiguredProjectSubscriptionService _subscription;
    private readonly IProjectLockService _projectLock;
    private IDisposable? _link;

    [ImportingConstructor]
    public ReferencesTree(IProjectThreadingService threading, UnconfiguredProject project, IActiveConfiguredProjectSubscriptionService subscription, IProjectLockService projectLock)
        : base(threading, project)
    {
        _subscription = subscription;
        _projectLock = projectLock;
    }

    public override string? GetPath(IProjectTree node) => null;

    public override IProjectTree? FindByPath(IProjectTree root, string path) => null;

    // Removed from the project, and not deleted from the disk: Visual Studio would announce the loss of a file.
    public override bool CanRemove(IImmutableSet<IProjectTree> nodes, DeleteOptions deleteOptions = DeleteOptions.None) =>
        !deleteOptions.HasFlag(DeleteOptions.DeleteFromStorage) && nodes.All(node => node.Flags.Contains("PgdtReference"));

    public override async Task RemoveAsync(IImmutableSet<IProjectTree> nodes, DeleteOptions deleteOptions = DeleteOptions.None)
    {
        var references = nodes.OfType<IProjectItemTree>().Where(node => node.Flags.Contains("PgdtReference")).Select(node => (node.Item!.ItemType, node.Item.ItemName)).ToList();
        var configured = await UnconfiguredProject.GetSuggestedConfiguredProjectAsync();
        await _projectLock.WriteLockAsync(async access =>
        {
            var project = await access.GetProjectAsync(configured!);
            await access.CheckoutAsync(UnconfiguredProject.FullPath);
            foreach (var (type, name) in references)
            {
                project.RemoveItems(project.GetItems(type).Where(item => item.EvaluatedInclude == name && !item.IsImported));
            }
        });
    }

    protected override void Initialize()
    {
        using (UnconfiguredProjectAsynchronousTasksService.LoadedProject())
        {
            base.Initialize();
            _link = _subscription.ProjectRuleSource.SourceBlock.LinkTo(
                new ActionBlock<IProjectVersionedValue<IProjectSubscriptionUpdate>>(UpdateAsync),
                new StandardRuleDataflowLinkOptions { RuleNames = ImmutableHashSet.Create(StringComparer.Ordinal, Extension, PackageFile, Role), PropagateCompletion = true });
            JoinUpstreamDataSources(_subscription.ProjectRuleSource);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _link?.Dispose();
        }

        base.Dispose(disposing);
    }

    protected override ConfiguredProjectExports GetActiveConfiguredProjectExports(ConfiguredProject newActiveConfiguredProject) =>
        GetActiveConfiguredProjectExports<Exports>(newActiveConfiguredProject);

    private async Task UpdateAsync(IProjectVersionedValue<IProjectSubscriptionUpdate> update)
    {
        try
        {
            await SubmitTreeUpdateAsync(
                async (previous, exports, cancellation) =>
                {
                    var catalog = await exports!.ConfiguredProject!.Services.PropertyPagesCatalog!.GetCatalogAsync(PropertyPageContexts.BrowseObject, cancellation);
                    // Changes the tree and does not make a new one: the nodes that stay keep their place, their selection and what is expanded.
                    var root = previous?.Value.Tree ?? NewTree(Texts.DatabaseReferences, icon: Image(KnownMonikers.DatabaseReference), flags: RootFlags, visible: false);
                    root = Update(root, Texts.Extensions, KnownMonikers.Extension, Extension, update.Value.CurrentState, catalog);
                    root = Update(root, Texts.PackageFiles, KnownMonikers.Package, PackageFile, update.Value.CurrentState, catalog);
                    root = Update(root, Texts.Roles, KnownMonikers.DatabaseRole, Role, update.Value.CurrentState, catalog);
                    return new TreeUpdateResult(root.SetVisible(root.Children.Count > 0), update.DataSourceVersions);
                },
                update.DataSourceVersions);
        }
        catch (OperationCanceledException)
        {
            // The project closes, or a newer update came.
        }
    }

    /// <summary>Gives to the tree the references of one type, in a group of their own.</summary>
    private IProjectTree Update(IProjectTree root, string name, ImageMoniker image, string type, IImmutableDictionary<string, IProjectRuleSnapshot> state, IPropertyPagesCatalog catalog)
    {
        var items = state.TryGetValue(type, out var snapshot) ? snapshot.Items : ImmutableDictionary<string, IImmutableDictionary<string, string>>.Empty;
        var group = root.Children.FirstOrDefault(child => child.Flags.Contains(type));
        if (items.Count == 0)
        {
            return group is null ? root : group.Remove()!;
        }

        group ??= root.Add(NewTree(name, icon: Image(image), flags: GroupFlags.Add(type)));
        foreach (var gone in group.Children.OfType<IProjectItemTree>().Where(child => !items.ContainsKey(child.Item!.ItemName!)).Select(child => child.Identity).ToList())
        {
            group = group.Find(gone).Remove()!;
        }

        foreach (var item in items)
        {
            var caption = item.Value.TryGetValue("Mode", out var mode) && mode.Length > 0 ? Texts.ReferenceWithMode(item.Key, mode) : item.Key;
            var node = group.Children.OfType<IProjectItemTree>().FirstOrDefault(child => child.Item!.ItemName == item.Key);
            if (node is null)
            {
                var context = ProjectPropertiesContext.GetContext(UnconfiguredProject, itemType: type, itemName: item.Key);
                group = group.Add(NewTree(caption, context, null, catalog.BindToContext(type, context), Image(image), flags: ReferenceFlags)).Parent!;
            }
            else if (node.Caption != caption)
            {
                group = node.SetCaption(caption).Parent!;
            }
        }

        return group.Parent!;
    }

    private static ProjectImageMoniker Image(ImageMoniker image) => image.ToProjectSystemType();

    [Export]
    private sealed class Exports : ConfiguredProjectExports
    {
        [ImportingConstructor]
        public Exports(ConfiguredProject configuredProject)
            : base(configuredProject)
        {
        }
    }
}
