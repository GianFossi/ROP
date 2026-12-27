# Ganfoss.ROP: Railway-Oriented Programming for F#, with warnings

[![NuGet](https://img.shields.io/nuget/v/Ganfoss.ROP.svg)](https://www.nuget.org/packages/Ganfoss.ROP)
[![CI](https://github.com/GianFossi/ROP/actions/workflows/ci.yml/badge.svg)](https://github.com/GianFossi/ROP/actions/workflows/ci.yml)
[![Publish NuGet](https://github.com/GianFossi/ROP/actions/workflows/publish.yml/badge.svg)](https://github.com/GianFossi/ROP/actions/workflows/publish.yml)

`Ganfoss.ROP` is an F# library for **errors as values**. Its core type, `Returns<'TSuccess,'TMessage>`, is a `Result` with one more channel: a successful value can carry **warnings**, so "it worked, but you should know that…" does not have to become a failure or a log line nobody reads. On top of it the library provides:

- sequential and parallel composition;
- a `returns { }` computation expression;
- a record-validation DSL;
- test helpers;
- stand-alone extensions for `Result`, `Choice` and `option`.

**Current version: 3.0.2** (see the [Changelog](#14-changelog)). It targets .NET 8 (LTS) and .NET 10, and is released under the PolyForm Noncommercial License 1.0.0 (see [License](#15-license)).

This README is also the **user manual**:

- **Part I** is for people using the library.
- **Part II** is for people working on it.
- **Part III** covers the roadmap, the changelog and the license.

New to the library? Start with the **[user manual](https://github.com/GianFossi/ROP/blob/master/docs/MANUAL.md)**.

## Contents

### In Part I

- [1. Installation](#1-installation)
- [2. Quick start](#2-quick-start)
- [3. Core concepts](#3-core-concepts): the type, sequential vs parallel, where warnings and errors go, design principles
- [4. Pros and cons](#4-pros-and-cons)
- [5. API reference](#5-api-reference)
- [6. Examples](#6-examples) (12 runnable scenarios)
- [7. Pitfalls](#7-pitfalls)
- [8. Performance and zero-allocation paths](#8-performance-and-zero-allocation-paths)

### In Part II

- [9. Prerequisites](#9-prerequisites)
- [10. Repository structure](#10-repository-structure)
- [11. Build, run and test](#11-build-run-and-test)
- [12. Publishing](#12-publishing)

### In Part III

- [13. TODO and future developments](#13-todo-and-future-developments)
- [14. Changelog](#14-changelog)
- [15. License](#15-license)

### Appendices

- [Appendix A. Testing campaign and results](#appendix-a-testing-campaign-and-results)
- [Appendix B. Pressure vessel geometry examples](#appendix-b-pressure-vessel-geometry-examples)

---

## Part I: Using the library

### 1. Installation

```bash
dotnet add package Ganfoss.ROP
```

or, in a project file:

```xml
<PackageReference Include="Ganfoss.ROP" Version="3.0.2" />
```

The `Result`, `Choice` and `Option` additions (namespace `ROP.Extensions`) are **opened automatically** in every project that references the package: they appear next to the FSharp.Core functions with no `open`. Everything else must be opened:

| Namespace | Gives you |
| --- | --- |
| *(automatic: `ROP.Extensions`)* | the `Result`/`Choice`/`Option` extension modules |
| `open ROP` | the `Returns` type, the `Returns.*` functions, the `returns { }`, `returnsTask { }` and `result { }` builders, and the `Check` module |
| `open ROP.Returns.Operators` | the operators `>>=`, `>=>`, `<=<`, `<!>`, `<*>`, `&&&`. **Not** brought in by `open ROP`, see [Pitfalls](#7-pitfalls) |
| `open ROP.Validation` | the record-validation DSL (`createValidatorFor`, `validate`, `isGreaterThan`, ...) |
| `open ROP.Testing` | assertion helpers for unit tests (`getOrFail`, `expectFailure`, ...) |

The `Returns` module has `[<RequireQualifiedAccess>]`: always write `Returns.ok`, `Returns.bind`, and so on.

### 2. Quick start

```fsharp
open ROP
open ROP.Returns.Operators

// Each step is a "switch function": 'a -> Returns<'b, string>.
let parse (s: string) : Returns<float,string> =
    match System.Double.TryParse s with
    | true, v -> Returns.ok v
    | _       -> Returns.fail $"'{s}' is not a number"

let checkRange (v: float) =
    if v < 0.0 then Returns.fail "negative value"
    else Returns.ok v |> Returns.warnIf (fun v -> v > 100.0) "above 100: outside the calibrated range"

let pipeline s = parse s >>= checkRange >>= (fun v -> Returns.ok (sqrt v))

pipeline "25"    // Success (5.0, [])
pipeline "400"   // Success (20.0, ["above 100: outside the calibrated range"])
pipeline "-4"    // Failure ["negative value"]
pipeline "abc"   // Failure ["'abc' is not a number"]

// At the edge of the program, and only there, look inside:
match pipeline "400" with
| Returns.Pass v        -> printfn "ok: %g" v
| Returns.Warn (v, ws)  -> printfn "ok: %g, but: %s" v (String.concat "; " ws)
| Returns.Fail errs     -> printfn "failed: %s" (String.concat "; " errs)
```

### 3. Core concepts

#### The `Returns` type

```fsharp
type Returns<'TSuccess, 'TMessage> =
    | Success of 'TSuccess * 'TMessage list   // a value, plus zero or more warnings
    | Failure of 'TMessage list               // one or more errors
```

Warnings and errors share one message type, `'TMessage`. Most projects use a union such as `type Msg = OutOfRange of … | NotFound of …`, which keeps messages structured until the edge, where they are rendered. `string` is fine for scripts.

#### Sequential vs parallel composition

These are the two ways to combine steps, and choosing between them is the main decision when using the library:

| | Sequential | Parallel |
| --- | --- | --- |
| Use when | step 2 needs step 1's result | the checks are independent |
| On failure | stops at the first one | runs everything, reports **every** failure |
| Operators / functions | `>>=`, `>=>`, `<=<`, `bind`, `let!`, `traverseListFailFast`, `traverseArrayFailFast`, `foldSteps` | `&&&`, `<!>`/`<*>`, `map2`–`map4`, `and!`, `validateAll`, `traverseList`, `traverseArray`, `sequenceList` |
| Typical use | a calculation: parse → look up → compute | form or record validation |

#### Where warnings and errors go

Each combinator follows a precise rule. Every result below was produced by running the code, with `a = Returns.warn "a" 1`, `b = Returns.warn "b" 2`, and `ea`/`eb` failing with `"ea"`/`"eb"`.

| Combinator | Result | Rule |
| --- | --- | --- |
| `a >>= (fun _ -> b)`, and `let!` | `Success (2, ["a"; "b"])` | chronological |
| `a >>= (fun _ -> eb)` | `Failure ["a"; "eb"]` | the earlier warnings, **then** the errors |
| `a \|> Returns.filter (fun _ -> false) "f"` | `Failure ["a"; "f"]` | same rule as a failing `>>=` |
| `Returns.map2 (+) a b`, `and!`, `<*>`, `&&&` | `Success (3, ["a"; "b"])` | left to right |
| `Returns.map2 (+) ea eb`, `and!` | `Failure ["ea"; "eb"]` | every error, left to right |
| `Returns.zip ea eb` | `Failure ["ea"]` | **first failure wins**: `zip` does not accumulate |
| `traverseList id [a; b]`, `validateAll`, `for` in `returns { }` | `Success ([1; 2], ["a"; "b"])` | chronological |
| `traverseListFailFast id [a; b; eb]`, `foldSteps`, `for` | `Failure ["a"; "b"; "eb"]` | chronological: earlier warnings, then the errors |
| `traverseList id [a; ea; b; eb]`, `fold` | `Failure ["ea"; "eb"]` | every error of the independent items; warnings are dropped |
| `Returns.flatten (Returns.warn "outer" (Returns.warn "inner" 1))` | `Success (1, ["outer"; "inner"])` | like `>>=`: the outer step happened first |

Since 3.0 there is one rule: **messages are in the order they were raised**. In a `Failure` that follows a step with warnings, those warnings come before the errors, so the first message is not necessarily an error.

**How messages are stored (3.0).** `Success (value, warnings)` and `Failure errors` are written and matched as before, with lists. Inside, a `Returns` is `Succeeded` or `Failed` holding a `Messages<'M>` collection that concatenates in constant time, so accumulating in a loop is no longer quadratic. A `Failure` cannot be empty: `Failure []`, `Returns.failMany []` and `Returns.ofResult (Error [])` raise `ArgumentException`. `Success`/`Failure` are active patterns, so a match may allocate temporary objects; `Succeeded (value, warnings)` / `Failed (first, rest)` match the cases directly, without allocating.

#13-todo-and-future-developments)).

#### Design principles

This library follows a small number of deliberate design principles — understanding them makes the API predictable rather than a grab-bag of combinators:

1. **Errors are values, not exceptions.** Business/validation failures are ordinary data flowing through an explicit "error track", not `try`/`with`. Exceptions are reserved for truly exceptional, unrecoverable conditions (see `Returns.tryCatch` / `Result.tryCatch` for the boundary where real exceptions get converted into values).
2. **Warnings are first-class, not just errors-in-waiting.** Most `Result`-style libraries only have "success" and "failure". `Returns<'TSuccess,'TMessage>` adds a third dimension: a `Success` can still carry non-fatal `warnings` — useful for "this succeeded, but here's something you should know" (deprecation notices, best-effort corrections, near-limit alerts, etc.) without forcing a failure.
3. **Two composition strategies, chosen explicitly — never accidentally mixed:**
   - **Sequential** (`>>=`, `>=>`, `<=<`, `let!` in `returns { }`) — short-circuits on the first failure. Use this when step 2 genuinely depends on step 1 having succeeded (e.g. "parse the input, *then* look it up in the database").
   - **Parallel** (`&&&`, `<*>`, `and!` in `returns { }`) — every branch always runs, and *all* failures are collected. Use this for independent checks you want to report all at once (e.g. form validation: don't make the user fix one field, resubmit, then discover the next error).

   Picking the wrong one is a common bug class in hand-rolled validation code (accidentally short-circuiting form validation so users only ever see one error at a time, or accidentally running dependent steps in parallel). This library makes the choice a one-operator decision (`>>=` vs `&&&`) instead of an accident of control flow.
4. **Composition over inspection.** Prefer gluing small `'a -> Returns<'b,'msg>` "switch functions" together with operators (`>=>`, `&&&`, `bind`) over repeatedly pattern-matching on `Success`/`Failure` in application code. Pattern matching (or the `Pass|Warn|Fail` active pattern) is for the edges of your system — where you finally need to *do* something with the result — not for the middle of a pipeline.
5. **Small, independent extension layers.** `Result.Extension.fs`, `Choice.Extension.fs`, and `Option.Extension.fs` are not built on top of `Returns` — they are self-contained utility modules for the *standard* F# `Result`, `Choice`, and `option` types (largely mirroring [FSharpPlus](https://github.com/fsprojects/FSharpPlus)). Use them on their own in code that doesn't need warnings at all; reach for `Returns` only when you specifically need the warning channel or its accumulating combinators.
6. **Accumulate errors is a design decision, not a default.** `Returns`'s error channel is always a list, so accumulation (`&&&`, `apply`, `merge`, `validateAll`, `traverseList`) is built-in. The plain `Result<'T,'Error>` extensions, by contrast, are first-error-wins by default (matching `Result`'s usual semantics) — the `...With` combinators (`apply2With`, `map2With`, `zipWith`, …) exist specifically for callers who want accumulation on a raw `Result<'T,'Error list>` without switching to `Returns`.
7. **No hidden mutation, no hidden I/O.** Every combinator in `Returns.fs`/`Validation.fs` is a pure function over its inputs. Side effects (logging, telemetry) are opt-in via `tee`/`successTee`/`failureTee`/`log`, which always return the original value unchanged — so adding a log line never changes your pipeline's behavior.

### 4. Pros and cons

#### Why use it

- **Warnings are first-class.** Engineering and data code is full of "valid, but…" outcomes, such as an extrapolated correlation, a value near a limit, or a default substituted for a missing input. `Returns` carries them next to the value, through every combinator, up to the report.
- **The choice between sequential and parallel is explicit.** `>>=` and `&&&` read differently, so accidentally stopping at the first validation error, or running dependent steps as if they were independent, shows up in the code.
- **Batteries included.** You get the computation expression with `and!` and `for`, traversals in both styles, warning aggregation, failure context, post-conditions, recovery, a validation DSL, and framework-agnostic test helpers.
- **Pure and predictable.** No hidden I/O or mutation, and side effects (`tee`, `log`) are opt-in. The behaviour is pinned by more than 500 tests, including property-based tests (FsCheck), including equivalence tests against earlier implementations.
- **Measured performance.** A clean pipeline costs one 32-byte `Success` per step, and everything is stack-safe and linear up to millions of elements. Load tests with time and memory budgets guard against regressions.
- **Small and dependency-free.** Only FSharp.Core is needed: 8.0.100 or later on `net8.0`, 10.0.100 or later on `net10.0`.

#### Why not, or when to be careful

- **It allocates.** `Returns` is a reference type, so the code inside a hot inner loop, which must not allocate per evaluation, should not use it (see [§8](#8-performance-and-zero-allocation-paths)).
- **Warnings and errors share one type.** You cannot tell from the type alone whether a message is a warning or an error. Where it sits (`Success` or `Failure`) decides.
- **A `Failure` may start with warnings.** Messages are chronological, so do not assume the first one is an error.
- **Messages are not free.** Since 3.0 adding a warning costs O(1), so loops that accumulate warnings are linear, but every warning is still an allocation (see [§8](#8-performance-and-zero-allocation-paths)).
- **It is F#-first.** It works from C#, but curried functions, the operators and the computation expression are awkward to use there.
- **There is no async support yet.** Nothing like `returnsTask { }` exists for `Task<Returns<…>>`; it is on the roadmap.
- **It has its own ecosystem.** It is not interchangeable with FsToolkit.ErrorHandling or FSharpPlus. Conversions to and from `Result`, `Choice` and `option` exist for the boundaries.
- **The license is noncommercial.** Commercial use is not covered by the PolyForm Noncommercial license.

### 5. API reference

Signatures use `'T` for the success type and `'M` for the message type. Every function has an XML doc comment, so IntelliSense shows the details. The notes below are what you need to pick the right function.

#### 5.1 Creating values

| Function | Signature | Notes |
| --- | --- | --- |
| `Returns.ok` | `'T -> Returns<'T,'M>` | Success, no warnings |
| `Returns.warn` | `'M -> 'T -> Returns<'T,'M>` | Success with one warning |
| `Returns.warnMany` | `'M seq -> 'T -> Returns<'T,'M>` | Success with several warnings |
| `Returns.fail` | `'M -> Returns<'T,'M>` | Failure with one error |
| `Returns.failMany` | `'M seq -> Returns<'T,'M>` | Failure with several errors; pass at least one |
| `Returns.tryCatch` | `('a -> 'b) -> 'a -> Returns<'b,exn>` | runs a function and turns an exception into a Failure; `OutOfMemoryException` is not caught |

#### 5.2 Inspecting and leaving the railway

| Function | Signature | Notes |
| --- | --- | --- |
| `Returns.(\|Pass\|Warn\|Fail\|)` | active pattern | `Pass v` for no warnings, `Warn (v, ws)`, `Fail errs` |
| `Returns.isSuccess` / `isFailure` / `hasWarnings` | `Returns<'T,'M> -> bool` | |
| `Returns.defaultValue` | `'T -> Returns<'T,'M> -> 'T` | **drops warnings and errors** |
| `Returns.defaultWith` | `('M list -> 'T) -> Returns<'T,'M> -> 'T` | fallback computed from the errors; drops warnings |
| `Returns.valueOrFailwith` | `Returns<'T,'M> -> 'T` | throws with every error joined; drops warnings |
| `Returns.either` | `('T * 'M list -> 'r) -> ('M list -> 'r) -> Returns<'T,'M> -> 'r` | the general eliminator |
| `Returns.iter` | `('T -> unit) -> Returns<'T,'M> -> unit` | runs on a Success value; ignores warnings (1.3.0) |
| `Returns.exists` / `forall` | `('T -> bool) -> Returns<'T,'M> -> bool` | `exists` is `false` on a Failure, `forall` is `true` (as `Result.exists`/`forall`) (1.3.0) |
| `Returns.contains` | `'T -> Returns<'T,'M> -> bool` | a Success holding an equal value (1.3.0) |
| `Returns.count` | `Returns<'T,'M> -> int` | 1 for a Success, 0 for a Failure (1.3.0) |
| `Returns.toList` / `toArray` | `Returns<'T,'M> -> 'T list` / `'T[]` | the value, **without its warnings**; empty on a Failure (1.3.0) |
| `Returns.foldValue` | `('S -> 'T -> 'S) -> 'S -> Returns<'T,'M> -> 'S` | single-value fold, like `Result.fold`; ignores warnings (1.3.0). Not `Returns.fold`, which folds a *sequence* of `Returns` |
| `Returns.foldBack` | `('T -> 'S -> 'S) -> Returns<'T,'M> -> 'S -> 'S` | like `foldValue`, container before state, like `Result.foldBack` (1.3.0) |

#### 5.3 Conversions

| Function | Signature | Notes |
| --- | --- | --- |
| `Returns.toResult` / `ofResult` | `Returns<'T,'M>` ↔ `Result<'T * 'M list, 'M list>` | lossless |
| `Returns.toPlainResult` | `Returns<'T,'M> -> Result<'T,'M list>` | **drops warnings** |
| `Returns.ofPlainResult` | `Result<'T,'M> -> Returns<'T,'M>` | for a `Result<'T,'M list>`, see its XML doc |
| `Returns.toOption` | `Returns<'T,'M> -> ('T * 'M list) option` | drops errors |
| `Returns.ofOption` | `'M -> 'T option -> Returns<'T,'M>` | `None` becomes a Failure of the given message |
| `Returns.toValueOption` / `ofValueOption` | like `toOption` / `ofOption`, with `voption` | no allocation for the option itself (1.3.0) |
| `Returns.toChoice` / `ofChoice` | `Returns<'T,'M>` ↔ `Choice<'T * 'M list, 'M list>` | lossless |

#### 5.4 Sequential composition (stops at the first failure)

| Function / operator | Signature | Notes |
| --- | --- | --- |
| `Returns.bind`, `>>=` | `('a -> Returns<'b,'M>) -> Returns<'a,'M> -> Returns<'b,'M>` | stops at the first failure; warnings in the order raised |
| `Returns.compose`, `>=>` | `('a -> Returns<'b,'M>) -> ('b -> Returns<'c,'M>) -> 'a -> Returns<'c,'M>` | Kleisli composition; `<=<` is right-to-left |
| `Returns.flatten` | `Returns<Returns<'T,'M>,'M> -> Returns<'T,'M>` | `bind id` |
| `returns { let! … }` | computation expression | `let!`, `do!`, `return`, `return!`, `if`, `match`, `for`, `while`, `try … with`, `try … finally`, `use` |

#### 5.5 Parallel composition (accumulates every failure)

| Function / operator | Signature | Notes |
| --- | --- | --- |
| `Returns.map`, `<!>` | `('a -> 'b) -> Returns<'a,'M> -> Returns<'b,'M>` | |
| `Returns.apply`, `<*>` | `Returns<'a -> 'b,'M> -> Returns<'a,'M> -> Returns<'b,'M>` | `f <!> a <*> b <*> c` |
| `Returns.map2` / `map3` / `map4` | `('a -> 'b -> 'c) -> Returns<'a,'M> -> Returns<'b,'M> -> Returns<'c,'M>` | cheaper than the operator form |
| `&&&` | `('a -> Returns<'b,'M>) -> ('a -> Returns<'c,'M>) -> 'a -> Returns<'b,'M>` | runs both checks on the same input and keeps the first value |
| `Returns.plus` | `addSuccess -> addFailure -> f1 -> f2 -> 'a -> Returns<…>` | the general form of `&&&` |
| `Returns.merge` | `addSuccess -> addFailure -> Returns<'a,'M> -> Returns<'b,'M> -> Returns<'c,'M>` | like `plus`, on values |
| `Returns.validateAll` | `('T -> Returns<unit,'M>) list -> 'T -> Returns<'T,'M>` | linear; prefer it to long `&&&` chains |
| `returns { let! … and! … }` | computation expression | `and!` accumulates, like `map2` |
| `Returns.zip` | `Returns<'a,'M> -> Returns<'b,'M> -> Returns<'a * 'b,'M>` | **exception: the first failure wins, no accumulation** |

#### 5.6 Collections

| Function | Signature | Failures |
| --- | --- | --- |
| `Returns.traverseList` | `('a -> Returns<'b,'M>) -> 'a list -> Returns<'b list,'M>` | accumulates |
| `Returns.traverseArray` | `('a -> Returns<'b,'M>) -> 'a[] -> Returns<'b[],'M>` | accumulates; no intermediate list |
| `Returns.sequenceList` | `Returns<'T,'M> list -> Returns<'T list,'M>` | accumulates |
| `Returns.traverseListFailFast` / `traverseArrayFailFast` | as above | stop at the first; the later items are not visited |
| `Returns.foldSteps` | `('S -> 'a -> Returns<'S,'M>) -> 'S -> 'a seq -> Returns<'S,'M>` | stops at the first; **the linear way to thread a state and collect warnings** |
| `Returns.fold` | `('S -> 'T -> 'S) -> Returns<'S,'M> -> Returns<'T,'M> seq -> Returns<'S,'M>` | folds existing `Returns` values; accumulates errors |
| `Returns.partition` | `Returns<'T,'M> list -> ('T * 'M list) list * 'M list list` | splits into successes and failures |

#### 5.7 Warnings, post-conditions and recovery

| Function | Signature | Notes |
| --- | --- | --- |
| `Returns.warnIf` | `('T -> bool) -> 'M -> Returns<'T,'M> -> Returns<'T,'M>` | the message is built even when not needed; do not re-apply it in a loop |
| `Returns.warnIfLazy` | `('T -> bool) -> (unit -> 'M) -> …` | builds the message only when the predicate holds |
| `Returns.warnIfWith` | `('T -> bool) -> ('T -> 'M) -> …` | like `warnIfLazy`, with the message built from the value |
| `Returns.filter` | `('T -> bool) -> 'M -> Returns<'T,'M> -> Returns<'T,'M>` | Success → Failure when the check fails; the earlier warnings are kept |
| `Returns.filterWith` | `('T -> bool) -> ('T -> 'M) -> …` | builds the message only on failure |
| `Returns.recover` | `('M list -> Returns<'T,'M>) -> Returns<'T,'M> -> Returns<'T,'M>` | Failure → fallback; mark the fallback with a warning |
| `Returns.failOnWarnings` | `Returns<'T,'M> -> Returns<'T,'M>` | a Success with warnings becomes a Failure ("strict mode") |
| `Returns.appendMessages` / `appendMessage` | `'M list -> Returns<'T,'M> -> Returns<'T,'M>` | appends messages to whichever case the value is in |

#### 5.8 Messages: transform, aggregate, add context

| Function | Signature | Notes |
| --- | --- | --- |
| `Returns.mapMessages` | `('M1 -> 'M2) -> Returns<'T,'M1> -> Returns<'T,'M2>` | changes the message type, e.g. from domain messages to report lines |
| `Returns.mapWarnings` / `mapErrors` | `('M -> 'M) -> Returns<'T,'M> -> Returns<'T,'M>` | only one channel |
| `Returns.dedupeWarnings` | `Returns<'T,'M> -> Returns<'T,'M>` | removes repeats and keeps first-occurrence order |
| `Returns.summariseWarnings` | `('M -> 'K) -> Returns<'T,'M> -> Returns<'T,'M * int>` | groups by key and counts |
| `Returns.withContextBy` | `('C -> 'M -> 'M) -> 'C -> Returns<'T,'M> -> Returns<'T,'M>` | wraps every error with a context (breadcrumbs) |

#### 5.9 Side effects

| Function | Notes |
| --- | --- |
| `Returns.successTee`, `failureTee`, `eitherTee` | run an action on one or both cases and return the input unchanged |
| `Returns.log logger record message` | writes a line through `logger` when `record` is true and returns the input unchanged |
| `Returns.tee` | runs a dead-end function on a plain value and returns the value |

#### 5.10 Test helpers (`ROP.Testing`)

These work with any test framework. On a mismatch they raise a plain exception whose message lists **every** message.

| Function | Returns | Fails when |
| --- | --- | --- |
| `getOrFail` | the value | the input is a Failure |
| `getWithWarnings` | value * warnings | the input is a Failure |
| `expectFailure` | the errors | the input is a Success |
| `expectFailureMatching pred` | `unit` | there is no error matching `pred` |
| `expectWarningMatching pred` | the value | there is no warning matching `pred`, or the input is a Failure |
| `expectNoWarnings` | the value | the input has warnings, or is a Failure |

#### 5.11 Validation DSL (`ROP.Validation`)

`Validation.fs` defines a validator builder for richer object/record validation:

- `ValidationItem` (`message`, `property`, `errorCode`) and `Validation.valid`
- Validator combinators for scalar, optional, collection, and nested values
- `createValidatorFor<'T>() { ... }` DSL

Example capabilities include:

- `validate`, `validateWhen`
- `validateRequired`, `validateUnrequired`, `validateRequiredWhen`, `validateUnrequiredWhen`
- `validateSingleCaseUnion`, `validateUnion`
- Primitive validators like `isGreaterThan`, `isNotEmpty`, `isNotEmptyOrWhitespace`, `hasLengthOf`, `eachItemWith`
- Composition helpers `withFunction`, `withValidator`, `withValidatorWhen` for nesting child-record validators

Each validator has the shape `string -> 'Property -> Returns<unit, ValidationItem>`: the DSL supplies the property name. A built validator is a plain function `'Record -> Returns<unit, ValidationItem>`, so it composes directly with `returns { }`, `>>=`, `and!` and the traversals. A worked example is in [§6, example 6](#6-recordproperty-validation-dsl-validationfs). The DSL collects every failing property.

Your own validators return `Validation.valid` or `Failure [ item ]` (this needs `open ROP` as well as `open ROP.Validation`; otherwise `Failure` is FSharp.Core's). A validator may also return warnings: they are kept, with the property path, when no check fails.

**Keeping the record.** To validate and continue with the record, map the success:

```fsharp
let validated (box: TestBox) : Returns<TestBox, ValidationItem> =
    box |> validateBox |> Returns.map (fun () -> box)

// every failing record reports all of its items; the whole list is checked:
let all = Returns.traverseList validated boxes
```

**Asynchronous validation (1.3.0).** `createAsyncValidatorFor<'T>()` is the counterpart of `createValidatorFor` for checks that need I/O (a database lookup, a web service). The declared checks run **concurrently** (8 at a time by default; `createAsyncValidatorWith<'T> n` sets the limit, and `1` runs them one after the other), and the result is a plain function `'T -> CancellationToken -> Task<Returns<unit, ValidationItem>>`.

| Operation | Checks |
| --- | --- |
| `validate`, `validateWhen` | the usual synchronous validators (`isNotEmpty`, `isGreaterThan`, ...) |
| `validateAsync`, `validateAsyncWhen` | asynchronous validators, `string -> 'a -> Task<Returns<unit, ValidationItem>>`; with the `When` form the check is **not even started** if the predicate is false |
| `validateRecord`, `validateRecordAsync` | a check on the whole record: reuse a validator built with `createValidatorFor`, or a cross-field or uniqueness rule |
| `validateRequired`, `validateUnrequired` (+ `...When`) and `validateRequiredAsync`, `validateUnrequiredAsync` (+ `...AsyncWhen`) | `option` properties: `None` is a failure (required) or a pass (unrequired); an asynchronous check is **not started** for `None` |
| `validateSingleCaseUnion`, `validateUnion` and `validateSingleCaseUnionAsync`, `validateUnionAsync` | properties wrapped in a union; a case that does not match skips the check (not even started) |
| `validateAsyncCt`, `validateAsyncWhenCt`, `validateRequiredAsyncCt`, `validateUnrequiredAsyncCt`, `validateRecordAsyncCt` | the same checks, but each validator also receives the run's **`CancellationToken`**: `string -> 'a -> CancellationToken -> Task<Returns<unit, ValidationItem>>` (build one with `satisfiesAsyncCt code message (fun value token -> ...)`), so an `HttpClient` or database call can stop early |

Nested child records: `withAsyncValidator childValidator` (and `withAsyncValidatorWhen predicate childValidator`) run an asynchronous validator built with `createAsyncValidatorFor` on a child property and prefix the paths (`"person.email"`); a `null` child is reported as `"person"`. With `withAsyncValidator` the nested validator runs with `CancellationToken.None` (its check has no token): cancelling the parent stops it from starting further checks, but a nested validator already running finishes. Use `withAsyncValidatorCt` (and `withAsyncValidatorWhenCt`) inside `validateAsyncCt` to forward the token to the nested checks. Every operation behaves like its synchronous namesake (the tests compare them on a grid of 144 profiles).

`satisfiesAsync code message predicate` builds an asynchronous validator from a `'a -> Task<bool>`; `toAsync` lifts a synchronous one so both can share a list.

**Cancellation reaches the checks (1.3.0).** The token of the run (`validator record token`) is handed to every `...Ct` check. It is cancelled when the caller cancels, and also when another check **raises an exception** (the run is going to fault, so the checks still running are told to stop). A check that returns a failure does not cancel the others: all failures are reported.

**Lists of child records: `eachItemWithAsync`.** `eachItemWithAsync maxDegreeOfParallelism itemValidator` validates every item of a sequence property, at most that many items at once, and reports the errors as `"items.[2].sku"` in **item order**, exactly like the synchronous `eachItemWith` (a `null` item is reported as `"items.[2]"`; a `null` sequence passes). The run's token reaches every item. Use it inside `validateAsyncCt`:

```fsharp
let validateOrder =
    createAsyncValidatorFor<Order>() {
        validateAsyncCt (fun o -> o.items) [ eachItemWithAsync 4 validateLine ]   // 4 lines at a time
    }
```

The concurrency of the items and that of the checks inside each item's validator multiply (4 items × 8 checks = up to 32 checks in flight): lower the inner limit with `createAsyncValidatorWith` if the service behind them is fragile.

```fsharp
let validateSignUp =
    createAsyncValidatorFor<SignUp>() {
        validate      (fun s -> s.Name)  [ isNotEmptyOrWhitespace ]
        validateAsync (fun s -> s.Email) [ satisfiesAsync "emailFree" "E-mail already used" (fun e -> users.IsFree e) ]
        validateRecord signUpRules                       // a sync validator made with createValidatorFor
    }

// Task<Returns<SignUp, ValidationItem>>, ready for returnsTask { }:
let result = validateSignUp signUp ct |> ReturnsTask.map (fun () -> signUp)
```

It reports **exactly what the synchronous validator reports for the same checks**: every failing check, and the errors in **declaration order**, never in completion order. It uses the same engine as `ReturnsTask.traverseArrayParallel` ([§5.13](#513-multitasking-parallel-and-asynchronous-130)), so the same rules apply: the checks must be safe to run concurrently; an exception in a check faults the task, unwrapped, with the one of the earliest declared check; a cancelled token raises `OperationCanceledException`; a `null` record is an `isNotNull` error.

**`null` records (1.3.0).** A `null` record is reported as an error and no longer throws `NullReferenceException`: validating a `null` root gives `Failure [ { message = "Must not be null"; property = ""; errorCode = "isNotNull" } ]`, and a `null` child record under `withValidator` is reported under the child's own path (`"Address"`, not `"Address."`).

#### 5.12 Extensions for `Result`, `Choice` and `option`

These modules **extend** the FSharp.Core modules of the same name: without any `open`, `Result.map` (FSharp.Core) and `Result.zip` (ROP) are both available.

**Functions removed because FSharp.Core has them.** Up to version 1.3.0, ROP had its own copy of these; the call you write does not change, and now resolves to FSharp.Core (same signature and behaviour):

| Removed from ROP | In FSharp.Core since |
| --- | --- |
| `Result.mapError` | 4.1.0 |
| `Result.isOk`, `isError`, `defaultValue`, `defaultWith`, `toOption` | 6.0.6 |

`Option` and `Choice` had no duplicate (FSharp.Core has no `Choice` module). The former code is kept, commented out, in `src/Result.Extension.fs`.

`Result.fold` is FSharp.Core's single-value fold. ROP's fold over a *sequence* of `Result` values is `Result.foldSeq` (named `fold` up to 1.3.0).

**Added in 2.0.0:**

| Function | Signature | Behaviour |
| --- | --- | --- |
| `Result.traverseList` | `('T -> Result<'U,'E>) -> 'T list -> Result<'U list,'E>` | stops at the first Error |
| `Result.sequenceList` | `Result<'T,'E> list -> Result<'T list,'E>` | the first Error wins |
| `Result.traverseListAll` | `('T -> Result<'U,'E>) -> 'T list -> Result<'U list,'E list>` | reports every error |
| `Result.require` | `('T -> bool) -> 'E -> Result<'T,'E> -> Result<'T,'E>` | fails an Ok that does not satisfy the condition |
| `Option.traverseList` / `sequenceList` | `('T -> 'U option) -> 'T list -> 'U list option` | `Some` only if every item is `Some` |
| `Option.ofString` | `string -> string option` | `None` for null, empty or white space |

- `Result.Extension.fs`: additional helpers for `Result<'T,'E>` — `either`, `apply`, `bimap`, `bindError`/`catch`, `toChoice`, `zip`/`zip3`/`unzip`/`unzip3`, accumulating `apply2With`/`map2With`/`zipWith` combinators, and the `Check` module of smart-constructor-style validators.
- `Choice.Extension.fs`: helpers for `Choice<'T,'E>` — `apply`, `map2`, `map3`, `bind`, `bindChoice2Of2`, `either`, accumulating `apply2With`/`apply3With`.
- `Option.Extension.fs`: helpers for `option<'T>` — `apply`, `zip`/`zip3`, `either`, `toResultWith`, `protect`.

These modules are independent utility layers and can be used outside the `Returns` workflow.

#### 5.13 Multitasking: parallel and asynchronous (1.3.0)

**Is it safe?** Yes, by construction. `Returns` is immutable (an F# union over immutable lists), so a value can be shared between threads without locks; the library has no module-level mutable state or cache, `ReturnsBuilder` has no fields, and every `mutable` or `ResizeArray` inside a function is local to that call. The only thing that can be unsafe is **the function you pass in**: it must not mutate shared state, because it may run on several threads at once.

The guiding rule: **the parallel and asynchronous functions return exactly what their sequential namesakes return.** Value, warnings and errors are combined **in input order**, never in completion order, so the result does not change from one run to the next. The test suite checks this over every combination of `Returns` shapes, several degrees of parallelism, and repeated stress runs with randomized timing, on one core and on four.

| Function | Signature (short) | Notes |
| --- | --- | --- |
| `ReturnsParallel.traverseArray` / `traverseList` | `ParallelOptions -> ('a -> Returns<'b,'M>) -> 'a[] -> Returns<'b[],'M>` | CPU-bound, on `Parallel.For`; accumulates every failure, like `Returns.traverseArray` |
| `ReturnsParallel.traverseArrayFailFast` / `traverseListFailFast` | same | stops at the first failure **by index**; items above it that have not started are skipped; every item below it is guaranteed to run |
| `ReturnsTask.bind` / `map` / `map2` | over `Task<Returns<'T,'M>>` | same semantics (and warning order) as `Returns.bind`/`map`/`map2`; `map2` runs both branches concurrently |
| `ReturnsTask.ofReturns` / `ofTask` | | wrap a `Returns` or a `Task<'T>` |
| `ReturnsTask.withTimeout` | `TimeSpan -> ('a -> 'M) -> ('a -> CancellationToken -> Task<Returns<'b,'M>>) -> 'a -> CancellationToken -> Task<…>` | a time limit per call: the token is cancelled when the time is up, giving a `Failure`. **Cooperative**: an operation that ignores the token runs to completion |
| `ReturnsTask.retry` | `RetryPolicy -> ('M list -> bool) -> ('a -> CancellationToken -> Task<Returns<'b,'M>>) -> 'a -> CancellationToken -> Task<…>` | repeats a `Failure` with exponential backoff and optional jitter; returns the **last** attempt; exceptions are not retried (use `tryCatchWith` inside) |
| `ReturnsTask.tryCatch` / `tryCatchWith` | `('a -> Task<'b>) -> 'a -> Task<Returns<'b,exn>>` | the asynchronous `Returns.tryCatch`: an exception (thrown synchronously or inside the task) becomes a `Failure`; `tryCatchWith` maps it to your own error type. A **cancellation is not turned into a Failure**: it still cancels the task |
| `ReturnsTask.traverseArray` / `traverseList` (+ `FailFast`) | `('a -> Task<Returns<'b,'M>>) -> 'a[] -> Task<Returns<'b[],'M>>` | sequential, one item after the other |
| `ReturnsTask.traverseArrayParallel` / `traverseListParallel` (+ `ParallelFailFast`) | `int -> CancellationToken -> ('a -> Task<Returns<'b,'M>>) -> 'a[] -> Task<…>` | at most `maxDegreeOfParallelism` items at once; cancellable; fail-fast by index |
| `ReturnsTask.traverseArrayParallelCancellable` / `traverseListParallelCancellable` (+ `FailFast`) | `int -> CancellationToken -> ('a -> CancellationToken -> Task<Returns<'b,'M>>) -> 'a[] -> Task<…>` | the function **receives a token** that is cancelled when its result can no longer matter (see below) |
| `returnsTask { … }` | computation expression | `let!` over `Returns`, `Task<Returns>` and plain `Task` (`do! Task.Delay …`); **`and!` runs the branches concurrently** and accumulates every error; `for`, `while`, `try/with`, `try/finally`, `use` |

```fsharp
open System.Threading
open ROP

// CPU-bound: validate 100,000 records on 8 cores; same result as Returns.traverseList.
let validated = ReturnsParallel.traverseList (System.Threading.Tasks.ParallelOptions(MaxDegreeOfParallelism = 8)) validate records

// I/O-bound: query a service for every id, 10 at a time, cancellable.
let prices : System.Threading.Tasks.Task<Returns<Price list, Error>> =
    ReturnsTask.traverseListParallel 10 ct (fun id -> fetchPrice id) ids

// Two independent lookups at the same time; both errors are reported if both fail.
let customerAndOrder id =
    returnsTask {
        let! customer = loadCustomer id    // Task<Returns<Customer,Error>>
        and! order    = loadOrder id       // Task<Returns<Order,Error>>
        return customer, order
    }
```

`withTimeout` and `retry` have the shape the `...Cancellable` traversals expect, so they stack (here: 2 s per attempt, up to 3 attempts, 8 items at once):

```fsharp
let policy =
    { MaxAttempts = 3; BaseDelay = TimeSpan.FromMilliseconds 200.; MaxDelay = TimeSpan.FromSeconds 5.; Jitter = true }

let attempt = ReturnsTask.withTimeout (TimeSpan.FromSeconds 2.) (fun id -> Timeout id) fetchPrice
let resilient = ReturnsTask.retry policy (fun _ -> true) attempt
let prices = ReturnsTask.traverseListParallelCancellable 8 ct resilient ids
```

Only retry operations that are safe to repeat.

##### Rules and guarantees

- **Exceptions are not failures.** An exception thrown by your function faults the `Task` (or is rethrown, for `ReturnsParallel`), **unwrapped** (never an `AggregateException`) and always **the one of the lowest input index**, which is what the sequential traversal would have thrown. Use `try … with` inside `returnsTask { }`, or `Returns.tryCatch`, to turn an exception into a `Failure`.
- **Nothing is left running.** The traversals wait for every item they started before returning or throwing.
- **Cancellation.** With the plain functions, a cancelled token stops new items from starting and raises `OperationCanceledException` once the running ones have finished: running items are not interrupted, because they never see the token.
- **Cancelling the residual work (`...Cancellable`).** These variants hand your function a `CancellationToken`; pass it to the I/O calls (`HttpClient`, a database command, `Task.Delay`) so they stop early. The token is cancelled when the caller cancels, and, **only for the items above the deciding index**, when an item raises an exception or (in the `FailFast` variants) returns a `Failure`. Items below the deciding index are never cancelled, so the result is the same deterministic one. Nothing blocks a thread: the limit is a `SemaphoreSlim` awaited with `WaitAsync`.
- **Fail-fast is deterministic.** It stops at the first failure *by index*, not the first one to finish, so a slow failure at index 2 still wins over a fast one at index 6.
- **Order of side effects is not guaranteed.** Logging or counting inside your function happens in an unspecified order. `tee`/`log` on a parallel traversal are not ordered either.
- **Lazy sequences** are enumerated once, up front; they are never touched by two threads.
- Needs only FSharp.Core 8 (`task { }`), so no new dependency.

### 6. Examples

Every snippet below has been compiled and run against the library, and the results in the comments are the ones it produced. Each example opens the namespaces it needs. Example 11 reuses `checkedDrop` from example 8.

#### 1. Creating `Returns` values

```fsharp
open ROP

Returns.ok<int,string> 10                          // Success (10, [])
Returns.warn<int,string> "near the limit" 10        // Success (10, ["near the limit"])
Returns.warnMany<int,string> ["w1"; "w2"] 10        // Success (10, ["w1"; "w2"])
Returns.fail<int,string> "boom"                     // Failure ["boom"]
Returns.failMany<int,string> ["e1"; "e2"]           // Failure ["e1"; "e2"]
```

#### 2. Sequential composition (`>>=`, `>=>`) — short-circuit on first failure

```fsharp
open System
open ROP
open ROP.Returns.Operators

type Messages =
    | IsNegativeValue
    | AbsoluteValueExceed of int
    | IsOdd
    | IsEven

let checkIsEven (x:int) =
    if x % 2 = 0 then Returns.fail Messages.IsEven
    else Returns.warn Messages.IsOdd x

let checkIsNegative (x:int) =
    if x < 0 then Returns.fail Messages.IsNegativeValue
    else Returns.ok x

let checkIsLargerThan10 (x:int) =
    if Math.Abs(x) > 10 then Returns.fail (Messages.AbsoluteValueExceed 10)
    else Returns.ok x

// Piping values through binds:
Returns.ok 9 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10
// Success (9, [IsOdd])

Returns.ok -11 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10
// Failure [IsNegativeValue; IsOdd]   <-- warnings collected so far are kept even on failure

Returns.ok -20 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10
// Failure [IsEven]                   <-- -20 is even: the first check fails and the rest never runs

// Or compose the switch functions themselves (point-free, "Kleisli" composition):
let pipeline = checkIsEven >=> checkIsNegative >=> checkIsLargerThan10
-11 |> pipeline    // Failure [IsNegativeValue; IsOdd]
```

#### 3. Parallel composition (`&&&`) — accumulate every failure

```fsharp
open ROP
open ROP.Returns.Operators

type Request = { name: string; email: string }

let validateNameNotBlank (r: Request) =
    if r.name = "" then Returns.fail "Name must not be blank" else Returns.ok r

let validateNameLength (r: Request) =
    if r.name.Length > 10 then Returns.fail "Name must not be longer than 10 chars" else Returns.ok r

let validateEmailNotBlank (r: Request) =
    if r.email = "" then Returns.fail "Email must not be blank" else Returns.ok r

let validateRequest = validateNameNotBlank &&& validateNameLength &&& validateEmailNotBlank

validateRequest { name = "Alice Vien Dal Mare"; email = "" }
// Failure ["Name must not be longer than 10 chars"; "Email must not be blank"]
// -- both problems reported in one pass, instead of only the first one.

validateRequest { name = "Alice"; email = "good" }
// Success ({ name = "Alice"; email = "good" }, [])
```

#### 4. Applicative construction (`<!>`, `<*>`) — validate constructor arguments independently

```fsharp
open ROP
open ROP.Returns.Operators

let checkX x = if x >= 0 then Returns.ok x else Returns.fail "x<0!"
let checkY y = if y >= 0 then Returns.ok y else Returns.fail "y<0!"

let create x y =
    fun a b -> (a, b)
    <!> checkX x
    <*> checkY y

create  10  20   // Success ((10, 20), [])
create -10  20   // Failure ["x<0!"]
create -10 -20   // Failure ["x<0!"; "y<0!"]   <-- both arguments' errors accumulated
```

#### 5. The `returns { }` computation expression — `let!` (sequential) vs `and!` (parallel)

```fsharp
open ROP

// Sequential: short-circuits on the first failure.
let sequential : Returns<int,string> =
    returns {
        let! x = Returns.warn "wx" 3
        let! y = Returns.ok (x + 1)
        return x + y
    }
// Success (7, ["wx"])

// Parallel: both branches always run, and both branches' warnings/errors accumulate.
let parallel : Returns<int,string> =
    returns {
        let! x = Returns.warn "wx" 3
        and! y = Returns.warn "wy" 4
        return x + y
    }
// Success (7, ["wx"; "wy"])

let bothFail : Returns<int,string> =
    returns {
        let! _ = Returns.fail "e1"
        and! _ = Returns.fail "e2"
        return 0
    }
// Failure ["e1"; "e2"]   <-- and! never short-circuits, unlike let!
```

#### 6. Record/property validation DSL (`Validation.fs`)

```fsharp
open ROP.Validation

type Person = { name: string; age: int; email: string option }

let validatePerson = createValidatorFor<Person>() {
    validate (fun p -> p.name) [ isNotEmptyOrWhitespace ]
    validate (fun p -> p.age)  [ isGreaterThanOrEqualTo 0; isLessThan 150 ]
    validateRequiredWhen (fun p -> p.age > 18) (fun p -> p.email) [ isNotEmptyOrWhitespace ]
}

validatePerson { name = "Alice"; age = 30; email = Some "alice@test.com" }
// Success ((), [])

validatePerson { name = ""; age = 200; email = None }
// Failure [ { property = "name"; errorCode = "isNotEmptyOrWhitespace"; ... }
//          { property = "age";  errorCode = "isLessThan"; ... }
//          { property = "email"; errorCode = "validatorRequired"; ... } ]
// -- every failing property reported at once, not just the first one.
```

#### 7. Standalone `Result`/`Option` extensions (no `Returns` involved)

```fsharp
// no `open` needed: the Result / Choice / Option additions are available automatically

// Recover from an Error instead of just transforming it:
let withFallback : Result<int,string> = Result.bindError (fun _ -> Ok 0) (Error "not found")
// Ok 0

// Accumulate errors on a plain Result<'T, string list> without switching to Returns:
let combined =
    Result.apply2With (@) (fun a b -> a + b) (Error ["e1"]) (Error ["e2"])
// Error ["e1"; "e2"]

// Option parity helper:
Option.either (fun x -> string x) (fun () -> "none") (Some 42)   // "42"
```

#### 8. Post-conditions and recovery (`filter`, `filterWith`, `recover`)

`filter` turns a Success into a Failure when a check on its value fails. As with a failing `>>=` step, the warnings raised so far are kept, after the error. `filterWith` builds the error message from the value, and only when the check fails. `recover` goes the other way: it replaces a Failure with a fallback, and the fallback can say that it is one.

```fsharp
open ROP

let pressureDrop (flow: float) : Returns<float,string> =
    if flow <= 0.0 then Returns.fail "flow must be positive"
    else
        Returns.ok (0.8 * flow * flow)
        |> Returns.warnIfLazy (fun dp -> dp > 50.0) (fun () -> "high pressure drop")

let checkedDrop flow =
    pressureDrop flow
    |> Returns.filterWith (fun dp -> dp <= 100.0) (fun dp -> sprintf "pressure drop %.1f bar exceeds 100 bar" dp)

checkedDrop 5.0    // Success (20.0, [])
checkedDrop 9.0    // Success (64.8, ["high pressure drop"])
checkedDrop 12.0   // Failure ["pressure drop 115.2 bar exceeds 100 bar"; "high pressure drop"]

let readSensor (id: string) : Returns<float,string> =
    if id = "T2" then Returns.fail "sensor T2 offline" else Returns.ok 81.5

let temperature id =
    readSensor id
    |> Returns.recover (fun errs -> Returns.warn ("using design value 80.0: " + String.concat "; " errs) 80.0)

temperature "T1"   // Success (81.5, [])
temperature "T2"   // Success (80.0, ["using design value 80.0: sensor T2 offline"])
```

Unlike `defaultValue`, which leaves the railway with a bare value, `recover` keeps the substitution visible to everything downstream.

#### 9. Where did it fail? Breadcrumbs with `withContextBy`

`'TMessage` is generic, so the library can't prefix a label to it by itself. You say once how a context wraps a message, and every failure that passes through a labelled step gets wrapped:

```fsharp
open ROP

type Msg =
    | OutOfRange of quantity: string * value: float
    | InContext of context: string * inner: Msg

// Defined once per project.
let withContext context r = Returns.withContextBy (fun ctx m -> InContext (ctx, m)) context r

let nusselt (node: int) (re: float) : Returns<float,Msg> =
    (if re < 2300.0 then Returns.fail (OutOfRange ("Re", re)) else Returns.ok (0.023 * re ** 0.8))
    |> withContext $"node {node}"

let march (reynolds: float list) =
    reynolds
    |> List.indexed
    |> Returns.traverseListFailFast (fun (i, re) -> nusselt i re)
    |> withContext "tube-side march"

march [ 12000.0; 8000.0; 1500.0; 900.0 ]
// Failure [InContext ("tube-side march", InContext ("node 2", OutOfRange ("Re", 1500.0)))]
```

The failure says what went wrong (`Re = 1500`) and where: node 2 of the tube-side march. Node 3 is never evaluated, because the march is fail-fast.

#### 10. The same warning 100 times: `dedupeWarnings` / `summariseWarnings`

```fsharp
open ROP

let reynoldsAlongTube = [ for i in 0 .. 99 -> 1500.0 + 40.0 * float i ]

let nodeHeatTransfer (re: float) : Returns<float,string> =
    Returns.ok (0.023 * re ** 0.8)
    |> Returns.warnIfLazy (fun _ -> re < 3000.0) (fun () -> "Gnielinski: Re below 3000, extrapolated")

let profile = Returns.traverseList nodeHeatTransfer reynoldsAlongTube
// Success ([...100 values...], [38 identical warnings])

profile |> Returns.dedupeWarnings
// Success ([...], ["Gnielinski: Re below 3000, extrapolated"])

profile |> Returns.summariseWarnings id
// Success ([...], [("Gnielinski: Re below 3000, extrapolated", 38)])
```

`summariseWarnings` takes a key function. With a union message such as `Extrapolated of correlation * node`, grouping by the correlation alone collapses warnings that differ only in the node index.

#### 11. Testing with `ROP.Testing`

These helpers work with any test framework: a mismatch raises a plain exception, and xUnit, NUnit and Expecto all report it as a failure. Below, Expecto:

```fsharp
open Expecto
open ROP.Testing

let pressureDropTests =
    testList "pressure drop" [
        test "nominal flow passes, flagged as high" {
            let dp = checkedDrop 9.0 |> expectWarningMatching ((=) "high pressure drop")
            Expect.floatClose Accuracy.medium dp 64.8 "dp"
        }
        test "low flow is clean" {
            checkedDrop 2.0 |> expectNoWarnings |> ignore
        }
        test "excessive flow is rejected, keeping the earlier warning" {
            let errors = checkedDrop 12.0 |> expectFailure
            Expect.equal errors.Length 2 "the filter error plus the earlier warning"
        }
        test "zero flow is rejected" {
            checkedDrop 0.0 |> expectFailureMatching (fun m -> m.Contains "positive")
        }
    ]
```

On a mismatch, the exception message lists every message, not just the first:

```text
Expected Success, but got Failure with 2 error(s):
  [1] flow must be positive
  [2] U must be positive
```

#### 12. End to end: sizing a heat exchanger

This example uses every part of the library at once:

- the inputs are validated **in parallel**, so every problem is reported together;
- the calculation runs **sequentially**, raising warnings without stopping;
- the result gets a **post-condition**;
- the **edge** of the program turns everything into a report with `Pass | Warn | Fail`.

```fsharp
open ROP

type Stream = { Name: string; MassFlow: float; Cp: float; TIn: float; TOut: float }

type HxMsg =
    | NonPositive of field: string
    | TemperatureCross of deltaT: float
    | EnergyImbalance of percent: float
    | SmallApproach of deltaT: float
    | AreaTooLarge of area: float

let positive field (v: float) : Returns<float,HxMsg> =
    if v > 0.0 then Returns.ok v else Returns.fail (NonPositive field)

// Independent checks on one stream: all run, every failure reported.
let validateStream (s: Stream) : Returns<Stream,HxMsg> =
    s |> Returns.validateAll [
        fun s -> positive $"{s.Name}.MassFlow" s.MassFlow |> Returns.map ignore
        fun s -> positive $"{s.Name}.Cp" s.Cp |> Returns.map ignore ]

// Counter-current log-mean temperature difference.
let logMeanDeltaT (hot: Stream) (cold: Stream) : Returns<float,HxMsg> =
    let dt1 = hot.TIn - cold.TOut
    let dt2 = hot.TOut - cold.TIn
    if dt1 <= 0.0 || dt2 <= 0.0 then Returns.fail (TemperatureCross (min dt1 dt2))
    else
        Returns.ok (if abs (dt1 - dt2) < 1e-9 then dt1 else (dt1 - dt2) / log (dt1 / dt2))
        |> Returns.warnIfLazy (fun _ -> min dt1 dt2 < 5.0) (fun () -> SmallApproach (min dt1 dt2))

let design (hot: Stream) (cold: Stream) (u: float) : Returns<float,HxMsg> =
    returns {
        // Parallel: all three inputs are validated, every problem is reported at once.
        let! hot = validateStream hot
        and! cold = validateStream cold
        and! u = positive "U" u
        // Sequential: each step needs the previous one.
        let qHot = hot.MassFlow * hot.Cp * (hot.TIn - hot.TOut)
        let qCold = cold.MassFlow * cold.Cp * (cold.TOut - cold.TIn)
        let imbalance = 100.0 * abs (qHot - qCold) / qHot
        let! lmtd = logMeanDeltaT hot cold
        return! Returns.ok (qHot / (u * lmtd))
                |> Returns.warnIfLazy (fun _ -> imbalance > 2.0) (fun () -> EnergyImbalance (round imbalance))
    }
    // Post-condition on the result: the warnings raised so far are kept if it fails.
    |> Returns.filterWith (fun area -> area <= 500.0) (round >> AreaTooLarge)

// The edge of the program: the only place that pattern-matches.
let report r =
    match r with
    | Returns.Pass area       -> printfn "Area %.2f m2" area
    | Returns.Warn (area, ws) -> printfn "Area %.2f m2, with warnings: %A" area ws
    | Returns.Fail errs       -> printfn "Design rejected: %A" errs

let hot  = { Name = "hot";  MassFlow = 2.0; Cp = 4.18; TIn = 90.0; TOut = 60.0 }
let cold = { Name = "cold"; MassFlow = 3.0; Cp = 4.18; TIn = 20.0; TOut = 40.0 }

report (design hot cold 0.5)
// Area 11.19 m2

report (design hot { cold with TOut = 87.0 } 0.5)
// Area 35.12 m2, with warnings: [EnergyImbalance 235.0; SmallApproach 3.0]

report (design { hot with MassFlow = 0.0 } { cold with Cp = -1.0 } -0.5)
// Design rejected: [NonPositive "hot.MassFlow"; NonPositive "cold.Cp"; NonPositive "U"]

report (design hot { cold with TOut = 95.0 } 0.5)
// Design rejected: [TemperatureCross -5.0]

report (design hot cold 0.01)
// Design rejected: [AreaTooLarge 560.0]
```

Things to notice:

- **Invalid inputs:** the third case reports all three bad inputs at once, even though they come from two different streams and a scalar.
- **Warning order:** in the second case the warnings come out in the order they were raised.
- **Calculation errors:** a temperature cross is a failure of the calculation itself, found only after the inputs have been accepted, so it stops the sequential part.

A longer version, with layered and remapped error messages, is in [`examples/Examples.Returns.HeatExchanger.fsx`](https://github.com/GianFossi/ROP/blob/master/examples/Examples.Returns.HeatExchanger.fsx).

A second set of examples, nineteen scripts that validate the **geometry of pressure vessel components** (cylinders, cones, heads, flanges, gaskets, tubesheets, supports, linings), is in [`examples/PressureVessels`](https://github.com/GianFossi/ROP/blob/master/examples/PressureVessels/README.md) and described in [Appendix B](#appendix-b-pressure-vessel-geometry-examples).

### 7. Pitfalls

Each pitfall below was found in real use or while testing this library.

| # | Pitfall | What happens | Do this instead |
| --- | --- | --- | --- |
| 1 | No `open ROP.Returns.Operators` | `>>=`, `&&&`, `<!>` and `<*>` are not in scope, and the compiler says "this function takes too many arguments" | `open ROP.Returns.Operators` |
| 2 | `r <- r \|> Returns.warnIf …` in a loop *(before 3.0)* | quadratic: 20,000 steps allocated 1.6 GB | upgrade to 3.0, where it is linear (1.6 MB); `Returns.foldSteps` remains the clearer form when a state is threaded |
| 3 | Thousands of `&&&` validators that all warn *(before 3.0)* | quadratic: 4,000 validators allocated 257 MB | upgrade to 3.0 (0.7 MB); `Returns.validateAll` also avoids building 4,000 nested closures |
| 4 | `warnIf p $"Re = {re}"` / `filter p $"…"` | the string is formatted on **every** call, even when `p` is false (the common case) | `warnIfLazy`, `warnIfWith` or `filterWith` |
| 5 | `traverseList` where fail-fast was meant, or the reverse | `traverseList` **runs every element** and accumulates; the `FailFast` variants stop | pick the variant deliberately (see §5.6) |
| 6 | Taking `List.head` of a `Failure` as "the error" | it may be a warning raised before the failure | look for the message you need, or keep warnings and errors as different cases of your message type |
| 7 | Expecting `zip` to accumulate | `zip ea eb` returns only `ea` | `map2 (fun a b -> a, b)` or `and!` |
| 8 | `toPlainResult`, `toOption`, `defaultValue`, `valueOrFailwith` | the warnings are silently lost | `toResult` keeps them, or deal with them first (`failOnWarnings`, `successTee`) |
| 9 | A custom validator returning `Failure` with only `open ROP.Validation` | `Failure` is then FSharp.Core's exception function: confusing type errors | also `open ROP` |
| 10 | `open ROP.Returns.Operators` in numeric code | `&&&` hides the bitwise AND on integers | use `%` or `Microsoft.FSharp.Core.Operators.(&&&)`, or open the operators only where needed |
| 11 | Interpolated numbers in messages: `$"{x}"` | follows the current culture, so an Italian machine prints `115,2`, and floats print every digit (`115,20000000000002`) | `sprintf "%.1f" x`, which is invariant and formatted |
| 12 | Validating a `null` record with the DSL *(before 1.3.0)* | `NullReferenceException` | upgrade to 1.3.0: a `null` record is now reported as an `isNotNull` error |
| 13 | Constructing `Failure []` by hand | a "failure without errors" is reported as `Fail []` | always fail with at least one message (`Returns.fail`/`failMany`) |
| 14 | `Returns` in a per-node / per-iteration hot kernel | 32 B or more per step | struct state + flags enum in the kernel, `Returns` at the edge (§8) |
| 15 | `for` loops in `returns { }` before 1.2.0 | did not compile | upgrade to 1.2.0 or later |
| 16 | `Result.fold results` written for 1.3.0 (fold over a sequence) | type errors: `Result.fold` is now FSharp.Core's | use `Result.foldSeq` |
| 17 | An assembly compiled against 1.3.0 that calls `Result.isOk`, `defaultValue`, ... | `MissingMethodException`: ROP no longer contains those functions | recompile; the source does not change |
| 18 | A parallel/async traversal with a function that mutates shared state (a counter, a `Dictionary`, a `ResizeArray`) | data race: lost updates, corrupted collections. `Returns` itself is safe; your function is not | keep the function pure, or use `Interlocked`/`ConcurrentDictionary`; build the result from the returned `Returns`, not from side effects (§5.13) |
| 19 | Expecting side effects of a parallel traversal in input order | logs and counters run in an unspecified order (only the **result** is in input order) | collect what you need in the returned values or warnings |
| 20 | A recursion through `returns { return! ... }` or `>>=` that warns at every level, or a recursive `returnsTask { return! ... }`, before 3.0.2 | stack overflow: the process died at about 14,000 levels (`returns`, 1 MB stack) or 500 (`returnsTask`) | upgrade to 3.0.2: the next step continues on a fresh stack. A very deep recursion is still better written as a loop (`for`, `foldSteps`) |
| 21 | `match r with Success _ ...` or `Returns.successTee` at every step of a loop that accumulates warnings | quadratic: the list of warnings is rebuilt at each match (4,000 steps allocate 256 MB) | match `Succeeded`/`Failed`, test `hasWarnings`, or collect first and log once |

### 8. Performance and zero-allocation paths

#### Zero-allocation paths

The full design note is [docs/ZERO-ALLOC.md](https://github.com/GianFossi/ROP/blob/master/docs/ZERO-ALLOC.md). In short:

**Decision:** there is no `[<Struct>]` variant of `Returns`. Code that must not allocate per evaluation (per node, per iteration, per integration point) does not use ROP. It uses plain struct values and a `[<Flags>]` diagnostics enum, and converts to `Returns` **once**, at the edge (per solve or request).

**Why not a struct variant.** A struct prototype allocates nothing on the clean path, but:

- every warning still allocates a list cell and usually the message too;
- making warnings allocation-free means a flags enum, which is what the kernels already have;
- the whole API (operators, CE, traversals, `Validation`) would have to be duplicated.

**What `Returns` costs**, in bytes allocated per call, measured with `Bench/AllocProbe`:

| Scenario | v1.0.2 net8.0 | v1.0.2 net10.0 | v1.1.0–2.0 net8.0 | v1.1.0–2.0 net10.0 | v3.0 |
| --- | ---: | ---: | ---: | ---: | ---: |
| `Returns.ok x` | 32 B | 32 B | 32 B | 32 B | 32 B |
| `ok x >>= s >>= s >>= s`, no warnings | 560 B | 408 B | **128 B** | **128 B** | 128 B |
| `returns { let! … ×3 }`, no warnings | 448 B | 349 B | **128 B** | **128 B** | 128 B |
| `returns { let! … and! … and! … }` | 288 B | 288 B | **128 B** | **128 B** | 128 B |
| `validateAll` ×5 | 440 B | 440 B | **192 B** | **192 B** | 192 B |
| `fold`, 100 elements | 5,760 B | 5,760 B | **104 B** | **104 B** | 104 B |
| `traverseList`, 100 elements | 12,912 B | 12,912 B | **7,280 B** | **7,280 B** | 6,456 B |
| `Validation` DSL, valid record (7 checks) | 1,096 B | 1,096 B | **56 B** | **56 B** | 56 B |
| `warnIf` (false) vs `warnIfLazy` (false), interpolated message | 336 B | 336 B | 336 B → **32 B** | 336 B → **32 B** | 336 → **32** B |

Times improve by similar factors: for example, `fold` over 100 elements drops from 2.0 µs to 0.7 µs, and a `Validation` record from 671 ns to 112 ns. The design note has the full memory and time tables, and the list of what changed; every rewrite is checked against its previous implementation by the test suite.

The 3.0 column is the same on net8.0 and net10.0. Since v1.1.0, a clean pipeline costs one `Success` (32 B) per step on both runtimes. That is the minimum for a reference-type union.

**The boundary:**

| Layer | Runs | Uses |
| --- | --- | --- |
| Kernel | per node / iteration | struct state + flags enum, combined with `\|\|\|`; **no `Returns`** |
| Edge | once per solve / request | decode flags into `Returns.warnMany` / `Returns.fail`, then ordinary ROP upstream |
| Warm paths | per solve | `Returns` freely; prefer `warnIfLazy`, `traverseArray*`, and `dedupeWarnings`/`summariseWarnings` before reporting |

In ROP code that loops, accumulating warnings is linear since 3.0. `Returns.foldSteps` is the direct way to thread a state through the items; [docs/ZERO-ALLOC.md](https://github.com/GianFossi/ROP/blob/master/docs/ZERO-ALLOC.md) has the measurements.

Combining flags with `|||` also removes duplicate warnings for free: 100 out-of-range nodes set the same bit once. The design note has a worked example of the kernel/edge split.

To reproduce the figures:

```bash
dotnet run -c Release --project Bench/AllocProbe --framework net8.0
dotnet run -c Release --project Bench/AllocProbe --framework net10.0
```

For statistically sound timings, use the BenchmarkDotNet suite (add `--job short` for a quick run):

```bash
dotnet run -c Release --project Bench/Benchmarks --framework net8.0 -- --filter "*"
```

#### Load tests

`Test/Performance.fs` measures realistic workloads, from 50,000 to 1,000,000 elements, against time and memory budgets. Each run prints its figures, so the test suite doubles as a benchmark. See [§11](#load-tests-time-and-memory-budgets).

---

## Part II: Developing the library

### 9. Prerequisites

To **build, test, or reference** this library you need:

| Requirement | Notes |
| --- | --- |
| **.NET 10 SDK** (`10.0.x`), plus the **.NET 8 runtime** | The library multi-targets `net8.0` (LTS) and `net10.0`. The .NET 10 SDK builds both, and running the `net8.0` tests needs the .NET 8 runtime (or install both SDKs). F# tooling (`dotnet fsi`, the F# compiler) ships bundled with the .NET SDK — no separate install is required. |
| **Git** | To clone the repository and (if publishing) to tag releases. |
| An editor with F# support (optional, but recommended) | [VS Code](https://code.visualstudio.com/) + [Ionide](https://marketplace.visualstudio.com/items?itemName=Ionide.Ionide-fsharp), **Visual Studio 2022** (17.8+) with the *".NET desktop development"* workload, or **JetBrains Rider**. |

To **publish a new version to NuGet.org via the GitHub Actions workflow** (recommended path) you additionally need:

| Requirement | Notes |
| --- | --- |
| A [nuget.org](https://www.nuget.org/) account | Used to configure a Trusted Publishing policy — no API key needed for this path. |
| A Trusted Publishing policy on nuget.org | See [Option A](#option-a--automated-via-github-actions-recommended) below for the exact fields. |
| Push access to this GitHub repository | Needed to push a version tag that triggers the publish workflow, and to configure the `NUGET_USER` repository secret. |

To **publish manually from the command line** instead (Option B below), you need a classic NuGet API key rather than Trusted Publishing: create one at nuget.org → your profile → *API Keys* → *Create*, scoped to the `Ganfoss.ROP` package (or "push new packages and package versions" while it doesn't exist yet).

Verify your local setup with:

```bash
dotnet --version        # should print 10.0.x
dotnet --list-sdks
dotnet --list-runtimes  # should include Microsoft.NETCore.App 8.0.x and 10.0.x
```

#### What the PC administrator has to do

On a locked-down corporate machine, the following steps typically require **administrator/elevated rights** and should be done once per machine:

1. **Install the .NET 10 SDK and the .NET 8 runtime.**
   - Windows: `winget install Microsoft.DotNet.SDK.10` and `winget install Microsoft.DotNet.Runtime.8` (or the MSI installers from [dotnet.microsoft.com](https://dotnet.microsoft.com/download)). The installer writes to `Program Files` and registers the SDK machine-wide, which needs admin rights.
   - The installer also adds `dotnet` to the **system** `PATH`; a user-level install (`dotnet-install.ps1 -InstallDir <user folder>`) is possible without admin rights but then `PATH` must be adjusted per user.
2. **Allow outbound HTTPS access** (through the corporate firewall / proxy) to:
   - `api.nuget.org` and `www.nuget.org` — required for `dotnet restore` and for publishing packages.
   - `github.com` and `objects.githubusercontent.com` — required to clone/pull and for GitHub Actions runners (if self-hosted).
3. **Configure a corporate NuGet proxy/feed**, if the organization mandates one, by adding a `NuGet.Config` (solution-level or `%APPDATA%\NuGet\NuGet.Config`) pointing at the internal feed, with any required authentication (PAT, API key, or Windows auth).
4. **(Optional) Install the IDE** — Visual Studio 2022 (with the F#/".NET desktop development" workload) or VS Code — both typically require admin rights to install machine-wide, though VS Code also offers a per-user installer that does not.
5. **Grant the developer permission to set environment variables / repository secrets**, if the publish workflow is to be used:
   - A machine/user environment variable (e.g. holding a classic API key) if publishing manually from the command line.
   - Or, for the CI publish workflow (which uses Trusted Publishing, not a stored API key), a **GitHub repository secret** named `NUGET_USER` holding the nuget.org username (Settings → Secrets and variables → Actions → New repository secret) — this requires *admin/maintainer* rights on the GitHub repository, not on the PC itself.

None of the day-to-day `dotnet build` / `dotnet test` / `dotnet pack` commands below require admin rights once the SDK is installed and network access is allowed.

### 10. Repository structure

```text
ROP/
├── ROP.sln
├── README.md
├── CLAUDE.md
├── .github/workflows/
│   ├── ci.yml                 # build, scripts check, API check, tests, DLL artifact on every push/PR
│   ├── publish.yml            # pack + publish to NuGet.org + GitHub Release on a `v*` tag
│   └── benchmarks.yml         # weekly / on-demand benchmarks with the allocation gate
├── src/                       # the library
│   ├── ROP.fsproj
│   ├── Messages.fs            # message collection with constant-time append
│   ├── Returns.fs             # core type + operators + `returns { }` CE builder
│   ├── Returns.Parallel.fs    # `ReturnsParallel`: CPU-bound parallel traversals
│   ├── Returns.Task.fs        # `ReturnsTask` + `returnsTask { }`: async, bounded-parallel and cancellable
│   ├── Testing.fs             # framework-agnostic test assertions (`ROP.Testing`)
│   ├── Validation.fs          # record/property validator DSL
│   ├── AutoOpen.fs            # opens ROP.Extensions in referencing projects
│   ├── Result.Extension.fs    # standalone Result<'T,'Error> helpers
│   ├── Choice.Extension.fs    # standalone Choice<'T,'U> helpers
│   └── Option.Extension.fs    # standalone option<'T> helpers
├── examples/                  # runnable scripts (`dotnet fsi examples/<name>.fsx`), checked by CI
│   ├── Example.Result.fsx
│   ├── Examples.Result.CylinderGeometry.fsx
│   ├── Examples.Returns.General.fsx
│   ├── Examples.Returns.HeatExchanger.fsx
│   ├── Examples.Returns.RecordPipeline.fsx    # needs a Debug build of src/
│   ├── Examples.Returns.Validation.Series.fsx
│   ├── Examples.Returns.Validation.Parallel.1.fsx
│   ├── Examples.Returns.Validation.Parallel.2.fsx
│   ├── Examples.Validation.CylinderGeometry.fsx
│   └── PressureVessels/       # 19 scripts: geometry validation of pressure vessel components (Appendix B)
├── docs/
│   ├── MANUAL.md              # user manual, organised by problem
│   ├── CheckManual.fsx        # runs every F# block of the manual (CI)
│   ├── GenerateReference.fsx  # writes the function reference of the manual (CI checks it)
│   ├── TESTING.md             # the layers of testing, the 3.0.1 stress campaign, results and findings
│   └── ZERO-ALLOC.md          # hot paths vs ROP: measured costs and the boundary
├── Bench/
│   ├── AllocProbe/            # allocation probe backing ZERO-ALLOC.md (not in ROP.sln)
│   ├── Benchmarks/            # BenchmarkDotNet suite (not in ROP.sln)
│   ├── Stress/                # stress scenarios: scaling, cost, edge cases, deep recursion, fuzz, soak (not in ROP.sln)
│   ├── CheckAllocations.fsx   # allocation regression gate
│   └── allocations-*.json     # allocation baselines, one per target framework
└── Test/
    ├── Test.fsproj
    ├── Concurrency.fs         # ReturnsParallel and ReturnsTask
    ├── ConcurrencyLimits.fs   # limits: 1M steps, 100k chains, timeouts, retries
    ├── ValidationAsync.fs     # asynchronous validation DSL
    ├── Properties.fs          # FsCheck property tests
    ├── Performance.fs         # load tests with time and memory budgets
    └── Program.fs             # Expecto test suite and entry point
```

#### Technology stack

- **Language**: F#
- **Runtime**: .NET 8 LTS and .NET 10 (`TargetFrameworks: net8.0;net10.0`; `LangVersion` pinned per framework)
- **Library project**: `src/ROP.fsproj` (NuGet package id `Ganfoss.ROP`)
- **Tests**: Expecto (`Test/Test.fsproj`)
- **Solution**: `ROP.sln`

#### Where to start reading the code

1. `src/Returns.fs` — core type + operators + CE builder
2. `src/Validation.fs` — validator DSL
3. `examples/Examples.Returns.General.fsx` — quick mental model
4. `Test/Program.fs` — behavior coverage and edge cases

### 11. Build, run and test

#### Commands

From the repository root. Build and tests need no network access after the first restore.

```bash
# Build the whole solution
dotnet build ROP.sln

# Run the Expecto test suite, once per target framework
# (dotnet run needs --framework because the project multi-targets)
dotnet run --project Test/Test.fsproj --framework net8.0
dotnet run --project Test/Test.fsproj --framework net10.0

# Run only tests whose name contains a given fragment
dotnet run --project Test/Test.fsproj --framework net8.0 -- --filter "Returns - bind"
```

#### Test organization

Tests are in `Test/` (Expecto) and grouped by behavior:

- **`Returns - …`**: one list per combinator group (creation, conversions, `bind`, `apply`, `map`, `&&&`, `fold`, `foldSteps`, `filter`, `recover`, `warnIf*`, traversals, aggregation, context, and more).
- **`ReturnsBuilder - …`**: `let!`, `and!`, and `for` loops in the computation expression.
- **`Result.Extension`, `Choice.Extension`, `Option.Extension`**: the stand-alone extensions. `AutoOpen - …` (`Test/AutoOpen.fs`) checks that they extend FSharp.Core without `open ROP`, and `Returns - single-value functions` compares the `Returns` functions with FSharp.Core's `Result` ones.
- **`Validation - …`**: the validators and the DSL.
- **`Testing - assertion helpers`**: `ROP.Testing`.
- **`Performance rewrites - equivalence with previous implementations`**: every optimized combinator is compared with a verbatim copy of its previous code, over every combination of inputs.
- **`Integration - …`**: end-to-end scenarios.
- **`ReturnsParallel`, `ReturnsTask - …`** (`Test/Concurrency.fs`): equivalence with the sequential functions, cancellation, `tryCatch`, `withTimeout` and `retry`.
- **`Validation … async`** (`Test/ValidationAsync.fs`): the asynchronous DSL against the synchronous one.
- **`Returns - properties …`** (`Test/Properties.fs`): FsCheck laws and equivalences.
- **`Performance - intensive usage (time and memory budgets)`**: the load tests, in `Test/Performance.fs`.

The test entry point composes all test lists into a single `All Tests` suite.

The tests are one layer of a larger campaign (documentation checks, load tests with budgets, the allocation gate, stress scenarios). [`docs/TESTING.md`](https://github.com/GianFossi/ROP/blob/master/docs/TESTING.md) describes every layer, how to run it, what a failure means, and the results of the 3.0.1 stress campaign; [Appendix A](#appendix-a-testing-campaign-and-results) summarises them.

#### Warnings and example scripts

XML documentation warnings (3390, and 3520 for a comment in a position where it is ignored) are enabled in the library, test and benchmark projects, and warnings are errors on CI (`CI=true` reproduces it locally). CI also runs every script in `examples/` with warnings as errors:

```bash
dotnet build src/ROP.fsproj -c Debug -f net8.0      # needed by Examples.Returns.RecordPipeline.fsx
dotnet fsi --warnon:3390 --warnaserror+ examples/Examples.Returns.General.fsx
```

#### Stress scenarios

`Bench/Stress` (outside `ROP.sln`) holds the scenarios of the stress campaign. Each prints measurements and is not a gate; run it before a release and after a change to the core or the multitasking code:

```bash
dotnet run -c Release --project Bench/Stress --framework net8.0 -- scaling    # also: cost, retained, edges, fuzz [s], soak [s]
dotnet run -c Release --project Bench/Stress --framework net8.0 -- deep warned 1000000   # in its own process: an overflow kills it
```

#### Load tests (time and memory budgets)

`Test/Performance.fs` runs intensive, realistic workloads and checks both the result and the cost:

| Scenario | Items | What it exercises |
| --- | ---: | --- |
| Marching solver, clean / with 50 defective nodes | 50,000 | `&&&` input checks, a `>>=` chain, `warnIfLazy`, `filterWith`, `withContextBy`, `traverseArray`, `summariseWarnings` |
| Validation DSL, 10% invalid records | 20,000 | `createValidatorFor`, 9 checks per record |
| CE pipeline | 100,000 | `let!` / `and!` / `and!` / `let!` / `filter` |
| CE `for` loop collecting warnings | 200,000 | `returns { for … do do! … }` |
| `traverseList`, `>>=` chain, `fold` | 1,000,000 | stack safety at scale |
| Linearity guards | n and 2n | bytes per item must not grow with size, which catches accidental O(n²) |

Each scenario has a **`PerfBudget`** with two limits:

- `MaxMilliseconds`: the wall-clock time of the measured run;
- `MaxBytesPerItem`: the bytes allocated per processed item, with separate values for Debug and Release builds.

A warm-up run comes first, and every run prints a line like:

```text
[perf] marching solver: 50k nodes, clean     50000 items     14.7 ms     294.1 ns/item     323.2 B/item  gen0=1
```

There is also a 1M-node `foldSteps` march. Two environment variables control the load tests:

| Variable | Effect |
| --- | --- |
| `ROP_PERF_TIME_SCALE` | Multiplies every time budget (default `1`). CI sets it to `3` because shared runners are slower. |
| `ROP_PERF_SKIP=1` | Skips the load tests. |

Memory budgets are never scaled. Allocations are deterministic, and identical on net8.0 and net10.0, so exceeding one means the code changed, not the machine.

### 12. Publishing

#### Publishing to NuGet.org

##### Option A — Automated, via GitHub Actions (recommended)

`.github/workflows/publish.yml` builds, tests, packs, and pushes the package whenever a tag matching `v*` or `V*` is pushed, then also creates a GitHub Release with the `.nupkg` and a zipped DLL attached.

Publishing to NuGet.org uses **[Trusted Publishing](https://learn.microsoft.com/en-us/nuget/nuget-org/trusted-publishing)** (OIDC) instead of a long-lived API key: the workflow exchanges a short-lived GitHub Actions token for a ~1-hour NuGet API key at push time via the [`NuGet/login`](https://github.com/NuGet/login) action, so there's no secret API key to store or rotate for this path.

**One-time setup:**

1. Log into [nuget.org](https://www.nuget.org/) → click your username → **Trusted Publishing** → add a new policy with:
   - **Repository Owner:** `GianFossi`
   - **Repository:** `ROP`
   - **Workflow File:** `publish.yml` (just the file name, not the `.github/workflows/` path)
   - **Environment:** leave blank (this workflow doesn't use a GitHub Environment)
2. In the GitHub repository, go to **Settings → Secrets and variables → Actions → New repository secret**, name it `NUGET_USER`, and set it to your nuget.org profile/username (**not** your email address). (Requires admin/maintainer rights on the repo — see [What the PC administrator has to do](#what-the-pc-administrator-has-to-do) if you don't have them.) This isn't a secret in the sensitive sense — it's just kept out of the workflow file so it isn't hardcoded in a public file.
3. If the repository is private, a freshly created Trusted Publishing policy is only *temporarily* active for 7 days until the first successful publish confirms the repo/owner IDs — publish once within that window, or restart the 7-day window from the nuget.org UI.

**Every release:**

```bash
# Bump to whatever version you want to publish, e.g. 1.2.3
git tag v1.2.3
git push origin v1.2.3
```

Pushing the tag triggers the workflow, which:

1. Restores, builds (`Release`), and runs the full test suite — the publish is aborted if any test fails.
2. Extracts the version number from the tag (`v1.2.3` → `1.2.3`).
3. Runs `dotnet pack src/ROP.fsproj -p:PackageVersion=1.2.3` to produce the `.nupkg`.
4. Trades the job's GitHub OIDC token for a short-lived NuGet API key, then pushes to `https://api.nuget.org/v3/index.json` with `--skip-duplicate`.
5. Publishes a GitHub Release for the tag with the `.nupkg` and a `ROP-1.2.3-dll.zip` (containing `ROP.dll` + `ROP.xml`) attached.

##### Option B — Manual publish from your own PC

Trusted Publishing currently only covers GitHub Actions — publishing from the command line still needs a classic API key from nuget.org (your account → *API Keys*).

```bash
# 1. Build & test first
dotnet build ROP.sln --configuration Release
dotnet run --project Test/Test.fsproj --configuration Release --framework net8.0
dotnet run --project Test/Test.fsproj --configuration Release --framework net10.0

# 2. Pack, specifying the version explicitly (-p:PackageVersion overrides the
#    <Version> in the .fsproj, which is only the fallback for local packs)
dotnet pack src/ROP.fsproj --configuration Release -p:PackageVersion=1.2.3 --output ./nupkgs

# 3. Push to NuGet.org with your API key
dotnet nuget push ./nupkgs/Ganfoss.ROP.1.2.3.nupkg `
  --api-key <YOUR_NUGET_API_KEY> `
  --source https://api.nuget.org/v3/index.json `
  --skip-duplicate
```

> On Windows PowerShell, replace the trailing `` ` `` line continuations with a single line, or use PowerShell's backtick as shown; on bash/macOS/Linux use `\` instead.

#### Publishing / consuming locally (no NuGet.org involved)

Useful while developing the library alongside a consuming project, or on a machine without NuGet.org access.

##### Option 1 — Direct project reference (fastest, for active development)

From the consuming project:

```bash
dotnet add reference ../path/to/ROP/src/ROP.fsproj
```

Changes to the library are picked up on the next build — no packing/publishing step at all.

##### Option 2 — A local NuGet folder feed

1. Pack the library into a local folder instead of pushing anywhere:

   ```bash
   dotnet pack src/ROP.fsproj --configuration Release -p:PackageVersion=0.0.1-local --output C:\local-nuget-feed
   ```

2. Register that folder as a NuGet package source (once per machine, or per solution via a `NuGet.Config`):

   ```bash
   dotnet nuget add source C:\local-nuget-feed --name ROP-local
   ```

3. From the consuming project, install it like any other package:

   ```bash
   dotnet add package Ganfoss.ROP --version 0.0.1-local --source ROP-local
   ```

Re-run step 1 with a bumped version (NuGet caches by version number, so reusing the same version after a rebuild won't pick up new bits) whenever you want the consumer to see local changes.

##### Option 3 — Seed your local NuGet cache directly

If you'd rather not maintain a folder feed, you can drop the packed `.nupkg` straight into your user-wide NuGet cache so it resolves like any restored package:

```bash
dotnet nuget push ./nupkgs/Ganfoss.ROP.0.0.1-local.nupkg --source %USERPROFILE%\.nuget\packages
```

(On Windows the cache is `%USERPROFILE%\.nuget\packages`; on macOS/Linux it's `~/.nuget/packages`.) This requires no admin rights — it's entirely within your user profile.

#### The README on NuGet

This file is packed into the NuGet package (`PackageReadmeFile` in `src/ROP.fsproj`), so nuget.org shows it on the package page. Keep it self-contained:

- **Links:** link to repository files with absolute `https://github.com/GianFossi/ROP/blob/master/...` URLs, because relative paths do not resolve on nuget.org.
- **Markup:** use no raw HTML.
- **Images:** only images from hosts nuget.org trusts, such as `img.shields.io` and `github.com` badges.

---

## Part III: Project

### 13. TODO and future developments

#### Next minor releases (1.x, additive only)

- [x] **Async validation: collections and cancellation.** `eachItemWithAsync` and a cancellation token that reaches the property checks (`...Ct` operations). *Done in 1.3.0.* Still open: the same for the `required/unrequired` union operations (only the property, option and record forms have a `...Ct` version).
- [x] **Per-item timeout and `retry` with backoff** (`ReturnsTask.withTimeout`, `retry`). *Done in 1.3.0.*
- [ ] **API documentation site:** generated from the XML docs with `fsdocs`, published on GitHub Pages.
- [x] **SourceLink and a symbols package (`.snupkg`):** step into the library while debugging. *Done in 1.3.0.*
- [x] **Property-based tests (FsCheck):** the functor, monad and applicative laws, and traversal and parallel equivalences (`Test/Properties.fs`). *Done in 1.3.0.* Still open: associativity of `bind` and the full ordering rules in [§3](#where-warnings-and-errors-go), which depend on the planned 3.0 ordering change.
- [x] **BenchmarkDotNet suite in CI:** `Bench/Benchmarks`, run weekly and on demand by `.github/workflows/benchmarks.yml`, reports kept as artifacts. *Done in 1.3.0.*
- [ ] **Repository clean-up:** remove or move the obsolete files (`src/Validate (OBSOLETE).fs`; the old installer project `Setup/` has been removed). The `.fsx` examples were renamed, moved to `examples/` and are now checked by CI.

#### Version 3.0

- [x] **Messages in a dedicated collection** (`Messages<'M>`, a rope with constant-time append). A `[<Struct>] Returns` was not attempted. *Done in 3.0.*
- [x] **One ordering rule:** messages are chronological. *Done in 3.0.*
- [x] **Failures that cannot be empty.** *Done in 3.0.*
- [x] **Severity or separate message types:** decided to keep a single `'TMessage`; put the severity in your message type.
- [x] **Naming clean-up:** `isSuccess`, `warnMany`, `failMany`, `appendMessages`, parameter typos. *Done in 3.0.*
- [x] **Validation DSL returns `Returns`.** *Done in 3.0.*
- [x] **Remove the `Result.Extension` duplicates of FSharp.Core** and rename `ROP.Result.fold`. *Done, see the changelog.*
- [ ] **C# facade** (additive, the F# API does not change): extension methods (`Map`, `Bind`, `Match`, `Tap`, `Ensure`, `WarnIf`), factories (`Returns.Ok`, `Warn`, `Fail`), LINQ query syntax, `Task` variants, and read access without F# types. See `TODO.md`.
- [ ] **Review the `Choice` extensions**, which are rarely used, for removal or a separate package.

Contributions and discussion: <https://github.com/GianFossi/ROP/issues>.

### 14. Changelog

#### 3.0.2

Fixed (found by the stress campaign of [Appendix A](#appendix-a-testing-campaign-and-results)):

- `hasLengthOf`, `hasMinLengthOf` and `hasMaxLengthOf` raised `ArgumentNullException` on a `null` string or sequence; `eachItemWith` raised `NullReferenceException` on a `null` collection. They now return a `Failure` ("Must not be null"). `eachItemWithAsync` also fails on a `null` sequence, where it used to pass. If you relied on a `null` collection being valid, check it before.
- A fail-fast parallel traversal lost the real error when a cancellation callback registered on the item's token threw: the caller got an `AggregateException` instead of the `Failure`. Exceptions of cancellation callbacks are now ignored.
- Stack overflow, which kills the process, in a recursion through `returns { return! ... }` or `>>=` with a warning at every level (about 14,000 levels with a 1 MB stack), and in a recursive `returnsTask { return! ... }` whose steps complete synchronously (about 600 levels). When the stack runs short, the next step now continues on a fresh stack (`Returns.bind`: a thread with a 64 MB stack) or on the thread pool (`ReturnsTask.bind`). One million levels were tested.
- `Returns.appendMessage` allocated 104 B per message instead of 40 B.
- A function that returned a `null` `Task` to a traversal or to `ReturnsTask.bind` ended in a `TaskCanceledException` that hid the cause; it is now an `InvalidOperationException` that says the function returned null.
- `isNotEqualTo nan` accepted a NaN (IEEE says `nan <> nan`) and `isEqualTo nan` rejected one. In both, a NaN now equals a NaN (`Validation.sameValue`); other types behave as before.

Added: three public helpers of `Returns` that exist only because `bind` is inline (`applyOnFreshStack`, `bindOnFreshStack`, `hasStackRoom`; hidden from the editor, not part of the documented API); `[<InlineIfLambda>]` on the function of `Returns.bind` and `>>=` (no change of behaviour or allocations); the `Bench/Stress` project; `docs/TESTING.md`; the geometry examples of [Appendix B](#appendix-b-pressure-vessel-geometry-examples).

#### 3.0.1

Fixed: the code generated for a `returns { }` block doubled at every `let!`/`do!`, because the builder forced the rest of the block to be inlined in the two places where `Returns.bind` calls it. Compilation slowed down and the DLL grew: 14 `let!` gave a 5 MB assembly, or stopped the compiler with `FS0193`. The size is now linear in the number of steps. Values, message order and, in Release, allocations do not change. **Recompile the projects that use ROP** to get the smaller code.

Note: in Release, a function that calls itself with `return!` still runs in constant stack space while its steps raise no warnings. In Debug the F# compiler does not emit tail calls, so very deep recursion (about a million calls) overflows the stack there; for long loops use `Returns.foldSteps` or a `for` loop in `returns { }`.

#### 3.0.0

Breaking changes:

- Messages are **chronological** in every combinator, including `>>=`, `let!`, `>=>` and `filter`: in a `Failure`, earlier warnings come before the errors.
- `Returns` stores a `Messages<'M>` collection; the union cases are `Succeeded` and `Failed`. `Success` and `Failure` remain as patterns and constructors with lists, so source code does not change.
- A `Failure` cannot be empty.
- Validators return `Returns<unit, ValidationItem>`; `ValidationState` (`Ok`/`Errors`) and the `toReturns...` functions are removed.
- Renamed: `isSuccess`, `warnMany`, `failMany`, `appendMessage`, `appendMessages`.

Allocation: a pipeline without warnings costs the same as in 2.0, and `map2` and repeated `warnIf` allocate less. One thing costs more: matching `Success`/`Failure` on a result returned by a function the compiler does not inline builds temporary objects (about 56 B per match). In hot paths match the cases `Succeeded`/`Failed`, which allocate nothing. The traversals, `fold`, `foldSteps`, `validateAll` and the CE loops build their lists in order: compared with 2.0 they allocate up to 50% less with warnings or failures, and are up to 40% faster (measured on net8.0; without warnings the time is about the same).

Fixed: `ReturnsTask.retry` with a zero `BaseDelay` raised `ArgumentException` from the 1026th attempt (also in 1.3.0 and 2.0.0).

#### 2.0.0

- New: `Result.traverseList`, `sequenceList`, `traverseListAll`, `require`; `Option.traverseList`, `sequenceList`, `ofString`.

- **Breaking:** the `Result`, `Choice` and `Option` modules moved from `ROP` to `ROP.Extensions`, which is **opened automatically** in referencing projects (`src/AutoOpen.fs`). Code writing the full name `ROP.Result.x` must write `ROP.Extensions.Result.x`.
- **Breaking:** `Result.fold` renamed `Result.foldSeq`, so that `Result.fold` is FSharp.Core's.
- **Removed** `Result.isOk`, `isError`, `defaultValue`, `defaultWith`, `toOption`, `mapError`, which FSharp.Core provides.
- Assemblies compiled against 1.3.0 that use these modules must be recompiled.
- The library folder is now `src/`; the example scripts are in `examples/`, with names describing their content. Three scripts that no longer ran were fixed.
- Standard file headers and completed XML documentation; documentation warnings are checked by CI.
- A [user manual](https://github.com/GianFossi/ROP/blob/master/docs/MANUAL.md) whose examples are executed by CI.
- The unused Visual Studio installer project (`Setup/`) has been removed.

#### 1.3.0

This release only adds; code written against 1.2.x compiles unchanged.

- **SourceLink and symbols:** the package now ships a `.snupkg` and embeds SourceLink information, so a debugger can step into the library source from GitHub.
- **Property-based tests (FsCheck):** laws and equivalences checked on generated values (`Test/Properties.fs`).
- `ReturnsTask.tryCatch` / `tryCatchWith`: the asynchronous `Returns.tryCatch`; a cancellation is not turned into a `Failure`.
- **Cancellation reaches the validation checks:** `validateAsyncCt`, `validateAsyncWhenCt`, `validateRequiredAsyncCt`, `validateUnrequiredAsyncCt`, `validateRecordAsyncCt`, `satisfiesAsyncCt`, `withAsyncValidatorCt`/`withAsyncValidatorWhenCt`, and `eachItemWithAsync` for lists of child records ([§5.11](#511-validation-dsl-ropvalidation)).
- **API guard:** the package is validated against the last release on every `dotnet pack` (also in CI), and warnings are errors on CI, so a breaking change or a new warning cannot be released by accident.
- `ReturnsTask.withTimeout` and `retry` (with the `RetryPolicy` record): per-call time limit and exponential backoff.
- **Allocation regression gate:** the benchmark workflow fails when a benchmark allocates more than the committed baseline.
- **Benchmarks:** a BenchmarkDotNet suite (`Bench/Benchmarks`) with a weekly CI workflow that keeps the reports.

- `Returns` gets the single-value functions of FSharp.Core's `Result` module: `iter`, `exists`, `forall`, `contains`, `count`, `toList`, `toArray`, and `foldBack`. `foldValue` is the counterpart of `Result.fold`; it has a different name because `Returns.fold` already folds a sequence of `Returns`. All of them ignore warnings, and each is tested against FSharp.Core's function on every shape of `Returns`.
- `Returns.toValueOption` and `Returns.ofValueOption` are the `voption` versions of `toOption` and `ofOption`.
- **Deprecation notice:** `Result.isOk`, `isError`, `defaultValue`, `defaultWith`, `toOption` and `mapError` of `Result.Extension` duplicate FSharp.Core 8. They are unchanged and verified identical; prefer FSharp.Core's. They will be removed in 2.0 ([§5.12](#512-extensions-for-result-choice-and-option)).
- Documented a pitfall: `ROP.Result.fold` hides FSharp.Core's `Result.fold` after `open ROP` (pitfall 16).
- **Multitasking, safe by construction ([§5.13](#513-multitasking-parallel-and-asynchronous-130)):**
  - `ReturnsParallel.traverseArray`/`traverseList` (and `FailFast`): CPU-bound parallel traversals on `Parallel.For`.
  - `ReturnsTask`: `bind`, `map`, `map2`, sequential traversals, and bounded-parallel traversals with a `CancellationToken`.
  - `ReturnsTask.traverseArrayParallelCancellable`/`traverseListParallelCancellable` (and `FailFast`): the function receives a `CancellationToken` that is cancelled for the running items above a failure or exception, so the residual work stops instead of running to completion.
  - The `returnsTask { }` computation expression: `let!` over `Returns`, `Task<Returns>` and `Task`; `and!` runs concurrently; loops, `try/with`, `try/finally`, `use`.
  - Every parallel or asynchronous function returns **exactly what its sequential namesake returns**: messages in input order, the first failure and the first exception **by index**, never by completion time.
- `Validation.toReturns` and `Validation.toReturnsWith` bridge the validation DSL to `Returns` ([§5.11](#511-validation-dsl-ropvalidation)).
- A `null` record in the validation DSL is now reported as an `isNotNull` error instead of throwing `NullReferenceException`; a `null` child record is reported under the child's own property path.
- `createAsyncValidatorFor` / `createAsyncValidatorWith`: asynchronous validation DSL with concurrent checks, same errors in the same (declaration) order as the synchronous one; `satisfiesAsync`, `toAsync`, `toReturnsAsync`, `toReturnsWithAsync` ([§5.11](#511-validation-dsl-ropvalidation)).
- The asynchronous validation DSL has the same operations as the synchronous one (`validateRequired`, `validateUnrequired`, `validateSingleCaseUnion`, `validateUnion`, the `...When` forms, each also in an asynchronous version) plus nested child validators (`withAsyncValidator`, `withAsyncValidatorWhen`).
- More than 120 new tests (more than 520 in total, including 18 FsCheck properties), run on `net8.0` and `net10.0`. The concurrency tests compare every function with its sequential version on every shape of `Returns`, with several degrees of parallelism, and repeat randomized stress runs (they were also run on a single core).
- The NuGet package now declares the FSharp.Core floor per target framework: `net8.0` requires FSharp.Core **8.0.100** (it used to inherit the SDK's 10.0.115, forcing it on .NET 8 projects), `net10.0` requires 10.0.100. The `net8.0` tests run against FSharp.Core 8.0.100.

#### 1.2.0

This release only adds; code written against 1.1.x compiles unchanged.

- `Returns.filter` and `Returns.filterWith` add post-condition checks, turning a Success into a Failure when a predicate fails. The warnings collected so far are kept after the error, as with a failing `>>=` step. `filterWith` builds the message from the value, and only when the check fails.
- `Returns.foldSteps` threads a state through a sequence one step at a time (a monadic fold). It stops at the first failure and collects warnings in chronological order. This is the **linear** way to write a marching or iterative calculation: re-applying `warnIf` to one accumulating value in a loop is quadratic (1.6 GB for 20,000 steps, against 4 MB with `foldSteps` + `warnIfLazy`).
- `Returns.recover` provides error recovery: the errors go to a compensation function whose result replaces the Failure. That result can be a fallback Success, ideally with a warning saying so, or a different Failure.
- `for` loops inside `returns { }` now compile. They never did before: the builder's `Source` member only accepted `Returns` values, and the compiler applies `Source` to the sequence of a `for` loop too.
- `Returns.ToString()` no longer throws `NullReferenceException` when a message is `null`.
- Load tests with time and memory budgets are new; see [§11](#load-tests-time-and-memory-budgets).
- There are 98 more tests (387 in total). They include coverage for the `Result` extensions (`map2`–`map4`, `mapError`, `flatten`, `merge`, `zip`, `partition`, `fold`, `foldList`, the tee functions, `compose`, `protect`), `Returns.log`, and complex-object integration scenarios.

#### 1.1.0

This release only adds; code written against 1.0.x compiles unchanged.

- `warnIfLazy` builds the warning message only when the predicate holds.
- `ROP.Testing` provides test assertions that work with any test framework.
- `dedupeWarnings` and `summariseWarnings` collapse repeated warnings.
- `traverseListFailFast`, `traverseArray` and `traverseArrayFailFast` complement `traverseList`, which accumulates every failure.
- `withContextBy` builds breadcrumb trails on failures.
- `ofPlainResult` and `toPlainResult` convert to and from plain `Result`.
- Performance, with semantics unchanged:
  - `bind`, `>>=` and `returns { let! … }` allocate one `Success` per step, 3–4× less than before.
  - `fold`, `traverseList` and `sequenceList` allocate 2–55× less and run 2–3× faster.
  - Validating a valid record with the `Validation` DSL allocates about 20× less and runs about 6× faster.
  - See [§8](#8-performance-and-zero-allocation-paths).

#### 1.0.2 and earlier

The first public releases: the `Returns` type and its combinators, the `returns { }` builder with `and!`, the validation DSL, and the `Result`/`Choice`/`Option` extensions. Multi-targeting of `net8.0` and `net10.0` arrived in 1.0.2. The full history is in the [GitHub releases](https://github.com/GianFossi/ROP/releases).

### 15. License

Ganfoss.ROP is released under the **[PolyForm Noncommercial License 1.0.0](https://polyformproject.org/licenses/noncommercial/1.0.0)** (see [LICENSE](https://github.com/GianFossi/ROP/blob/master/LICENSE)):

- **Allowed:** use, modification and redistribution for any noncommercial purpose. That includes personal use, research, education, and use by noncommercial organizations such as charities, educational and public research institutions, and government bodies.
- **Not covered:** commercial use.

The same license file ships inside the NuGet package.

---

## Appendix A. Testing campaign and results

The library is tested in layers, from the cheapest to the most expensive. The complete description (how to run each layer, what a failure means, how to add a check) is in [`docs/TESTING.md`](https://github.com/GianFossi/ROP/blob/master/docs/TESTING.md).

| Layer | What it catches |
| --- | --- |
| Documentation warnings as errors | malformed XML comments |
| Unit tests (Expecto) | a combinator returns the wrong value or order of messages |
| Property tests (FsCheck) | the functor, monad and applicative laws, and the parallel and asynchronous equivalences, on random inputs |
| Concurrency tests | cancellation, timeout, retry, limits (1M steps, 100,000 chains) |
| Load tests with budgets | time, bytes per item, and linearity (n against 2n) |
| Allocation gate (BenchmarkDotNet) | an allocation regression in the hot paths (16 benchmarks, each target framework) |
| Manual, reference and example scripts | documentation that does not compile or has drifted from the API |
| Public API check | a breaking change against the last release |
| **Stress campaign** (`Bench/Stress`) | scaling, crashes, null and extreme inputs, races, memory growth over time |

### The stress campaign of 3.0.1

Seven scenarios: `scaling` (17 workloads at n, 2n, 4n), `cost`, `retained`, `edges`, `deep` (recursion in its own process), `fuzz` (laws, rope against a list model, parallel against sequential) and `soak` (sustained concurrent load with failures, timeouts and cancellations).

| Result (Windows 11 x64, 16 logical cores, Release, 27/12/2026) | net8.0 | net10.0 |
| --- | --- | --- |
| Unit, property, concurrency and load tests | 566 passed | 566 passed |
| Allocation gate | 16 benchmarks, 0 problems | 16 benchmarks, 0 problems |
| `fuzz`, 30 s: random cases, mismatches | 58,183, 0 | 60,912, 0 |
| `soak`, 40 s: rounds, wrong results | 2,589, 0 | 2,588, 0 |
| Live memory at the end of the soak | 0.17 MB | 0.14 MB |
| Scaling: linear workloads | 15 of 17 | |
| Recursion with a warning at every level, 1 MB stack | 1,000,000 levels (died at about 14,000 before 3.0.2) | |
| Recursive `returnsTask`, synchronous steps | 100,000 levels (died at about 600 before 3.0.2) | |

The first run, on Linux x64 with 2 cores (26/12/2026), found the problems below. Every one became a test, and the numbers above were measured after the fixes.

| # | Finding | Status in 3.0.2 |
| --- | --- | --- |
| 1 | Length validators crashed on `null` | fixed: a `Failure` |
| 2 | `eachItemWith` crashed on `null` | fixed: a `Failure` (also `eachItemWithAsync`) |
| 3 | A fail-fast traversal could lose the real error | fixed |
| 4 | Stack overflow in recursive `returnsTask { return! }` | fixed |
| 5 | Stack overflow in recursive `returns { return! }` with warnings | fixed |
| 6 | `appendMessage` used 104 B per message instead of 40 B | fixed |
| 7 | Matching `Success`/`Failure` at every step of a warning loop is quadratic | documented (use `Succeeded`/`Failed`) |
| 8 | The Debug test run failed an allocation budget | Debug budget raised |
| 9 | A function returning a null `Task` ended in a `TaskCanceledException` that hid the cause | fixed: an `InvalidOperationException` that says so |
| 10 | `isNotEqualTo nan` accepted a NaN | fixed: a NaN equals a NaN in `isEqualTo` and `isNotEqualTo` |

| Cost per run (Windows, Release) | net8.0 time | net10.0 time | Allocated |
| --- | ---: | ---: | ---: |
| `Result.bind` x3 (FSharp.Core) | 20.9 ns | 1.4 ns | 0 B |
| `Returns >>=` x3 | 16.0 ns | 12.9 ns | 96 B |
| `returns { let! }` x3 | 25.8 ns | 19.4 ns | 96 B |
| `Returns` failure short-circuit x3 | 14.3 ns | 18.5 ns | 96 B |
| `returnsTask { let! }` x2 | 236 ns | 143 ns | 456 B |
| exception thrown and caught | 3,667 ns | 1,196 ns | about 200 B |

Checked again on 27/12/2026 after the release of 3.0.2 (Windows 11, 16 logical cores, Release): 566 tests passed on both frameworks, the load tests kept their budgets, and the `scaling` workloads grew exactly as before (15 of 17 linear, the two Success/Failure and `successTee` loops quadratic by design). Reference figures of the load tests (net8.0 / net10.0): `>>=` chain of 1M steps 36 / 35 ns per step and 96 B; `traverseList` of 1M elements 110 / 118 ns and 64 B; `foldSteps` over 1M nodes with a warning every other node 151 / 173 ns and 96 B; `Succeeded`/`Failed` matching 3.6 / 2.6 ns and 0 B per result; a validation DSL record 192 / 246 ns and 138 B. Memory kept: 40 B per message in the rope, 32 B in a list. On net10.0 `Result.bind` is probably inlined by the JIT, which most likely explains its 1.4 ns (not verified), so the comparison with `Returns` favours FSharp.Core more than on net8.0; the extra cost of a `Returns` step is its allocation (96 B for three steps), not its time.

A message kept in a `Returns` costs 40 B. Allocation figures are deterministic; times come from a development PC and are indicative.

**Limits of the campaign:** the first run used FSharp.Core 8.0.102 and 10.0.115 (not the pinned 8.0.100 and 10.0.100) and Expecto, FsCheck and Mono.Cecil built from source; the 3.0.2 build, tests (net8.0 and net10.0), example scripts and package validation also passed on the Linux CI runner, and the allocation gate on Linux (`benchmarks.yml`, run by hand on 27/12/2026); macOS was not tested.

## Appendix B. Pressure vessel geometry examples

[`examples/PressureVessels`](https://github.com/GianFossi/ROP/blob/master/examples/PressureVessels/README.md) holds nineteen runnable scripts that check the **geometry** of pressure vessel components with the validation DSL. Each defines the component as a record (a choice, such as the shape of a head, as a union whose cases carry the dimensions that type needs), builds a validator, and prints the outcome for a sound case and for broken ones:

```text
ASME, torispherical R = D, r = 10 %            => valid
ASME, torispherical with small knuckle         => INVALID: Shape [knuckleRadius]
EN 13445, crown above the outside diameter     => INVALID: Shape [crownRadius]
ASME, 40 degrees                               => valid, warnings: AxialLength [halfAngle]
```

A **hard rule** (an impossible shape, a limit of the code) is an error; a **customary or recommended value** is a warning, which is what the `Returns` type tracks next to the success value.

| Script | Component |
| --- | --- |
| `01.CylindersAndPipes` | cylinders (courses and circumferential welds, out-of-roundness) and pipes (wall after mill tolerance) |
| `02.ConicalConcentric` | concentric cones: sharp, with knuckle and flare, intermediate welds, half apex angle |
| `03.ConicalEccentric` | eccentric cones: offset, flat on side, angle of each side |
| `04.ZForging` | transition with a welded flat bottom with a large opening ("Z" forging) |
| `05.FlatHeadsWelded` | welded flat heads: integral, butt-welded, fillet-welded, single groove |
| `06.FormedHeads` | hemispherical, semi-ellipsoidal and torispherical heads, with and without straight flange |
| `07.PetalHeads` | petal heads: central spherical cap and petals along the edge |
| `08.MainFlanges` | main flanges: no hub, straight, single and double slope hub; butt weld, slip-on, socket weld |
| `09.Gaskets` | classic, lenticular, delta, welded with lips and with hollow lips |
| `10.BoltedCovers` | main bolted covers, flat and dished |
| `11.Tubesheets` | tubesheets: fixed, floating, U-tube; four tube layouts |
| `12.ReinforcementRings` | reinforcement rings and the limit of reinforcement |
| `13.SaddleSupports` | saddle supports |
| `14.BracketSupports` | bracket supports |
| `15.SkirtSupports` | skirt supports |
| `16.LiquidLevels` | liquid levels inside, vertical and horizontal |
| `17.InternalLiningClad` | internal lining: clad and weld overlay |
| `18.InternalLiningRefractory` | internal lining: refractory layers, with the temperatures through the wall |
| `19.ExternalInsulation` | external thermal insulation |

**Read this before using them.** These scripts check dimensions; they are not a design calculation, they do not contain the text of the codes, and the sample dimensions are invented. Every limit is commented with the clause of ASME VIII-1, EN 13445-3 or TEMA it comes from, written from memory of the usual editions: check each one against the edition you design to. Some types (each sketch of the flat heads, each flange type of the codes) are modelled by the data they need and by their consistency, not clause by clause.
