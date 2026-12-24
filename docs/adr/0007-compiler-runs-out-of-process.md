---
status: accepted
---

# The MSBuild build task launches the compiler as a separate process

The SDK's MSBuild task is a thin assembly that runs `pgdt compile` as a child process and relays its diagnostics in MSBuild's `file(line,col): error PGDT####: message` format. The compiler itself never loads inside MSBuild.

## Why

Visual Studio's MSBuild runs on .NET Framework while `dotnet build` runs on modern .NET, and the parser is a native library. Out of process, the compiler targets one runtime, loads its native dependencies without conflicts, and the Error List, VS Code problem matchers and CI logs understand its output without extra code.

## Consequences

A .NET runtime must be discoverable at build time (`DOTNET_HOST_PATH`, which both `dotnet` and Visual Studio provide). The SDK package carries the compiler binaries. Process start-up adds a fixed cost per build, accepted.
