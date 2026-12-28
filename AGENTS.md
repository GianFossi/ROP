# AGENTS.md

<!-- BEGIN MANAGED DEVELOPMENT STANDARD -->
Common development standard **2.0.0**. Conversation in Italian; source code,
comments, documentation and commit messages in English.

Read the following local snapshots before editing, as applicable to the solution:

- [CSHARP_GUIDELINES.md](.ai/common-standard/CSHARP_GUIDELINES.md)
- [DEVELOPMENT_STANDARD.md](.ai/common-standard/DEVELOPMENT_STANDARD.md)
- [ENGINEERING_STANDARD.md](.ai/common-standard/ENGINEERING_STANDARD.md)
- [FSHARP_GUIDELINES.md](.ai/common-standard/FSHARP_GUIDELINES.md)
- [PYTHON_GUIDELINES.md](.ai/common-standard/PYTHON_GUIDELINES.md)
- [TESTING_STANDARD.md](.ai/common-standard/TESTING_STANDARD.md)

Read and preserve the repository-specific instructions below, any existing
nested AGENTS.md files and the project profile/memory. Concrete local paths,
commands, units and documented project exceptions take precedence over generic
examples. Escalate substantive conflicts; never silently change local contracts.
The common standard does not mandate versioned application persistence or migrations.
Do not edit the managed snapshots manually. All standards maintenance commits
must include `[skip ci]`. The marker identifies generated instructions only.
<!-- END MANAGED DEVELOPMENT STANDARD -->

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
