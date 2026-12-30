using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using Microsoft.VisualStudio.Shell;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>Says what a deployment would do, and does it. The logic is in <see cref="PublishModel"/>.</summary>
internal sealed partial class PublishDialog : DialogWindow
{
    private const string Files = "|*.publish.json";
    private readonly DatabaseServices _services;
    private readonly PublishModel _model;

    public PublishDialog(DatabaseServices services, PublishModel model)
    {
        (_services, _model) = (services, model);
        InitializeComponent();
        Options.Build(_model.SetOption, OptionScope.Publish, OptionScope.Deploy, OptionScope.Compare);
        if (_model.IsSelection)
        {
            // All of this comes from the comparison.
            ProfileLabel.Visibility = Profile.Visibility = ProfileButtons.Visibility = OptionsArea.Visibility = Visibility.Collapsed;
        }

        DataContext = _model;
        LiveRegions.Follow(_model, Busy, Report);
        _model.PropertyChanged += OnChanged;
        Options.Read(_model.Options);
        Loaded += (_, _) => Do(_model.PreviewAsync);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // A deployment has its own button to stop.
        e.Cancel = _model.IsBusy;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _model.PropertyChanged -= OnChanged;
        _model.Dispose();
        base.OnClosed(e);
    }

    private void OnChanged(object sender, PropertyChangedEventArgs e) => Options.Read(_model.Options);

    private void OnTarget(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        _services.PickSide(
            (Button)sender,
            side =>
            {
                _model.SetTarget(side);
                Do(_model.PreviewAsync);
            },
            onlyDatabases: true);
    }

    private void OnOpenProfile(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (DatabaseServices.PickFile(Texts.Get("ProfileFiles") + Files, _services.Folder) is { } file)
        {
            _model.LoadProfile(file);
            Do(_model.PreviewAsync);
        }
    }

    private void OnSaveProfile(object sender, RoutedEventArgs e)
    {
        ThreadHelper.ThrowIfNotOnUIThread();
        if (DatabaseServices.PickNewFile(Texts.Get("ProfileFiles") + Files, ".publish.json", _services.Folder) is { } file)
        {
            DatabaseServices.Try(() => _model.SaveProfile(file));
        }
    }

    private void OnPreview(object sender, RoutedEventArgs e) => Do(_model.PreviewAsync);

    private void OnScript(object sender, RoutedEventArgs e) => Do(_model.WriteScriptAsync);

    private void OnTry(object sender, RoutedEventArgs e) => Do(() => _model.PublishAsync(isTry: true));

    private void OnPublish(object sender, RoutedEventArgs e) => Do(() => _model.PublishAsync(isTry: false));

    private void OnStop(object sender, RoutedEventArgs e) => _model.Cancel();

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private static void Do(Func<Task> action) => action().FileAndForget("pgdt/publish");
}
