# Build and deploy with GitHub Actions

Five actions run [`pgdt`](../reference/cli.md) in a workflow. Each one installs it when it is not there.

| Action | |
|---|---|
| [`setup-pgdt`](#setup-pgdt) | Installs the command line, for your own commands |
| [`build`](#build) | Checks the scripts of a project and makes its [package](../reference/package-format.md) |
| [`report`](#report) | Says what a deployment would change |
| [`script`](#script) | Writes the SQL script of a deployment |
| [`publish`](#publish) | Deploys the package |

They work on Linux, Windows and macOS. `build`, and any action that you give a project and not a package, need the .NET SDK: `actions/setup-dotnet` installs it.

## Check a pull request

Build the project, and write in the pull request what it would change in the test database:

```yaml
name: Database
on: pull_request
permissions:
  contents: read
  pull-requests: write
jobs:
  check:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v5
      - uses: actions/setup-dotnet@v5
        with:
          dotnet-version: 11.0.x
      - id: build
        uses: mgrosperrin/pgdt/actions/build@v1
        with:
          project: Shop/Shop.pgproj
      - uses: mgrosperrin/pgdt/actions/report@v1
        with:
          package: ${{ steps.build.outputs.package }}
          connection: ${{ secrets.TEST_CONNECTION }}
          comment: true
```

The errors of the scripts are on their lines in the pull request. The next run replaces the comment. GitHub gives no secret and no right to write to a pull request from a fork: only the build works there.

## Deploy in stages

Build once, then deploy the same package everywhere. A GitHub [environment](https://docs.github.com/actions/deployment/targeting-different-environments/using-environments-for-deployment) named `production`, with required reviewers, stops the workflow until someone has read the report:

```yaml
name: Deploy the database
on:
  push:
    branches: [main]
jobs:
  build:
    runs-on: ubuntu-latest
    steps:
      - uses: actions/checkout@v5
      - uses: actions/setup-dotnet@v5
        with:
          dotnet-version: 11.0.x
      - uses: mgrosperrin/pgdt/actions/build@v1
        with:
          project: Shop/Shop.pgproj

  report:
    needs: build
    runs-on: ubuntu-latest
    steps:
      - uses: actions/download-artifact@v5
        with:
          name: pgdt-package
      - uses: mgrosperrin/pgdt/actions/report@v1
        with:
          package: Shop.pgpac
          connection: ${{ secrets.PRODUCTION_READER }}

  publish:
    needs: report
    runs-on: ubuntu-latest
    environment: production
    concurrency: production-database
    steps:
      - uses: actions/download-artifact@v5
        with:
          name: pgdt-package
      - uses: mgrosperrin/pgdt/actions/publish@v1
        with:
          package: Shop.pgpac
          connection: ${{ secrets.SHOP_CONNECTION }}
          lock-timeout: 10
```

The report needs a role that [can only connect](connecting.md#rights). `publish` compares again when it starts: what it does is right even if the database changed after the report. It does not destroy data unless you set `allow-data-loss`.

## Connect

`connection` is a [connection string](connecting.md#the-connection-string). Keep it in a secret, with its password or with `password` apart. The actions take the password out of it, and give it to `pgdt` in a variable: it is never in an argument, a log, a summary, a comment or an artifact.

The [variables of PostgreSQL](connecting.md#the-connection-string), such as `PGSSLMODE`, work too, and `PGHOST` can replace `connection`. `pgdt` gets them, its own ones and those that a program needs. It gets the other variables of the job only when it has to build a project.

### Without a password

Azure Database for PostgreSQL accepts [Microsoft Entra ID](connecting.md#microsoft-entra-id). GitHub vouches for the job, so there is no password to keep:

1. In Microsoft Entra ID, register an application. In **Certificates & secrets**, **Federated credentials**, add one for GitHub Actions with your repository and the environment `production`.
2. In the database, [create the role](https://learn.microsoft.com/azure/postgresql/flexible-server/how-to-manage-azure-ad-users) of this application, and give it the rights that the deployment needs.
3. Give the job the permission `id-token: write`, and the two ids, which are not secret:

```yaml
  publish:
    environment: production
    permissions:
      contents: read
      id-token: write
    steps:
      # ...
      - uses: mgrosperrin/pgdt/actions/publish@v1
        with:
          package: Shop.pgpac
          connection: Host=shop.postgres.database.azure.com;Database=shop;Username=shop-deployer
          auth: entra
          azure-client-id: ${{ vars.AZURE_CLIENT_ID }}
          azure-tenant-id: ${{ vars.AZURE_TENANT_ID }}
```

Without the two ids, `auth: entra` uses the identity of `azure/login` or of the machine.

## The actions

A value that is true or false is written `true` or `false`. `artifact` is the name of the artifact that keeps the result: two jobs of a run cannot use the same. Empty, there is none.

`version` is the version of `pgdt`, such as `1.2.0`. Without it, an action uses the `pgdt` that is there, or else installs its own version. The checksum of a download is always checked.

### setup-pgdt

| Input | |
|---|---|
| `version` | The version to install. Without it, the one of the action |
| `download-url` | The folder of the releases, for a machine that cannot reach github.com |

Output: `path`, the program. It is in the `PATH` of the next steps.

### build

| Input | Default | |
|---|---|---|
| `project` | | **Required.** The project (`.pgproj`) |
| `configuration` | `Release` | |
| `pack` | `false` | Also makes a [NuGet package](packages-and-references.md) |
| `sarif` | `false` | Also writes the problems to a SARIF file |
| `artifact` | `pgdt-package` | For the package. The NuGet package goes to the same name with `-nuget` |
| `version` | | |

Outputs: `package`, `nuget-package` and `sarif`, the paths of the files. For the tab **Security** of the repository:

```yaml
    permissions:
      contents: read
      security-events: write
    steps:
      # ...
      - id: build
        uses: mgrosperrin/pgdt/actions/build@v1
        with:
          project: Shop/Shop.pgproj
          sarif: true
      - if: ${{ !cancelled() && steps.build.outputs.sarif }}
        uses: github/codeql-action/upload-sarif@v4
        with:
          sarif_file: ${{ steps.build.outputs.sarif }}
```

**Private feeds.** The build gets the variables of the job, so a `nuget.config` can name one. For GitHub Packages:

```xml
<configuration>
  <packageSources>
    <add key="github" value="https://nuget.pkg.github.com/your-organization/index.json" />
  </packageSources>
  <packageSourceCredentials>
    <github>
      <add key="Username" value="x" />
      <add key="ClearTextPassword" value="%FEED_TOKEN%" />
    </github>
  </packageSourceCredentials>
</configuration>
```

Then give the step `env: { FEED_TOKEN: "${{ secrets.GITHUB_TOKEN }}" }`, and the job the permission `packages: read`.

### Inputs of report, script and publish

| Input | |
|---|---|
| `package` | **Required.** The package (`.pgpac`), or a project |
| `connection`, `password` | See [Connect](#connect). Without `connection`: the target of the profile |
| `auth`, `azure-client-id`, `azure-tenant-id` | See [Without a password](#without-a-password) |
| `profile` | A [publish profile](../reference/publish-profile.md). The other inputs win over it |
| `variables` | Values for the scripts, one `name=value` on each line |
| `include`, `exclude`, `selection-file` | The ids of [some differences only](deploying.md), one on each line |
| `allow-data-loss` | Accepts to destroy data |
| `options` | Any other [option](../reference/cli.md#script), one on each line, such as `--ignore-owner` |

### report

| Input | Default | |
|---|---|---|
| `fail-on-changes` | `false` | Fails when there is something to deploy, to find what someone changed by hand |
| `comment` | `false` | Also writes the report in a comment of the pull request |
| `comment-id` | `default` | A name, when a pull request has several reports |
| `github-token` | the one of the job | Writes the comment. The next run replaces the comments of the same user |
| `artifact` | `pgdt-report` | |

Outputs: `report`, a file in Markdown, and `has-changes`. The report is always in the summary of the run.

### script

| Input | |
|---|---|
| `output-file` | The script to write. Without it, a temporary file |
| `artifact` | An artifact that keeps the script. Without it, none |

Output: `script`, the file.

The script has the values of `variables`. When one is a secret, do not keep the script in an artifact: GitHub hides nothing there, and anyone who can see the run can read it.

### publish

| Input | |
|---|---|
| `dry-run` | Runs everything, then cancels it |
| `lock-timeout`, `statement-timeout`, `command-timeout` | In seconds |

Output: `outcome`, which is `published`, `tried` (with `dry-run`), `nothingToDo`, `blocked` (it would destroy data) or `failed`.

## Versions

`@v1` follows all versions 1.x. A tag such as `@v1.2.0` stays the same, and so does the `pgdt` that it installs. To be sure that nobody can change what you run, write the full id of a commit.

The texts of the actions are in English. The messages of `pgdt` follow the variable [`PGDT_UI_LANGUAGE`](../reference/cli.md#options-of-all-commands).
