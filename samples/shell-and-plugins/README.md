# A shell and its plugins

An application with plugins, in one database. The guide [A shell and its plugins](../../docs/user/guides/shell-and-plugins.md) explains the pattern.

| Project | What it has |
|---|---|
| `Shell` | The schema `shell`, with the users that everyone needs. It is packed as the NuGet package `Sample.Shell.Db` |
| `Billing`, `Planning` | Two plugins. Each has a schema of its own, and foreign keys to the shell |
| `All` | Everything in one package, for tests and for a new installation |

Try it:

```
dotnet pack Shell --output feed
dotnet build Shell.slnx
```

The first command puts the NuGet package in the folder `feed`, which `nuget.config` names. In real life, it goes to the feed of your company, and each plugin has its own repository.

Then deploy, the shell first:

```
pgdt publish --source Shell/bin/Release/Shell.pgpac --target "Host=localhost;Database=sample"
pgdt publish --source Billing/bin/Debug/Billing.pgpac --target "Host=localhost;Database=sample"
```

`global.json` has the version of the SDK. No version is released yet: run `eng/build.sh local-feed` in this repository first, and add `../../artifacts/local-feed` to the sources of `nuget.config`.
