# PostgreSQL Data Tools for GitHub Actions

Build a PostgreSQL database project, say what a deployment would change, and deploy it.

| Action | |
|---|---|
| `setup-pgdt` | Installs the command line `pgdt` |
| `build` | Checks the scripts of a project and makes its package |
| `report` | Says what a deployment would change, in the summary and in a comment of the pull request |
| `script` | Writes the SQL script of a deployment |
| `publish` | Deploys the package |

```yaml
- uses: mgrosperrin/pgdt/actions/publish@v1
  with:
    package: Shop.pgpac
    connection: ${{ secrets.SHOP_CONNECTION }}
```

[The guide](https://github.com/mgrosperrin/pgdt/blob/main/docs/user/guides/ci-github-actions.md) has the inputs and whole workflows.
