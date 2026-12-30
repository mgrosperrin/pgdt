using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.VisualStudio.Shell;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>What the tool window Schema Compare shows. The logic is in <see cref="CompareModel"/>.</summary>
internal sealed partial class CompareView : UserControl
{
    private readonly DatabaseServices _services;

    public CompareView(DatabaseServices services)
    {
        _services = services;
        Model = new(services.Pgdt);
        InitializeComponent();
        CompareOptions.Build(Model.SetOption, OptionScope.Compare);
        DeployOptions.Build(Model.SetOption, OptionScope.Deploy);
        DataContext = Model;
        LiveRegions.Follow(Model, Busy, Error, Notes);
        Model.PropertyChanged += (_, _) => ReadOptions();
        ReadOptions();
    }

    public CompareModel Model { get; }

    private void ReadOptions()
    {
        CompareOptions.Read(Model.Options);
        DeployOptions.Read(Model.Options);
    }

    private void OnSource(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _services.PickSide((Button)sender, side => Model.SetSides(side, Model.Target));
    }

    private void OnTarget(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _services.PickSide((Button)sender, side => Model.SetSides(Model.Source, side));
    }

    private void OnSwap(object sender, RoutedEventArgs e) => Model.SetSides(Model.Target, Model.Source);

    private void OnCompare(object sender, RoutedEventArgs e) => Do(Model.CompareAsync);

    private void OnCancel(object sender, RoutedEventArgs e) => Model.Cancel();

    private void OnScript(object sender, RoutedEventArgs e) => Do(Model.WriteScriptAsync);

    private void OnPublish(object sender, RoutedEventArgs e)
    {
        var publication = Model.Publish();
        new PublishDialog(_services, publication).ShowModal();
        if (publication.HasChangedTarget)
        {
            Do(Model.CompareAsync);
        }
    }

    private void OnUpdate(object sender, RoutedEventArgs e) => Do(async () =>
    {
        if (await Model.UpdateProjectAsync(files => Task.FromResult(new FilesDialog(Model.TargetName, files).ShowModal() == true)))
        {
            await Model.CompareAsync();
        }
    });

    private void OnSave(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (DatabaseServices.PickNewFile(Texts.Get("ComparisonFiles") + "|*.pgcompare.json", ".pgcompare.json", _services.Folder) is { } file)
        {
            DatabaseServices.Try(() => Model.Save(file));
        }
    }

    private void OnAction(object sender, RoutedEventArgs e)
    {
        var box = (CheckBox)sender;
        Model.Show(box.Name, box.IsChecked == true);
    }

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        OpenSelected();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        switch (e.Key)
        {
            case Key.Enter:
                OpenSelected();
                break;
            case Key.Space when Tree.SelectedItem is CompareItem item:
                item.IsSelected = !item.IsSelected;
                break;
            case Key.Space when Tree.SelectedItem is CompareGroup group:
                group.IsSelected = group.IsSelected != true;
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void OpenSelected()
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (Tree.SelectedItem is CompareItem item)
        {
            DatabaseServices.Try(() => DatabaseServices.ShowDifference(item));
        }
    }

    private static void Do(Func<Task> action) => action().FileAndForget("pgdt/compare");
}
