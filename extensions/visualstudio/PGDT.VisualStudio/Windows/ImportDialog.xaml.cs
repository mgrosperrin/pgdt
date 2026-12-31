using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>Makes a project from a database. The logic is in <see cref="ImportModel"/>.</summary>
internal sealed partial class ImportDialog : DialogWindow
{
    private readonly DatabaseServices _services;
    private readonly ImportModel _model;

    public ImportDialog(DatabaseServices services)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        (_services, _model) = (services, new(services.Pgdt) { Folder = services.Folder });
        InitializeComponent();
        LayoutList.ItemsSource = ImportModel.Layouts.Select(layout => Texts.Get("Layout_" + layout)).ToList();
        LayoutList.SelectedIndex = 0;
        DataContext = _model;
        LiveRegions.Follow(_model, Busy, Result);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        e.Cancel = _model.IsBusy;
        base.OnClosing(e);
    }

    private void OnDatabase(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _services.PickSide((Button)sender, side => _model.Connection = side.Connection, onlyDatabases: true);
    }

    private void OnBrowse(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _model.Folder = DatabaseServices.PickFolder(_model.Folder) ?? _model.Folder;
    }

    private void OnLayout(object sender, SelectionChangedEventArgs e) => _model.Layout = ImportModel.Layouts[LayoutList.SelectedIndex];

    private void OnRun(object sender, RoutedEventArgs e) => RunAsync().FileAndForget("pgdt/import");

    private async Task RunAsync()
    {
        if (await _model.RunAsync())
        {
            Output.Write(_model.Outcome!);
            if (_model.IsComplete)
            {
                Close();
            }

            await DatabaseServices.TryAsync(() => DatabaseServices.OpenProjectAsync(_model.Project!));
        }
    }

    private void OnStop(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
