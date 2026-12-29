# Start from an existing database

You have databases in production, and maybe a folder of migration scripts. This page brings them to a project, without a change in any database until you decide it.

## 1. Import

Choose the database that is right, usually production, or a copy of its structure. A role that [can only connect](connecting.md#rights) is enough.

```
pgdt import --connection "Host=db.example.com;Database=shop;Username=reader" --output-directory Shop
cd Shop
dotnet build
```

Read `import-report.md`. It lists what PGDT [does not handle](../limitations.md): these objects stay in the database, and PGDT never drops them unless you ask for it. Keep the scripts that create them where they are.

When the build has errors in the body of a function, they are often real: a function that nobody calls, about a table that is gone. Correct or remove it.

## 2. Check that nothing is lost

```
pgdt compare --source bin/Debug/Shop.pgpac --target "Host=db.example.com;Database=shop;Username=reader" --fail-on-diff
```

There must be no difference. Then commit the project.

## 3. Compare the other environments

Compare the same package with test, staging and each production database. The differences that you find were there before PGDT. For each one, decide who is right:

- The project is: the next deployment corrects the database.
- The database is: [update the project](importing.md#bring-a-project-in-line-with-a-database) with `pgdt update-project`.
- Both are, because the object only belongs to this environment: leave it out in the [publish profile](../reference/publish-profile.md) of this environment, with `excludeObjects`.

## 4. Publish to a test database

```
pgdt report --source bin/Debug/Shop.pgpac --target "Host=test.example.com;Database=shop;Username=deployer"
pgdt publish --source bin/Debug/Shop.pgpac --target "Host=test.example.com;Database=shop;Username=deployer"
```

Also publish to an empty database: this proves that the project has everything, and gives each developer a database in a few seconds.

## 5. Stop the old way

From a date that everyone knows, only change the project. Then:

- Build it in each pull request, and add the report as a comment: [GitHub Actions](ci-github-actions.md), [Azure Pipelines](ci-azure-pipelines.md).
- Keep the old migration scripts in the history of the repository. PGDT needs none of them, nor a table of versions in the database.
- Move the statements that change data to [pre-deployment and post-deployment scripts](deploying.md#your-own-scripts). They run each time, so write them so that they can.
- Look for changes that someone makes by hand, with a comparison every night: [Compare two structures](comparing.md).

A rename needs one more thing: [say that it is one](renaming.md). Otherwise PGDT sees an object that goes away and a new one.
