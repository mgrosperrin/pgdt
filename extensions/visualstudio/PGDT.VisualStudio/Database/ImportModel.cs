using System.Text.RegularExpressions;

namespace PGDT.VisualStudio.Database;

/// <summary>What the import dialog does: it makes a project from a database.</summary>
internal sealed class ImportModel(Pgdt pgdt) : Worker
{
    /// <summary>The ways to put scripts in folders.</summary>
    public static IReadOnlyList<string> Layouts { get; } = ["by-schema-kind", "by-kind", "by-schema"];

    private Connection? _connection;
    private string _name = "";
    private string _folder = "";
    private string _layout = Layouts[0];

    public Connection? Connection
    {
        get => _connection;
        set
        {
            // The name of the database, until a person writes another one.
            if (_name == "" || _name == _connection?.Database)
            {
                _name = value?.Database ?? "";
            }

            _connection = value;
            Changed();
        }
    }

    public string Name
    {
        get => _name;
        set
        {
            _name = value;
            Changed();
        }
    }

    /// <summary>The folder that gets the one of the project.</summary>
    public string Folder
    {
        get => _folder;
        set
        {
            _folder = value;
            Changed();
        }
    }

    public string Layout
    {
        get => _layout;
        set
        {
            _layout = value;
            Changed();
        }
    }

    public string ConnectionName => _connection?.Name ?? Texts.Get("Choose");

    public bool CanChange => !IsBusy;

    /// <summary>What went wrong, or what the project has.</summary>
    public string Text => Error ?? string.Join(Environment.NewLine, new[] { Outcome ?? "" }.Concat(Unsupported));

    public bool HasText => Text != "";

    public bool CanImport => !IsBusy && _connection is not null && Path.IsPathRooted(_folder) && Regex.IsMatch(_name, """^[^\\/:*?"<>|]*[^\\/:*?"<>|. ]$""");

    /// <summary>The file of the new project, after a success.</summary>
    public string? Project { get; private set; }

    /// <summary>How many files the project has, and what could not be taken.</summary>
    public string? Outcome { get; private set; }

    public IReadOnlyList<string> Unsupported { get; private set; } = [];

    /// <summary>Whether the project has the whole database: there is nothing more to read.</summary>
    public bool IsComplete => Project is not null && Unsupported.Count == 0;

    public async Task<bool> RunAsync()
    {
        if (!CanImport)
        {
            return false;
        }

        var (name, folder) = (_name, Path.Combine(_folder, _name));
        return await WorkAsync(Texts.Get("Importing", _connection!.Name), async (progress, cancellationToken) =>
        {
            var (connection, passwords) = await pgdt.SidesAsync(("connection", Side.Of(_connection)));
            var result = Pgdt.Check(await pgdt.RunAsync<FilesResult>(["import", "--output-directory", folder, "--name", name, "--layout", _layout, .. connection], passwords, progress, cancellationToken));
            Project = Path.Combine(folder, name + ".pgproj");
            Unsupported = [.. result.Unsupported.Select(item => item.Message)];
            Outcome = Texts.Get("Imported", name, result.Files.Count, Unsupported.Count);
        });
    }
}
