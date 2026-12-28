# Development standard

Standard version: 2.0.0

## ARCH-001 — Repository layout

Illustrative layout only. Existing repository structure and documented commands take precedence. Do not restructure a repository solely to conform to this example.
- `src/<Project>.Core` (F#) - domain model, engineering rules, formulas, tables. No I/O.
- `src/<Project>.Infrastructure` - Excel, SQLite, file and report adapters.
- `src/<Project>.App` (C#) - UI, view-models, services. Presentation only.
- `tools/` (Python) - data import pipelines.
- `tests/` - mirrors `src/` one-to-one.
- `docs/adr/` - architecture decision records.
- `.ai/PROJECT_MEMORY.md` - context notes for future sessions.

## TST-001 — Canonical commands

Run the applicable repository-specific commands before declaring any task
finished. Do not guess alternatives. Prefer local execution; see CI-001. Python checks apply only where Python tooling exists.

```
dotnet build -warnaserror
dotnet test
dotnet fantomas --check src tests
ruff check . && ruff format --check . && mypy --strict tools
pytest
```

Use only tools actually configured for the repository.

## AI-001 — Definition of done

A change is done only when all of the following hold:

1. Build passes with zero warnings.
2. All tests pass; new or changed behavior has tests.
3. Public symbols have English XML docs (F#/C#) or docstrings (Python).
4. Formatting and lint checks pass.
5. `.ai/PROJECT_MEMORY.md` is updated if the change adds context a future
   session would need (decisions, pitfalls, assumptions).
6. Engineering formula traceability and applicability checks are verified where relevant.
7. The final report states: what changed, what was tested, what was NOT verified.
   If checks cannot run, report the limitation; do not claim completion.

## AI-002 — Working principles

- Make the smallest change that solves the request. Propose unrelated
  refactors separately; do not mix them in.
- Never invent standards, formulas, coefficients or table values. If a
  value is not in the repository or in a provided specification, stop and
  ask, or state the assumption explicitly.
- When a request is ambiguous, list the assumptions and ask before
  choosing silently.
- Do not touch generated files or imported normative tables
  unless the task is explicitly about them.
- Do not add dependencies without a written justification. Pin versions.
- Prefer deleting code over adding code. No dead code, no commented-out blocks.

## ARCH-002 — Architecture and documentation

- Compile-time dependencies point inward: Infrastructure/UI depend on
  Application/Core; Application depends on Domain. The domain references
  no outer layer. Keep the core independent of console, WPF and other UI.
- Use small, cohesive modules and classes. Prefer source files of at most
  approximately 300 lines; justify exceptions instead of splitting arbitrarily.
- Each `.fs` and `.cs` source file has an English header with author, creation
  date, purpose and concise revision history. Preserve existing authorship;
  do not invent missing metadata. Add internal comments for non-obvious logic.
- Record non-trivial decisions as short ADRs in `docs/adr/`
  (context, decision, consequences).
- Append important context to `.ai/PROJECT_MEMORY.md`: decisions,
  assumptions, known limitations, pitfalls.
- Keep logging and error messages actionable: say which input, which limit,
  which value.

## AI-003 — Final report

1. Summary of changes (files and intent).
2. Commands run and their outcome.
3. Assumptions made.
4. Not verified / open points.

## CI-001 — Git and CI policy

- Prefer local build, tests and static checks. Avoid unnecessary paid remote
  CI executions; batch routine changes and target one full remote compilation
  per approximately five CI runs or more, subject to project risk and release gates.
- Run full required validation before merging or releasing when applicable;
  never bypass mandatory checks or branch protection to save CI costs.
- Do not trigger remote CI merely to report progress. Report which checks
  ran locally or remotely and which remain pending.
- Keep commits focused and messages in English. Every standards-distribution or standards-maintenance commit must include `[skip ci]`. Do not assume this prevents every workflow trigger.

## ARCH-003 — Scope and configuration

- Apply the language-specific rules to the actual solution languages, not to an imaginary target architecture. An F# library need not acquire a C# UI; a C# solution need not be rewritten in F#.
- Keep software settings, calculation defaults and project/domain data separate; use explicit typed configuration and keep I/O at boundaries.
- There is no common requirement to introduce persistence versioning or migrations. Existing repository-specific persistence contracts remain untouched unless explicitly requested.
- Document project-specific exceptions, actual paths, units, build commands and dependencies in a local profile. Keep the existing repository's stricter or specialized rules. Escalate substantive contradictions instead of silently choosing.

## DOC-001 — Documentation and assistant coordination

- Conversation in Italian; source code, comments, XML docs, commit messages and documentation in English.
- Document named functions, including private and local helpers in F#, with English XML summaries where supported; document non-obvious reasoning inside functions. Do not add misleading or redundant comments.
- Maintain a concise project memory and, for material changes, an append-only modification log (date, intent, affected areas, checks, outstanding issues). Keep existing local memory conventions rather than creating duplicate files.
- Maintain one canonical common standard, with stable rule IDs. Codex, Claude Code, Gemini CLI and Copilot entry points should direct assistants to the same locally available rules and repository-specific instructions. Do not overwrite existing assistant entry points without review.
- Check executable examples in manuals. For published libraries, derive API references from XML documentation where practical and verify generated references are up to date.

## SEC-001 — Information boundaries

- Keep secrets out of source, logs, examples, reports, commits and project memory. Respect read-only data sources and existing repository visibility.
- Expose only authorized projections of domain data to users and UI, especially when data is confidential or hidden by design. Never rely solely on UI filtering for access control.
