using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.VisualStudio.PlatformUI;
using PGDT.VisualStudio.Database;

namespace PGDT.VisualStudio.Windows;

/// <summary>Asks the parts of a connection. A password goes to the safe of Windows, or stays until Visual Studio closes.</summary>
internal sealed partial class ConnectionDialog : DialogWindow
{
    private static readonly string[] Kinds = ["password", "entra"];
    private readonly Connections _connections;
    private readonly Connection? _old;
    private readonly bool _onlyPassword;

    /// <param name="connections">The connections that are saved.</param>
    /// <param name="old">The one to change, or nothing for a new one.</param>
    /// <param name="onlyPassword">Whether only its password is missing.</param>
    public ConnectionDialog(Connections connections, Connection? old, bool onlyPassword = false)
    {
        (_connections, _old, _onlyPassword) = (connections, old, onlyPassword);
        InitializeComponent();
        SslMode.ItemsSource = Connection.SslModes;
        Auth.ItemsSource = new[] { Texts.Get("AuthPassword"), "Microsoft Entra ID" };
        ConnectionName.Text = old?.Name ?? "";
        Host.Text = old?.Host ?? "localhost";
        Port.Text = (old?.Port ?? 5432).ToString(CultureInfo.InvariantCulture);
        DatabaseName.Text = old?.Database ?? "postgres";
        User.Text = old?.User ?? "postgres";
        SslMode.SelectedItem = old?.SslMode ?? Connection.SslModes[0];
        Auth.SelectedIndex = Array.IndexOf(Kinds, old?.Auth ?? Kinds[0]);
        PasswordNote.Visibility = old is not null && connections.PasswordOf(old.Id) is not null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var box in new Control[] { ConnectionName, Host, Port, DatabaseName, User, SslMode, Auth })
        {
            box.IsEnabled = !onlyPassword;
        }

        Loaded += (_, _) => (onlyPassword ? (Control)Password : ConnectionName).Focus();
        OnText(this, null);
    }

    /// <summary>What the person wrote, once it is saved.</summary>
    public Connection? Result { get; private set; }

    private int PortNumber => int.TryParse(Port.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port is > 0 and < 65536 ? port : 0;

    private void OnText(object sender, TextChangedEventArgs? e)
    {
        // The other boxes do not exist yet when the first one gets its text.
        if (Ok is not null && User is not null)
        {
            // A profile and a comparison find a connection by its name.
            var isNew = _connections.Named(ConnectionName.Text.Trim()) is not { } other || other.Id == _old?.Id;
            Ok.IsEnabled = isNew && PortNumber > 0 && new[] { ConnectionName, Host, DatabaseName, User }.All(box => box.Text.Trim() != "");
        }
    }

    private void OnAuth(object sender, SelectionChangedEventArgs e) =>
        PasswordArea.Visibility = PasswordLabel.Visibility = Auth.SelectedIndex == 0 ? Visibility.Visible : Visibility.Collapsed;

    private void OnOk(object sender, RoutedEventArgs e) => DatabaseServices.Try(Save);

    private void Save()
    {
        var connection = new Connection(_old?.Id ?? Guid.NewGuid().ToString("N"), ConnectionName.Text.Trim(), Host.Text.Trim(), PortNumber, DatabaseName.Text.Trim(), User.Text.Trim(), (string)SslMode.SelectedItem, Kinds[Auth.SelectedIndex]);
        if (!_onlyPassword)
        {
            _connections.Save(connection);
        }

        // Nothing: the old one stays, or pgdt asks for it. PostgreSQL can accept an empty one.
        if (connection.Auth == "password" && (Password.SecurePassword.Length > 0 || _onlyPassword))
        {
            _connections.SetPassword(connection.Id, Password.Password, SavePassword.IsChecked == true);
        }

        Result = connection;
        DialogResult = true;
    }
}
