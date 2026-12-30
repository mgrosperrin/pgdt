# What the CI integrations share

The GitHub Actions (`actions/`) and the Azure Pipelines tasks (`integrations/azure-pipelines/`) do the same work. It is here, without any dependency. Each side gives a `Host`: how to read an input, to keep a file, to hide a secret. See [docs/agents/ci-integrations.md](../../docs/agents/ci-integrations.md).
