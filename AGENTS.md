## Agent skills

### Issue tracker

Issues are tracked in GitHub Issues (mgrosperrin/pgdt) via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Triage labels

Default vocabulary: `needs-triage`, `needs-info`, `ready-for-agent`, `ready-for-human`, `wontfix`. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context: one `GLOSSARY.md` + `docs/adr/` at the repo root. See `docs/agents/domain.md`.

### Language and user-facing text

Everything people write is English: code, comments, docs, commits, issues. Before adding or changing any text a tool shows to a user (Diagnostic wording, command output, IDE or CI labels), read `docs/adr/0010-user-facing-text-is-localizable.md`: such text is a localizable Message, never a hard-coded sentence.

### Implementation plan

Read `docs/plan/00-overview.md` before starting any numbered step `docs/plan/NN-*.md`; it holds the decisions, architecture and rules every step follows.
