using System.Windows;
using Microsoft.VisualStudio.PlatformUI;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>Shows the files of a project that would change, those that go away first.</summary>
internal sealed partial class FilesDialog : DialogWindow
{
    public FilesDialog(string project, IReadOnlyList<FileChange> files)
    {
        InitializeComponent();
        Title = Texts.Get("FilesToChange", project, files.Count);
        var deleted = files.Count(file => file.Change == "delete");
        Deleted.Text = Texts.Get("FilesToDelete", deleted);
        Deleted.Visibility = deleted > 0 ? Visibility.Visible : Visibility.Collapsed;
        Files.ItemsSource = files.OrderBy(file => file.Change != "delete").Select(file => $"{Texts.Get("File_" + file.Change)}: {file.Path}").ToList();
    }

    private void OnChange(object sender, RoutedEventArgs e) => DialogResult = true;
}
