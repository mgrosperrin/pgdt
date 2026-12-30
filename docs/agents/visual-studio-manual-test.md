# Manual test of the Visual Studio extension

For a person, before a release and after a change in the project system. It takes about 25 minutes. Write the version of Visual Studio, the processor (x64 or arm64), and the numbers of the steps that fail in the pull request.

Prepare: run `eng/build.ps1 local-feed`, then `extensions/visualstudio/deploy.ps1`, and start the experimental instance with the command that it writes. Create an empty folder with this `nuget.config`, and create the solution inside:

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
33. **Tools**, **Options**, **PostgreSQL Data Tools**: choose **Everything the server does**. Then **Tools**, **PostgreSQL Data Tools**, **Restart the Language Server**. *The Output window, pane PGDT, says that the server started, and shows what it does.*
34. End `pgdt-language-server.exe` in the Task Manager. *It comes back, and so does the help.* Close the solution. *The program is gone.*

## Look

35. Change the theme to dark, to light, then to a high contrast one. *Icons, pages and the colors of scripts can be read.*
