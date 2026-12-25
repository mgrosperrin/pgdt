namespace PGDT.LanguageServer.Protocol;

/// <summary>What PGDT adds to the Language Server Protocol, described in docs/agents/language-server.md.</summary>
internal static class PgdtProtocol
{
    /// <summary>It changes when a client has to change. New fields can come without it.</summary>
    public const int Version = 1;

    /// <summary>The scheme of the documents that are in a Package, and not on the disk.</summary>
    public const string PackageScheme = "pgdt-package";
}

/// <summary>A value that never changes, and its text for people.</summary>
internal sealed record Labeled(string Id, string Label);

internal sealed record ProjectParams(string Project);

internal sealed record ProjectList(int ProtocolVersion, ProjectInfo[] Projects);

internal sealed record ProjectInfo(string Uri, string Name, Labeled State);

/// <summary>What the project has, for a tree.</summary>
internal sealed record ProjectModelResult(ProjectInfo Project, SchemaNode[] Schemas, ReferenceNode[] References);

/// <summary>A schema, or what is in none when <c>name</c> is absent.</summary>
internal sealed record SchemaNode(string? Name, string Label, KindNode[] Kinds);

internal sealed record KindNode(Labeled Kind, ElementNode[] Elements);

internal sealed record ElementNode(string Id, string Name, Labeled Kind, Location? Location, ElementNode[]? Children);

internal sealed record ReferenceNode(Labeled Kind, string Name, string? Version, Labeled? Mode, Labeled? Source, string? NuGetId, string? ProjectUri);

/// <summary>Whether the project can be built, and whether its Package is the one of the scripts.</summary>
internal sealed record BuildStatus(ProjectInfo Project, int Errors, int Warnings, string? Output, bool IsOutputCurrent, int PostgresVersion);

internal sealed record ElementParams(string Project, string Element);

internal sealed record ElementScript(string Script);

internal sealed record PackageDocumentParams(string Uri);

internal sealed record PackageDocument(string Text);

/// <summary>Where the old name of something still is, after a rename that could not check these places.</summary>
internal sealed record RenamePlaces(string Element, Location[] Places);
