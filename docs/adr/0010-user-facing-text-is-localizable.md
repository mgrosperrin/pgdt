---
status: accepted
---

# User-facing text is localizable; the translation system comes later

Everything people write is English: code, comments, identifiers, documentation, commit messages, issues, developer logs. The text that PGDT tools present to their users (Diagnostic messages, command output, reports, IDE labels and dialogs, CI task labels) is **localizable**: each piece is a Message, identified by a stable ID and filled with arguments, written in English in a neutral catalog, and given its wording in a culture only where it is shown. No translation ships in v1 and no translation workflow (storage format, management platform, languages) is chosen yet. A later phase plugs one in behind the seam this decision creates, without touching element kinds, the compiler, the comparison or the planner.

The seam:

- A result carries a Message (ID plus arguments), never a rendered sentence. A `Diagnostic`, a Difference description, a plan operation's description and a risk note are all Messages.
- Rendering takes the culture explicitly. No component reads the ambient thread culture to produce output. The incremental compiler caches Messages, so one result serves clients that use different languages.
- The culture is chosen by the entry point: `--locale` or `PGDT_UI_LANGUAGE` on the command line, the client's `locale` in the language server, the IDE's UI language in the extensions. The default is English.
- Machine-readable output and generated artifacts are never localized and never depend on culture: Diagnostic codes, command and option names, JSON keys and enum values, SARIF rule ids, SQL, Packages, Deployment scripts (including their comments and the text of in-script guards), generated reference docs. The user documentation is English only.
- A built-in pseudo-locale (accented, expanded, bracketed text) lets tests and people see any text that skipped the catalog.

## Considered options

- **English literals now, retrofit later**: cheapest today, but every Diagnostic, every kind and every output would have to be found and rewritten, and sentences built by concatenation cannot be translated at all. Rejected.
- **Choose a translation platform and message-format library now**: premature; the owner wants to decide storage and management later. The seam keeps the choice open.
- **Render in the component that creates the result, using the thread culture** (the usual .NET habit): breaks the incremental cache and the language server (one cache, several languages), and makes build logs depend on the machine. Rejected.

## Consequences

Authors write every user-facing sentence as a catalog entry with named or positional arguments, never assemble sentence fragments, and avoid phrasing that depends on a count until the later phase picks a formatter that supports plurals. Identifiers and SQL fragments appear only as arguments and are never translated. Each surface has its own native mechanism for translations (resources in .NET, `package.nls.json` and `vscode.l10n` in VS Code, the task library's resource files for Azure Pipelines, `localize/` files for `dotnet new` templates); GitHub Actions has none for `action.yml`, so its input descriptions stay English. The later phase decides how translations are stored and managed, which languages come first, and how a missing translation is detected in CI.
