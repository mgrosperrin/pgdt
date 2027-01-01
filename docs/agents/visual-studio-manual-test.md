# Manual test of the Visual Studio extension

For a person, before a release and after a change in the project system. It takes about 40 minutes. Write the version of Visual Studio, the processor (x64 or arm64), and the numbers of the steps that fail in the pull request.

Prepare: run `eng/build.ps1 local-feed`, then `extensions/visualstudio/deploy.ps1`, and start the experimental instance with the command that it writes. To try the file of a release, install `pgdt-visual-studio.vsix` (artifact `visual-studio` of the workflow) in the normal instance instead, and take the packages of its artifact `release` as the source below. Create an empty folder with this `nuget.config`, and create the solution inside:

```xml
<configuration>
  <packageSources>
    <add key="local-feed" value="<the repository>\artifacts\local-feed" />
  </packageSources>
</configuration>
```

## Create

1. **File**, **New**, **Project**, and look for `PostgreSQL`. *The template has a database icon, a name and a description.*
2. Create the project `Shop` in the folder. *Solution Explorer shows it with a database icon, and no warning.*
3. Right-click the project, **Add**, **New Folder**, `tables`.
4. Right-click the folder, **Add**, **New Item**, **PGDT**. *Five groups, and icons that tell the templates apart.*
5. Choose **PostgreSQL Table**, with the name `customer.sql`. *The script opens in a text editor, without a red underline, and creates `public.customer`.*
6. Add a table named `Order.sql`. *The script says `"Order"`, with quotes.*

## Files

7. Drag `customer.sql` out of the folder to the project, then back. *The file moves on the disk too.*
8. Rename `Order.sql` to `Bill.sql` with `F2`. *Only the file changes its name.*
9. Delete `Bill.sql`. *It is gone from the disk.*
10. Double-click the project. *Its file opens, and has none of these scripts.*

## Build

11. **Build**, **Build Solution**, twice. *It succeeds, and the second time says that the project is up to date.*
12. Add a view with the name `names.sql`, and write `missing` in place of `public.customer`. Build. *One error in the Error List, with a `PGDT` code.*
13. Double-click the error. *The cursor is on `missing`.* Repair it, and build.

## Properties

14. Right-click the project, **Properties**. *Two pages, Database and NuGet package, with texts that fit.*
15. Change the version of PostgreSQL to 17. *The project file has it.*
16. Select a script, and press `F4`. *Build action, file name and full path.* Choose **Post-deployment script**, then **Definition script** again.

## References

17. Add a second project `Sales` to the solution. Right-click it, **Add**, **Project Reference**, and choose `Shop`. *Dependencies, Projects shows it without a warning.*
18. Select `Shop` under Dependencies, press `F4`, and change **Mode** to Merge. *The project file has it.*
19. Right-click `Sales`, **Manage NuGet Packages**. *The window opens on the project.*
20. In the file of `Sales`, add `<ExtensionReference Include="pg_trgm" />` and `<RoleReference Include="reader" />`, and save. *The node Database References appears, with Extensions and Roles.*
21. Select `reader` there, and press `Delete`. *It is gone from the project file.*
22. Close the solution, and open it again. *Everything is there.* Build.

## Editor

23. In `Shop`, open `customer.sql`. *Key words, texts and comments have colors.*
24. Add a view `names.sql`, and write `SELECT  FROM public.customer`. Put the cursor after `SELECT` and press `Ctrl+Space`. *The columns of the table come first.* Choose one.
25. Point at `customer` in the view. *Its kind and its columns.* Press `F12`. *The table opens.*
26. On the name of the table, press `Shift+F12`. *The view is in the list.*
27. Press `Ctrl+R`, `Ctrl+R`, and write `client`. *Both scripts change, and the refactorlog of the project has the rename.* Press **Build**. *It succeeds.*
28. In the view, write `client` without `public.`, in a project whose search path is empty, or `missing`. *A red line under the name while you type, and a light bulb (`Ctrl+.`) that proposes something.*
29. Write `SELECT lower(` in the view. *The arguments of the function.*
30. Fold a statement with the sign in the margin, then press `Ctrl+T` and write `client`. *The table is in the list.*
31. Press `Ctrl+K`, `Ctrl+C`, then `Ctrl+K`, `Ctrl+U`. *The line becomes a comment, and comes back.*
32. Open a `.sql` file of another folder. *No help and no error of PGDT.*
33. **Tools**, **Options**, **PostgreSQL Data Tools**: page **Language Server**: in **Details in the Output window**, choose **Everything the server does**. Open a script of the project, because the server starts with the first one. Then **Tools**, **PostgreSQL Data Tools**, **Restart the Language Server**. *The Output window, pane PGDT, says that the server stopped, then that it started, and shows what it does.*
34. End `pgdt-language-server.exe` in the Task Manager. *It comes back, and so does the help.* Close the solution. *The program is gone.*

## Compare, publish, import

It needs a PostgreSQL, such as the one of this command: `docker run -d --name pgdt-vs -p 5499:5432 -e POSTGRES_PASSWORD=pgdt postgres:18`.

35. Right-click `Shop`, **Publish...** Click on the target, **Add a Connection...**: the name `Test`, the server `localhost`, the port `5499`, the database `postgres`, the user `postgres`, the password `pgdt`. *The report has a step for each object.*
36. **Try, Then Cancel**, then **Publish**. *The first one says that nothing stays, and the second one that the database is up to date.*
37. **Save As...** `Test.publish.json` in the folder of the project. *It has no password.* Close the dialog.
38. Remove a column of a table. Right-click `Shop`, **Schema Compare**, choose the connection `Test` as the target, and **Compare**. *The table is there, with ⚠ and "Destroys data".*
39. Double-click it. *Both sides, with colors, and the column on one side only.*
40. **Publish...** *The button is off until you agree that this destroys data.* Close the dialog.
41. **Generate the Script**. *The script opens, with colors.*
42. Exchange the source and the target, **Compare**, then **Update the Project...** *A list of files, then the column is back in the script.*
43. **Save...** `Test.pgcompare.json` in the folder of the project. Right-click the file, **Open the Comparison**. *The same sides.*
44. **File**, **New**, **Import a Database...** with `Test`, the name `Imported` and an empty folder. *The window closes, and the project opens in the solution and builds.*
45. Start a comparison and click **Cancel** at once. *It stops, without an error.*
46. Use a comparison and the Publish dialog with the keyboard only: `Tab`, the arrows, `Space`, `Enter`, `Esc`. *You always see where you are.*
47. Restart Visual Studio, and compare with `Test`. *No password is asked.* Look for `PGDT:` in the Credential Manager of Windows, **Windows Credentials**, **Generic Credentials**, then delete the connection. *Its password is gone from there.*

## Look

48. Change the theme to dark, to light, then to a high contrast one. *Icons, pages, windows, dialogs and the colors of scripts can be read.*
