# Build and deploy with Azure Pipelines

The extension **PostgreSQL Data Tools** adds five tasks that run [`pgdt`](../reference/cli.md). Each one installs it when it is not there.

| Task | |
|---|---|
| [`PgdtInstall@1`](#pgdtinstall) | Installs the command line, for your own commands |
| [`PgdtBuild@1`](#pgdtbuild) | Checks the scripts of a project and makes its [package](../reference/package-format.md) |
| [`PgdtReport@1`](#pgdtreport) | Says what a deployment would change |
| [`PgdtScript@1`](#pgdtscript) | Writes the SQL script of a deployment |
| [`PgdtPublish@1`](#pgdtpublish) | Deploys the package |

An administrator of the organization installs the extension from the Visual Studio Marketplace. The agents can be on Linux, Windows or macOS, with version 4.248 or later. `PgdtBuild`, and any task that you give a project and not a package, need the .NET SDK: `UseDotNet@2` installs it.

## Check a pull request

```yaml
steps:
  - task: UseDotNet@2
    inputs:
      version: 11.0.x
  - task: PgdtBuild@1
    name: build
    inputs:
      project: Shop/Shop.pgproj
  - task: PgdtReport@1
    inputs:
      package: $(build.package)
      connection: service
      serviceConnection: shop-test
```

The run shows each error of the scripts with its file and its line. The report is in the tab **Extensions** of the run.

## Deploy in stages

Build once, then deploy the same package everywhere. The [sample](../../../integrations/azure-pipelines/samples/staged-publish.yml) has three stages:

1. **Build** makes the package and keeps it in the artifact `pgdt-package`.
2. **Report** compares it with the production database, with a role that [can only connect](connecting.md#rights).
3. **Production** is a `deployment` job with an `environment`. In **Pipelines**, **Environments**, open it, then **Approvals and checks**, and add an approval: the pipeline waits until someone has read the report. The check **Exclusive lock** stops two deployments at the same time.

`PgdtPublish` compares again when it starts: what it does is right even if the database changed after the report. It does not destroy data unless you set `allowDataLoss`.

A team that runs scripts by hand can keep the one of [`PgdtScript`](../../../integrations/azure-pipelines/samples/script-for-approval.yml).

## Connect

The input `connection` has three values.

### `service`: a service connection

In **Project settings**, **Service connections**, add one of the type **PostgreSQL (PGDT)**: server, port, database, user, password and [SSL mode](connecting.md#ssl). Azure DevOps keeps the password, and you choose the pipelines that can use it. Give its name in `serviceConnection`.

### `string`: a connection string

`connectionString` is a [connection string](connecting.md#the-connection-string). Keep it in a secret variable, such as `$(ShopConnection)`: never write a password in the pipeline.

### `entra`: no password

Azure Database for PostgreSQL accepts [Microsoft Entra ID](connecting.md#microsoft-entra-id):

1. Add a service connection of the type **Azure Resource Manager**, with **workload identity federation**. Its application needs no right in Azure.
2. In the database, [create the role](https://learn.microsoft.com/azure/postgresql/flexible-server/how-to-manage-azure-ad-users) of this application, and give it the rights that the deployment needs.
3. Name the service connection in `azureSubscription`. The connection string has no password:

```yaml
  - task: PgdtPublish@1
    inputs:
      package: $(Pipeline.Workspace)/pgdt-package/Shop.pgpac
      connection: entra
      azureSubscription: shop-azure
      connectionString: Host=shop.postgres.database.azure.com;Database=shop;Username=shop-deployer
```

A service connection with a secret, or with the managed identity of the agent, works too. One with a certificate does not.

### What stays secret

A password is never in an argument, a log, a summary or an artifact. `pgdt` gets the variables of PostgreSQL such as `PGSSLMODE`, its own ones and those that a program needs. It gets the other variables of the job only when it has to build a project. With the variable `System.Debug`, the log shows the inputs: Azure hides those that come from secret variables, and only those.

## The tasks

`artifact` is the name of the pipeline artifact that keeps the result: two jobs of a run cannot use the same. Empty, there is none.

`version` is the version of `pgdt`, such as `1.2.0`. Without it, a task uses the `pgdt` that is there, or else installs its own version. The checksum of a download is always checked.

The outputs are variables of the step. Give it a `name`, such as `build`, then write `$(build.package)`.

### PgdtInstall

| Input | |
|---|---|
| `version` | The version to install. Without it, the one of the task |
| `downloadUrl` | The folder of the releases, for an agent that cannot reach github.com |

Output: `path`, the program. It is in the `PATH` of the next steps.

### PgdtBuild

| Input | Default | |
|---|---|---|
| `project` | | **Required.** The project (`.pgproj`) |
| `configuration` | `Release` | |
| `pack` | `false` | Also makes a [NuGet package](packages-and-references.md) |
| `sarif` | `false` | Also writes the problems to a SARIF file, in the artifact `CodeAnalysisLogs`, where extensions that show such files look |
| `artifact` | `pgdt-package` | For the package. The NuGet package goes to the same name with `-nuget` |
| `version` | | |

Outputs: `package`, `nugetPackage` and `sarif`, the paths of the files.

**Private feeds.** For packages in Azure Artifacts, name the feed in a `nuget.config`, and run `NuGetAuthenticate@1` before `PgdtBuild`.

### Inputs of PgdtReport, PgdtScript and PgdtPublish

| Input | |
|---|---|
| `package` | **Required.** The package (`.pgpac`), or a project |
| `connection`, `serviceConnection`, `connectionString`, `azureSubscription` | See [Connect](#connect) |
| `profile` | A [publish profile](../reference/publish-profile.md). The other inputs win over it |
| `variables` | Values for the scripts, one `name=value` on each line |
| `include`, `exclude`, `selectionFile` | The ids of [some differences only](deploying.md), one on each line |
| `allowDataLoss` | Accepts to destroy data |
| `options` | Any other [option](../reference/cli.md#script), one on each line, such as `--ignore-owner` |

### PgdtReport

`failOnChanges` fails when there is something to deploy, to find what someone changed by hand. `artifact` is `pgdt-report` without another name. Outputs: `report`, a file in Markdown, and `hasChanges`.

### PgdtScript

`outputFile` is the script to write. Without it, it is a temporary file. `artifact` keeps it. Output: `script`.

The script has the values of `variables`. When one is a secret, do not keep the script in an artifact: Azure hides nothing there, and anyone who can see the run can read it.

### PgdtPublish

| Input | |
|---|---|
| `dryRun` | Runs everything, then cancels it |
| `lockTimeout`, `statementTimeout`, `commandTimeout` | In seconds |

Output: `outcome`, which is `published`, `tried` (with `dryRun`), `nothingToDo`, `blocked` (it would destroy data) or `failed`.

## Language

The labels follow the language of Azure DevOps when there is a translation: today, there is only English. The messages of `pgdt` follow the variable [`PGDT_UI_LANGUAGE`](../reference/cli.md#options-of-all-commands).
