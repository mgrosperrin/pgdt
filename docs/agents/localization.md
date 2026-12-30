# Localization

Everything a tool shows to a user is a `Message` (ADR 0010, rule C13): the ID of a catalog entry and arguments. Its wording is chosen by whoever shows it, for an explicit culture. No translation exists yet; this page is about keeping text translatable.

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

## Translations, later

`TableMessages.fr.resx` next to `TableMessages.resx` is enough for French: .NET builds a satellite assembly, and an entry without a translation falls back to English. How translations are stored and managed is not decided; `IMessageCatalog` is what a later phase replaces.

## The command line

- `--locale` and `PGDT_UI_LANGUAGE` choose the language; without them it is English, never the language of the machine. `CommandLineTool` is the only place that turns Messages into text.
- Descriptions of commands and options, progress and errors are Messages. Names of commands and options, their values, JSON fields and exit codes are not: write them in a Message as they are, and say in its comment not to translate them.
- In JSON, a Message is `messageId`, `arguments` and `message`. In SARIF, it is `message.id`, `message.arguments` and `message.text`, and the rule has the English text in `messageStrings`, with `{0}` for the first argument.
- `HelpTests` compares the help in English and in the pseudo-locale: the first column must be the same.

## GitHub Actions

`action.yml` has no way to translate a description: they stay in English, and the guide says so. What the actions write themselves is in `actions/src/messages.json` and `integrations/shared/messages.json`: `text`, and a `comment` for the translator where a word must stay. A name between braces is a value. A test refuses a sentence in the sources, and a message that nothing uses.

The output of `pgdt` goes to the log as it is. The actions choose no language: a user sets `PGDT_UI_LANGUAGE`.

## Azure Pipelines

`bundle.mjs` writes `task.json` and `Strings/resources.resjson/en-US/resources.resjson` from `tasks/*.json` and the two `messages.json`. A translation is a `resources.resjson` in the folder of its language, with the same keys. Azure DevOps chooses the one of the user for the labels, and the task library the one of the agent for the messages. Not tried yet, because there is no translation: check the labels in a real organization with the first one.

The messages of `task.json` have `%s` and no names: a translation must keep the values in the order of the English text.

## VS Code

- `package.json` has `%key%` where people read something, and `package.nls.json` has the texts. A translation is `package.nls.<language>.json`.
- The sources use `vscode.l10n.t`, with the English text as the key. `npm run l10n` writes `l10n/bundle.l10n.json`, and a translation is `bundle.l10n.<language>.json` next to it.
- `npm run check` fails on a text of `package.json` that is not a `%key%`, on a key that nothing uses, and on an old bundle.
- Templates use the `template.<culture>.json` of the catalog. The client gives its language to the server, whose labels and Diagnostics come in it.
