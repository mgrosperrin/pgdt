using System.Collections.Concurrent;
using System.Text.Json.Nodes;

namespace PGDT.LanguageServer.Tests;

/// <summary>Projects in a folder, the server that serves them, and what a client can do.</summary>
internal sealed class TestWorkspace : IProjectEvaluator, IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, (string? Name, int Version, string[] References)> _projects = new();
    private readonly List<TestClient> _clients = [];
    private int _evaluations;

    /// <param name="delay">How long the server waits after a change: less than for people.</param>
    public TestWorkspace(TimeSpan? delay = null)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("pgdt été ").FullName;
        Log = ServerLog.Create(Path.Combine(Directory, "server.log"));
        Server = new(this, Log.Write, delay ?? TimeSpan.FromMilliseconds(20));
    }

    public string Directory { get; }

    public ServerLog Log { get; }

    public Workspace Server { get; }

    /// <summary>How many times MSBuild would have been called.</summary>
    public int Evaluations => _evaluations;

    /// <summary>When set, the next evaluations wait for it.</summary>
    public Task Gate { get; set; } = Task.CompletedTask;

    /// <summary>Whether the projects have the refactorlogs of their folders.</summary>
    public bool HasLogs { get; set; } = true;

    /// <summary>The path of a file, as the system writes it: with <c>\</c> on Windows.</summary>
    public string this[string path] => Path.GetFullPath(path, Directory);

    public string Uri(string path) => FilePath.ToUri(this[path]);

    /// <summary>Writes a file.</summary>
    public TestWorkspace File(string path, string text)
    {
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(this[path])!);
        System.IO.File.WriteAllText(this[path], text);
        return this;
    }

    /// <summary>Writes a project, which has all the scripts of its folder and the Packages of other projects.</summary>
    /// <param name="path">The project file.</param>
    /// <param name="references">Each is a path from the workspace, with <c>:merge</c> after it or not.</param>
    public TestWorkspace Project(string path, params string[] references)
    {
        _projects[this[path]] = (null, 18, references);
        return File(path, "<Project />");
    }

    /// <summary>Declares roles in the only project.</summary>
    public TestWorkspace Roles(params string[] names)
    {
        var (path, content) = _projects.Single();
        return Project(Path.GetRelativePath(Directory, path), [.. content.References, .. names.Select(name => $"role:{name}")]);
    }

    /// <summary>Makes MSBuild refuse a project.</summary>
    public TestWorkspace Broken(string path)
    {
        _projects.TryRemove(this[path], out _);
        return File(path, "<Project");
    }

    public async Task<Evaluation> EvaluateAsync(string project, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _evaluations);
        await Gate.WaitAsync(cancellationToken);
        if (!_projects.TryGetValue(project, out var content))
        {
            return new(null, LanguageServerMessages.ProjectBuildTool("error MSB4025: x"));
        }

        var folder = Path.GetDirectoryName(project)!;
        var name = Path.GetFileNameWithoutExtension(project);
        var manifest = new JsonObject
        {
            ["schemaVersion"] = 1,
            ["projectDirectory"] = folder,
            ["output"] = $"obj/{name}.pgpac",
            ["name"] = name,
            ["version"] = "1.0.0",
            ["properties"] = new JsonObject { ["postgresVersion"] = content.Version },
            ["items"] = new JsonArray([.. System.IO.Directory.GetFiles(folder, "*.sql", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
                .Select(file => new JsonObject { ["kind"] = Path.GetFileName(Path.GetDirectoryName(file)) == "after" ? "postDeploy" : "build", ["path"] = Path.GetRelativePath(folder, file).Replace('\\', '/') })
                .Concat(System.IO.Directory.GetFiles(folder, "*.refactorlog.json").Where(_ => HasLogs).Select(file => new JsonObject { ["kind"] = "refactorlog", ["path"] = Path.GetFileName(file) }))]),
            ["references"] = new JsonArray([.. content.References.Select(reference => reference.StartsWith("extension:", StringComparison.Ordinal)
                ? new JsonObject { ["kind"] = "extension", ["name"] = reference["extension:".Length..] }
                : reference.StartsWith("role:", StringComparison.Ordinal) ? new JsonObject { ["kind"] = "role", ["name"] = reference["role:".Length..] }
                : new JsonObject { ["kind"] = "package", ["path"] = this[reference.Split(':')[0]], ["mode"] = reference.EndsWith(":merge", StringComparison.Ordinal) ? "merge" : "external" })]),
        };
        var path = Path.Combine(folder, "obj", $"{name}.json");
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await System.IO.File.WriteAllTextAsync(path, manifest.ToJsonString(), cancellationToken);
        return new(path);
    }

    /// <summary>Starts a client that opens the workspace.</summary>
    public async Task<TestClient> ConnectAsync(string? locale = null, JsonNode? capabilities = null, object? options = null)
    {
        var client = new TestClient(this);
        _clients.Add(client);
        client.Capabilities = await client.CallAsync("initialize", new { processId = 1, locale, rootUri = (string?)null, capabilities = capabilities ?? new JsonObject(), initializationOptions = options, workspaceFolders = new[] { new { uri = FilePath.ToUri(Directory), name = "test" } } });
        await client.NotifyAsync("initialized", new { });
        await client.SettleAsync();
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var client in _clients)
        {
            await client.DisposeAsync();
        }

        await Server.DisposeAsync();
        Log.Dispose();
        System.IO.Directory.Delete(Directory, recursive: true);
    }
}
