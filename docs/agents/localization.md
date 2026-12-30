# Localization

Everything a tool shows to a user is a `Message` (ADR 0010, rule C13): the ID of a catalog entry and arguments. Its wording is chosen by whoever shows it, for an explicit culture. The first half of this page is about writing text that can be translated, the second about translating it.

## Add a Message

1. Add an entry to a `*Messages.resx` file: the one of your folder, or a new one. Create one per family of features, so that parallel work does not collide.

   ```xml
   <data name="plan.dataLoss.dropColumn" xml:space="preserve">
     <value>All values of {column} are lost.</value>
     <comment>column: the name of a column.</comment>
   </data>
   ```

2. Build. A source generator (`PGDT.Messages.Generator`) turns the file `TableMessages.resx` into a class `TableMessages` with one method per entry, whose parameters are the placeholders: `TableMessages.PlanDataLossDropColumn(column.Id)`.
3. Pass the `Message` along. Never render it below an entry point.

A Diagnostic uses its code as ID. Other IDs are dotted, from the general to the particular, in camelCase: `plan.dataLoss.dropColumn`. IDs are stable once released, because JSON outputs contain them.

## Write text that can be translated

- **Whole sentences.** Never build one from pieces, or from a Message and a string. A list of alternatives is several entries.
- **Names, SQL and numbers are arguments.** They are never translated. The display name of a kind or of a property is a Message, and can be an argument of another one.
- **No plural.** Write "Tables found: {count}", not "{count} tables found": the rules of plurals differ between languages.
- **Explain the placeholders** in the comment, and anything a translator cannot guess without the code.
- Write a brace of the text itself twice: `{{`.

## Show a Message

An entry point has a `MessageCatalog` over the PGDT assemblies and a culture. The culture comes from `--locale`, else `PGDT_UI_LANGUAGE`, else English (decision P11); IDEs pass theirs. It travels as a parameter.

```csharp
catalog.Render(diagnostic.Message, culture);
new DiagnosticFormatter(catalog, culture).ToMSBuild(diagnostic);
```

`CultureInfo.CurrentCulture` and `CurrentUICulture` are banned. Numbers in messages are always written the invariant way.

## The pseudo-locale

`--locale qps-ploc` shows accented and longer text in brackets: `[Çrééààtéé théé [tààbléé] app.orders.]`. Text without brackets skipped the catalog; arguments must be intact. Render your output with `PseudoLocale.Culture` in a test.

## What the build and the tests check

| Check | By |
|---|---|
| A message that does not exist, or a missing argument | The compiler, on the generated method |
| A placeholder without a name, an empty text, two IDs that give one method | The generator (`PGDTGEN01`) |
| `new Message(...)` outside generated code | Banned symbol |
| The console, outside `PGDT.Cli` | Banned symbol, and a test on the assemblies |
| An entry that nothing uses, an ID in two catalogs, a Diagnostic without a message | `ProductAssemblyRules`, in every test project |
| A message that loses an argument in the pseudo-locale | The same class |

Two things are not caught, so look for them in review and in the English text of a test: a string that is rendered or concatenated by hand, and two arguments in the wrong order. The parameters of a generated method are in the order of the placeholders in the text.

## Translate the tools

Nothing is translated yet. Each surface has the mechanism of its platform; the English source and the work left are:

| Surface | English source | A translation is | Left to do |
|---|---|---|---|
| Messages of .NET: Diagnostics, `pgdt`, language server | `*Messages.resx` | `*Messages.<language>.resx` beside it. .NET builds a satellite assembly, and an entry without a translation falls back to English | Decide how translations are stored and managed (`IMessageCatalog` is what changes), and ship the satellite assemblies in the packages and in the programs without .NET |
| Labels of templates | `template.<culture>.json` of the catalog | The same file for the language | Nothing |
| VS Code: `package.json` | `package.nls.json` | `package.nls.<language>.json` | Nothing |
| VS Code: sources | The text in `vscode.l10n.t`, gathered in `l10n/bundle.l10n.json` by `npm run l10n` | `l10n/bundle.l10n.<language>.json` | Nothing |
| Azure Pipelines: labels | `tasks/*.json`, from which `bundle.mjs` writes `resources.resjson/en-US` | `resources.resjson` in the folder of its language, with the same keys | Teach `bundle.mjs` to copy it, and look at it in a real organization |
| Azure Pipelines and GitHub Actions: messages | `messages.json` of `integrations/shared` and of each | For Azure, the same `resources.resjson`. GitHub has nothing | Choose a language for GitHub: `PGDT_UI_LANGUAGE`, probably |
| `action.yml` | Itself | Impossible: GitHub has no way | Nothing |
| Builds with `PGDT.Sdk` | The Messages of .NET, in the language of `PreferredUILang` | The same | Ship the satellite assemblies in the package |
| Visual Studio: project type and groups of templates | `VSPackage.resx`, by number | `VSPackage.<language>.resx` | Look at it on the screen |
| Visual Studio: templates | The catalog. The build adds its labels to `VSPackage.resx`, from number 1000, and `.vstemplate` files have the numbers | `template.<culture>.json` | Look at it on the screen |
| Visual Studio: sources | `Texts.resx`, read by `Texts.cs` | `Texts.<language>.resx` | Look at it on the screen |
| Visual Studio: property pages, properties of files and of references | The XAML rules of `src/PGDT.Sdk/Sdk/VisualStudio` | A folder with **all** the rules, named as `LangName`, which Visual Studio gives (`fr`) | Look at it on the screen |
| Visual Studio: name and description of the extension | `source.extension.vsixmanifest` | An `extension.vsixlangpack` | Look at it on the screen |
| Visual Studio: commands | `Commands.vsct` | `Commands.<language>.vsct` | Look at it on the screen |
| Visual Studio: windows | `Texts.resx`, with `{ui:Text Name}` in XAML | `Texts.<language>.resx` | Look at it on the screen |
| Visual Studio: options pages | `VSPackage.resx` for their names, `Texts.resx` for what they have | The same files for the language | Look at it on the screen |
| Documentation | `docs/user/` | English only (decision U8) | Nothing |

## Rules of each surface

**The command line**

- `--locale` and `PGDT_UI_LANGUAGE` choose the language; without them it is English, never the language of the machine. `CommandLineTool` is the only place that turns Messages into text.
- Descriptions of commands and options, progress and errors are Messages. Names of commands and options, their values, JSON fields and exit codes are not: write them in a Message as they are, and say in its comment not to translate them.
- In JSON, a Message is `messageId`, `arguments` and `message`. In SARIF, it is `message.id`, `message.arguments` and `message.text`, and the rule has the English text in `messageStrings`, with `{0}` for the first argument.
- `HelpTests` compares the help in English and in the pseudo-locale: the first column must be the same.

**GitHub Actions and Azure Pipelines**

- What they write themselves is in `messages.json`: `text`, and a `comment` for the translator where a word must stay. A name between braces is a value. A test refuses a sentence in the sources, and a message that nothing uses.
- The output of `pgdt` goes to the log as it is.
- The messages of `task.json` have `%s` and no names: a translation must keep the values in the order of the English text.

**VS Code**

- `npm run check` fails on a text of `package.json` that is not a `%key%`, on a key that nothing uses, and on an old bundle.
- The client gives its language to the server, whose labels and Diagnostics come in it.

**Visual Studio**

- `Texts.cs` reads the culture of the thread: Visual Studio gives its own language to it.
