---
status: accepted
---

# The language server uses StreamJsonRpc and its own types for the protocol

Visual Studio and VS Code share one language server, in C#, because it needs the compiler of PGDT in memory. Both speak the Language Server Protocol (LSP), so the server needs JSON-RPC, and types for the messages.

- **StreamJsonRpc** carries the messages, with `System.Text.Json`. Microsoft maintains it, Visual Studio itself uses it, and its licence is MIT. It gives ordering, cancellation and errors, which are the difficult part.
- **The types are ours**: some 40 small records in `PGDT.LanguageServer/Protocol`, with only what PGDT reads or writes.
- **The server is a program of its own for each platform**, without .NET on the machine of the user. It is not compressed and is compiled in advance (ReadyToRun): it starts in about 0.2 s.

## Considered options

- **`Microsoft.VisualStudio.LanguageServer.Protocol`** for the types. The last public version is from 2022, it needs Newtonsoft.Json, and its licence is not an open source one.
- **OmniSharp's `LanguageServer`** library. It has everything, but it brings its own dependency injection, mediator and reactive libraries, releases are rare, and what the server does with order and cancellation is hidden.
- **Everything ourselves.** Framing and ids are easy, but cancellation, errors and closed connections are not.

## Consequences

- A new method of LSP needs its records. That is a few lines, and the compiler checks them.
- Nothing checks the names of the fields against the specification, so the tests use a client that only knows JSON, and a scripted session with the library of VS Code is part of the work on the protocol ([language-server.md](../agents/language-server.md#tests)).
- StreamJsonRpc brings formatters that the server does not use (MessagePack, Newtonsoft.Json). They make the program some megabytes larger.
