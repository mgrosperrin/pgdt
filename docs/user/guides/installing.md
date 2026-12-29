# Install the command line

You need `pgdt` to compare and deploy. Building a project does not need it: the [SDK](../reference/project-file.md) has its own copy.

## With .NET

With the .NET 11 SDK or a later one:

```
dotnet tool install --global PGDT.Tool
pgdt version
```

In a repository, a local tool gives everyone the same version: `dotnet new tool-manifest`, then `dotnet tool install PGDT.Tool`. Run it with `dotnet pgdt`.

## Without .NET

Each release has one archive for each platform, with one program that needs nothing else: `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `linux-musl-x64` (Alpine), `osx-x64` and `osx-arm64`. Extract `pgdt`, and put it in a folder of your `PATH`. `SHA256SUMS` has the checksums.

- The first run extracts its native libraries to a folder of the user, `~/.net`. When this folder cannot be written to, name another one in `DOTNET_BUNDLE_EXTRACT_BASE_DIR`.
- Alpine needs the package `libstdc++`.
- `pgdt` can compare and deploy packages without .NET. To use a project (`.pgproj`) directly, it needs the .NET SDK, which builds it.

## What it sends

Nothing. PGDT has no telemetry, and does not look for a new version. It only talks to the databases that you name, and with [`--auth entra`](connecting.md#microsoft-entra-id) to Azure. The .NET SDK, which builds projects, [has its own telemetry](https://learn.microsoft.com/dotnet/core/tools/telemetry).
