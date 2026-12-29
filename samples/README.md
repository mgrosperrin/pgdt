# Samples

| Sample | What it shows |
|---|---|
| [`shop`](shop) | One schema: the project of [Getting started](../docs/user/getting-started.md), and a [publish profile](shop/production.publish.json) |
| [`multi-schema`](multi-schema) | Two projects, three schemas, a reference between projects, and a rename kept in a [refactorlog](../docs/user/reference/refactorlog.md) |
| [`similar-documents`](similar-documents) | An extension, pgvector: its type, its operators and its index |
| [`shell-and-plugins`](shell-and-plugins) | An application shell, two plugins and a project that merges them, with NuGet packages |

Build one with `dotnet build` in its folder. PGDT is not on nuget.org yet: [build its packages first](../docs/agents/sdk-and-package.md#try-the-sdk).

For CI: workflows of [GitHub Actions](github-actions), which [a guide](../docs/user/guides/ci-github-actions.md) explains, and pipelines of [Azure DevOps](../integrations/azure-pipelines/samples).
