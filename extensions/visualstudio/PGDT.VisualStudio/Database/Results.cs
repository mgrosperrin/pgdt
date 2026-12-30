namespace PGDT.VisualStudio.Database;

// What pgdt writes with --output json, as far as the extension reads it: docs/user/reference/output-formats.md.

/// <summary>A text of pgdt, in the language of Visual Studio.</summary>
internal record Said(string MessageId, string Message);

/// <summary>A Diagnostic.</summary>
internal sealed record Problem(string MessageId, string Message, string Code, string Severity) : Said(MessageId, Message);

/// <summary>What every command writes.</summary>
internal record Result
{
    public IReadOnlyList<Problem> Diagnostics { get; init; } = [];

    public IEnumerable<string> Errors => Diagnostics.Where(problem => problem.Severity == "error").Select(problem => problem.Message);
}

internal sealed record CompareResult : Result
{
    public CompareSummary Summary { get; init; } = new(0, 0, 0, 0);

    public IReadOnlyList<Difference> Differences { get; init; } = [];

    public IReadOnlyList<Unverifiable> Unverifiable { get; init; } = [];
}

internal sealed record CompareSummary(int Create, int Alter, int Rename, int Drop);

internal sealed record Unverifiable(string MessageId, string Message, string Element) : Said(MessageId, Message);

/// <summary>A Difference. Its kind is create, alter, rename or drop.</summary>
internal sealed record Difference(string MessageId, string Message, string Id, string Kind, string Element) : Said(MessageId, Message)
{
    public IReadOnlyList<Said> Properties { get; init; } = [];

    public IReadOnlyList<Risk> Risks { get; init; } = [];

    public IReadOnlyList<Difference> Children { get; init; } = [];

    public Scripts? Scripts { get; init; }
}

/// <summary>Something to know before a deployment. The kind is the id of its family, such as dataLoss.</summary>
internal sealed record Risk(string Kind, string Message);

/// <summary>How the target (before) and the source (after) define an object.</summary>
internal sealed record Scripts(string? Before, string? After);

internal sealed record ReportResult : Result
{
    public ReportSummary Summary { get; init; } = new(0, 0, 0, 0, 0, 0);

    public IReadOnlyList<Step> Steps { get; init; } = [];

    public IReadOnlyList<Check> Checks { get; init; } = [];

    /// <summary>What a person agrees with.</summary>
    public string Content => string.Join("\0", Steps.Select(step => $"{step.Sql}\0{step.Message}\0{step.DataLoss?.Message}").Concat(Checks.Select(check => $"{check.Message}\0{check.Passed}")));
}

internal sealed record ReportSummary(int Steps, int Create, int Alter, int Rename, int Drop, int NonTransactional);

internal sealed record Step(string MessageId, string Message, int Number) : Said(MessageId, Message)
{
    public string? Element { get; init; }

    public string? Sql { get; init; }

    public bool NonTransactional { get; init; }

    public Said? DataLoss { get; init; }
}

internal sealed record Check(string MessageId, string Message, bool Passed) : Said(MessageId, Message);

internal sealed record ScriptResult : Result
{
    public string Script { get; init; } = "";

    public int Steps { get; init; }
}

/// <summary>The outcome is published, tried, nothingToDo, blocked or failed.</summary>
internal sealed record PublishResult : Result
{
    public string Outcome { get; init; } = "";

    public int Steps { get; init; }

    public int LastStep { get; init; }
}

internal sealed record FilesResult : Result
{
    public IReadOnlyList<FileChange> Files { get; init; } = [];

    /// <summary>What an import could not take.</summary>
    public IReadOnlyList<Said> Unsupported { get; init; } = [];
}

/// <summary>A file of a project. The change is create, alter or delete.</summary>
internal sealed record FileChange(string Path, string Change);
