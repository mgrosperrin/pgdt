using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>The connections that a person saved.</summary>
internal sealed partial class ConnectionsDialog : DialogWindow
{
    private readonly Connections _connections;

    public ConnectionsDialog(Connections connections)
    {
        _connections = connections;
        InitializeComponent();
        Read(null);
    }

    private Connection? Selected => List.SelectedItem as Connection;

    private void Read(string? selected)
    {
        List.ItemsSource = _connections.All;
        List.SelectedItem = _connections.All.FirstOrDefault(connection => connection.Id == selected);
        Edit.IsEnabled = Delete.IsEnabled = Selected is not null;
    }

    private void OnSelected(object sender, SelectionChangedEventArgs e) => Edit.IsEnabled = Delete.IsEnabled = Selected is not null;

    private void OnAdd(object sender, RoutedEventArgs e) => Open(null);

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Selected is { } connection)
        {
            Open(connection);
        }
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (Selected is { } connection && MessageDialog.Show(Texts.Get("ConnectionsTitle"), Texts.Get("DeleteConnection", connection.Name), MessageDialogCommandSet.OkCancel) == MessageDialogCommand.Ok)
        {
            _connections.Delete(connection.Id);
            Read(null);
        }
    }

    private void Open(Connection? connection)
    {
        var dialog = new ConnectionDialog(_connections, connection);
        dialog.ShowModal();
        Read(dialog.Result?.Id ?? connection?.Id);
    }
}
