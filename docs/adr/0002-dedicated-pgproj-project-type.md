---
status: accepted
---

# Use a dedicated `.pgproj` project type backed by an MSBuild SDK

A Database project is a `.pgproj` file using `<Project Sdk="PGDT.Sdk/x.y.z">`. The SDK owns all targets, so `dotnet build`, `msbuild`, VS Code tasks and CI all build it the same way, and the SDK is independent of the project file extension.

## Considered options

- **`.csproj` with `Sdk="PGDT.Sdk"`** (the MSBuild.Sdk.SqlProj approach): opens everywhere with no IDE registration. Rejected by the owner in favour of a dedicated identity.

## Consequences

Visual Studio only opens a custom extension if the extension registers a project type (CPS). This is the riskiest part of the Visual Studio work, so step 26 starts with a spike. If the spike proves the dedicated type unworkable, the fallback is to keep the SDK unchanged and accept `.csproj` as an alternative extension; that would supersede this ADR.
