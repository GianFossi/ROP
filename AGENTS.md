# AGENTS.md

Instructions for AI coding assistants working in this repository.
This is the default development standard for all F# and C# projects,
including auxiliary Python tools. Apply it to new code, maintenance, reviews
and validation. Keep this file short and stable. Language rules: conversation in Italian,
code, comments, XML docs, commit messages and documentation in English.

## 1. Repository map

<!-- Fill in: one line per project/folder with its responsibility. -->
- `src/<Project>.Core` (F#) - domain model, engineering rules, formulas, tables. No I/O.
- `src/<Project>.Infrastructure` - Excel, SQLite, file and report adapters.
- `src/<Project>.App` (C#) - UI, view-models, services. Presentation only.
- `tools/` (Python) - data import pipelines.
- `tests/` - mirrors `src/` one-to-one.
- `docs/adr/` - architecture decision records.
- `.ai/PROJECT_MEMORY.md` - context notes for future sessions.

## 2. Canonical commands

Run the applicable repository-specific commands before declaring any task
finished. Do not guess alternatives. Prefer local execution; see the CI policy
in Section 12. Python checks apply only where Python tooling exists.

```
dotnet build -warnaserror
dotnet test
dotnet fantomas --check src tests
ruff check . && ruff format --check . && mypy --strict tools
pytest
```

<!-- Adjust to the real commands of this repository. -->

## 3. Definition of Done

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

## 4. Working principles

- Make the smallest change that solves the request. Propose unrelated
  refactors separately; do not mix them in.
- Never invent standards, formulas, coefficients or table values. If a
  value is not in the repository or in a provided specification, stop and
  ask, or state the assumption explicitly.
- When a request is ambiguous, list the assumptions and ask before
  choosing silently.
- Do not touch generated files, imported normative tables or DB migrations
  unless the task is explicitly about them.
- Do not add dependencies without a written justification. Pin versions.
- Prefer deleting code over adding code. No dead code, no commented-out blocks.

## 5. Engineering-domain rules

- **Traceability**: every formula cites standard, edition and paragraph in
  its XML doc (e.g. `ASME VIII-1, UG-27(c)(1), 2023 ed.`). Results carry the
  edition used.
- **Units**: no bare floats for physical quantities. Internal system is
  declared in one place (default: mm, N, MPa, degC). Convert only at the
  boundaries. In F# use units of measure.
- **No magic numbers**: constants and coefficients live in named modules or
  data tables with a source reference.
- **Applicability limits**: every formula checks its validity range. Outside
  the range the function returns an explicit error, never a plausible number.
- **Single source of truth**: formulas and tables exist once, in the core.
  UI, reports and scripts never recompute them.
- **Explainable results**: calculations return intermediate steps and the
  inputs used, so a reviewer can verify them by hand.
- **Determinism**: same input gives same output. No `DateTime.Now`, random
  values or global state in the core; pass them as parameters.
- **Reproducibility**: versioned normative data; a result can be reproduced
  after the tables are updated.

## 6. F# golden rules

- Immutability by default. Records with copy-and-update. `mutable` only in a
  tightly scoped local loop.
- Pure core: no I/O, no hidden side effects. Effects live at the boundary.
- Strong types: discriminated unions and single-case wrappers with smart
  constructors instead of primitives and boolean flags. Make illegal states
  unrepresentable.
- Error handling uses the project ROP library (`Ganfoss.ROP`) as the mandatory
  standard. Prefer `Result<'T, DomainError>` with a typed error union;
  convert to text only at the boundary. Avoid exceptions for control flow.
- Total functions: no `List.head`, `Option.get`, `.Value`, `Map.find`,
  `failwith`, `Seq.item` in the core. Use safe alternatives.
- Pattern matches on domain unions are exhaustive and do not use the `_`
  wildcard, so new cases produce compiler warnings.
- Small, composable functions; dependencies passed as parameters. Parameter
  order is pipeline-friendly (data last).
- Prefer functional composition and pipelines over imperative orchestration.
- Public modules with a stable API get a `.fsi` signature file.
- Project settings: `TreatWarningsAsErrors=true`, `WarnOn=3390`.
- Naming: modules `PascalCase`, functions and values `camelCase`.
- Add English XML docs to every public symbol.

## 7. C# golden rules

- `Nullable` enabled, `TreatWarningsAsErrors=true`, analyzers on. No
  `null`-based control flow.
- Thin UI: no engineering rules in views, code-behind or view-models. Call
  the F# core.
- Domain data as immutable `record`s. Small classes, constructor injection.
- Clear separation: views, view-models, services, infrastructure adapters.
- Async is explicit: `CancellationToken` as last parameter; no `async void`
  (except event handlers); never block with `.Result` or `.Wait()`.
- Expected failures come back as results from the core; exceptions are for
  programming and infrastructure errors only.
- At the F#/C# boundary, expose C#-friendly types through an adapter; do not
  leak F# `option`, unions or curried functions into C# code.

## 8. Python golden rules

- Type hints on all public code, checked with `mypy --strict`.
- `ruff` for lint and format. `pytest` for tests.
- Data as `@dataclass(frozen=True)` or validated models; no loose dicts
  crossing module boundaries.
- Pipelines are idempotent: rerunning on the same input yields the same
  output. Writes are atomic (transaction, or temp file then rename).
- Validate imported data (schema, ranges, units, monotonicity) before it
  reaches the database.

## 9. Testing rules

- Add or update tests for any change in rules, formulas, tables or scenario data.
- **Golden tests**: reference cases from the standard's examples or from
  certified software, with the tolerance declared in the test.
- **Property-based tests** (FsCheck / Hypothesis) for invariants: monotonic
  behavior, bounds, symmetry, no NaN or infinity.
- **Boundary tests**: values at the edges of each validity range, and
  explicit errors just outside it.
- **Data tests**: every material or table entry is checked for completeness,
  units and expected trends.
- Before changing legacy code, write characterization tests first.
- A failing test is never deleted or loosened to make the build pass; explain
  and ask instead.

- **Independent validation**: where practical, compare engineering algorithms
  against analytical solutions, independent implementations or suitable external
  tools (e.g. OpenCascade or BRL-CAD for geometry). Record shared-engine
  limitations; do not treat two wrappers of the same engine as independent.
- Assess numerical robustness, accuracy, runtime and memory use with
  representative and difficult cases. Optimize only against measured baselines.

## 10. Architecture and documentation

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

## 11. Report format at the end of a task

1. Summary of changes (files and intent).
2. Commands run and their outcome.
3. Assumptions made.
4. Not verified / open points.

## 12. Git and CI policy

- Prefer local build, tests and static checks. Avoid unnecessary paid remote
  CI executions; batch routine changes and target one full remote compilation
  per approximately five CI runs or more, subject to project risk and release gates.
- Run full required validation before merging or releasing when applicable;
  never bypass mandatory checks or branch protection to save CI costs.
- Do not trigger remote CI merely to report progress. Report which checks
  ran locally or remotely and which remain pending.
- Keep commits focused and messages in English.

## 13. Repository-specific instructions

The existing project instructions below remain applicable. Their concrete paths, commands, domain units and documented project exceptions take precedence over generic examples. Do not silently resolve substantive conflicts. This repository implements Ganfoss.ROP itself; do not introduce a dependency on its own published package. Preserve the native Returns type and compatibility gates.

# AGENTS.md

This file provides guidance to Codex (Codex.ai/code) when working with code in this repository.

## Commands

```bash
# Build
dotnet build ROP.sln

# Run all tests (once per target framework)
dotnet run --project Test/Test.fsproj --framework net8.0
dotnet run --project Test/Test.fsproj --framework net10.0

# Load tests (Test/Performance.fs) run with the suite; they print "[perf]" lines and check time/memory budgets.
# ROP_PERF_TIME_SCALE=3 relaxes time budgets on slow machines; ROP_PERF_SKIP=1 skips them.
ROP_PERF_SKIP=1 dotnet run --project Test/Test.fsproj --framework net8.0

# Run tests matching a name fragment (Expecto --filter)
dotnet run --project Test/Test.fsproj --framework net8.0 -- --filter "Returns - bind"

# Publish the release DLL (optimized Release build, output to ./publish/<tfm>)
dotnet publish src/ROP.fsproj --configuration Release --framework net8.0 --output ./publish/net8.0
dotnet publish src/ROP.fsproj --configuration Release --framework net10.0 --output ./publish/net10.0

# Benchmarks (BenchmarkDotNet, not in ROP.sln; --job short for a quick run)
dotnet run -c Release --project Bench/Benchmarks --framework net8.0 -- --filter "*"
```

The library and test project multi-target `net8.0` (LTS) and `net10.0`, so commands that build for both (`dotnet build`) don't need `--framework`, but `dotnet run` and `dotnet publish` are ambiguous across multiple target frameworks and require `--framework net8.0` or `--framework net10.0` to pick one. `LangVersion` is pinned per target framework in the `.fsproj` files (`8.0` for `net8.0`, `10.0` for `net10.0`) so each build only uses language features available at that framework's release.

**Releasing:** `src/ROP.fsproj` has `EnablePackageValidation` with `PackageValidationBaselineVersion` (the last released version). `dotnet pack` (also in CI) fails on a breaking public-API change; after publishing a release, raise the baseline to it. Warnings are errors when `CI=true` or on GitHub Actions.

**Allocation gate:** `.github/workflows/benchmarks.yml` compares allocations with `Bench/allocations-<tfm>.json` via `Bench/CheckAllocations.fsx`. After an intended change, run the benchmarks with `--exporters json` and then the script with `--update`.

**Warnings:** XML documentation warnings (3390, and 3520 for ignored comments) are enabled in the library, test and benchmark projects and are errors on CI. CI also runs every `.fsx` with `dotnet fsi --warnon:3390 --warnon:3520 --warnaserror+`.

**Automatic opening:** the `Result`/`Choice`/`Option` modules are in `ROP.Extensions`, which `src/AutoOpen.fs` opens in referencing projects, so do not add there a name FSharp.Core already has. An intended API removal needs `src/CompatibilitySuppressions.xml` (`dotnet pack -p:ApiCompatGenerateSuppressionFile=true`); delete it once the baseline includes the removal.

**Layout:** the library is in `src/`, the example scripts in `examples/`, tests in `Test/`, benchmarks and stress scenarios in `Bench/`.

**Testing campaign:** `docs/TESTING.md` describes the layers of testing and the stress campaign (`Bench/Stress`, outside `ROP.sln`: `dotnet run -c Release --project Bench/Stress --framework net8.0 -- scaling`, also `cost`, `retained`, `edges`, `deep <kind> <n>`, `fuzz`, `soak`). A bug found by a scenario becomes a test in `Test/`. **Geometry examples:** `examples/PressureVessels/` has nineteen scripts that validate pressure vessel components with the validation DSL (run by CI; they check dimensions, not design, and their code limits are to be verified against the edition in use).

**Manual:** `docs/MANUAL.md` is the user manual; every `fsharp` block in it must be a self-contained script (checked by `dotnet fsi docs/CheckManual.fsx` after a Debug build of `src/`). Its "Function reference" chapter is generated from the XML comments: after changing the public API or its docs run `dotnet fsi docs/GenerateReference.fsx` (CI runs it with `--check`).

## Architecture

An F# library (multi-targets .NET 8 LTS and .NET 10) implementing Railway-Oriented Programming around a custom `Returns<'TSuccess,'TMessage>` type — richer than the standard `Result` type because it tracks warnings alongside the success value.

### Core Type

`Returns<'TSuccess, 'TMessage>` (defined in `src/Returns.fs`) has two states, written and matched as `Success (value, warnings)` and `Failure errors` (same-named active pattern and functions). Library code matches `Succeeded`/`Failed` to avoid building lists. Messages are chronological everywhere; `Messages<'M>` (`src/Messages.fs`) is a rope:

```fsharp
| Succeeded of 'TSuccess * Messages<'TMessage>   // value + zero-or-more warnings
| Failed of 'TMessage * Messages<'TMessage>      // one-or-more errors
```

### Module Overview

- **`Returns.fs`** — the core type, all combinators, operators, and the `ReturnsBuilder` CE (`returns { ... }`). Operator groups:
  - *Sequential* (short-circuit on first failure): `>>=` (bind), `>=>` / `<=<` (Kleisli)
  - *Applicative*: `<!>` (map), `<*>` (apply)
  - *Parallel* (accumulate all failures): `&&&`, `validateAll`
  - *Collection*: `traverseList`/`traverseArray` (accumulate all failures), `traverseListFailFast`/`traverseArrayFailFast` (stop at the first), `sequenceList`, `partition`, `fold`, `foldSteps` (state threaded through items, the direct form for a marching calculation)
  - *Warnings/context*: `warnIfLazy`, `warnIfWith`, `dedupeWarnings`, `summariseWarnings`, `withContextBy`
  - *Post-conditions/recovery*: `filter`, `filterWith`, `recover`

- **`Returns.Parallel.fs`** / **`Returns.Task.fs`** — multitasking, safe by construction: `ReturnsParallel` (CPU-bound, `Parallel.For`), `ReturnsTask` (bind/map/map2, sequential and bounded-parallel traversals; the `...Cancellable` variants pass a `CancellationToken` to the function, cancelled for the running items above a failure/exception) `withTimeout`/`retry`, and the `returnsTask { }` CE (`and!` runs concurrently). Parallel results are combined in input order; exceptions and fail-fast are decided by lowest index.

- **`Testing.fs`** — `ROP.Testing`: framework-agnostic assertions for tests (`getOrFail`, `expectFailure`, `expectNoWarnings`, ...); failures raise a plain exception rendering every message.

- **`Validation.fs`** — a higher-level DSL for record/property validation. Entry point: `createValidatorFor<'T>()`. Provides combinators like `validate`, `validateWhen`, `validateRequired`, and primitive checks (`isGreaterThan`, `isNotEmpty`, `isNotEmptyOrWhitespace`). Validators return `Returns<unit, ValidationItem>`. Also an asynchronous DSL (`createAsyncValidatorFor`) whose property checks run concurrently, with errors in declaration order.

- **`Result.Extension.fs`**, **`Choice.Extension.fs`**, **`Option.Extension.fs`** — standalone utility modules extending the standard F# `Result`, `Choice`, and `option` types; usable independently of `Returns`.

### Two Composition Strategies

The library draws a deliberate distinction:

1. **Sequential** (`>>=`, `>=>`) — short-circuits at the first failure; warnings accumulated before the failure are preserved in the `Failure` case.
2. **Parallel** (`&&&`, `<*>`, `and!`) — all branches run regardless of individual failures; all error lists are concatenated.

The `returns { ... }` CE supports `and!` for parallel binding, unlike standard `let!` which is sequential.

### Tests

`Test/Program.fs` uses Expecto. Tests are grouped by topic (e.g., `Returns - Creation`, `Returns - &&&`, `Validation - ValidatorBuilder`, `Integration - End-to-end`); `Test/Properties.fs` holds FsCheck property tests, `Test/Concurrency.fs` and `Test/ValidationAsync.fs` the multitasking tests. Benchmarks live in `Bench/` (BenchmarkDotNet suite and the allocation probe), outside `ROP.sln`. The executable collects all lists into a single `All Tests` suite and prints a tree-structured report.
