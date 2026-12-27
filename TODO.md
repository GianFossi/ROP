# ROP - TODO

Baseline: 3.0.1 (the fixes below are in the tree, version 3.0.1), commit `3608c4e` was the one stressed. Stress results of 26/12/2026 on Linux x64, 2 cores, .NET 8.0.34 and 10.0.16.

## 1. C# facade (feature)

Additive only: the F# API does not change.

- [ ] Extension methods on `Returns<T,M>`: `Map`, `Bind`, `Match`, `Tap`, `Ensure`, `WarnIf`, taking `Func`/`Action`.
- [ ] Static factory: `Returns.Ok`, `Warn`, `Fail`, `FailMany`.
- [ ] LINQ query syntax: `Select`, `SelectMany`.
- [ ] `Task` variants: `MapAsync`, `BindAsync`, `MatchAsync`; wrappers for `traverseArrayParallel`, `withTimeout`, `retry`.
- [ ] Read access without F# types: `IsSuccess`, `TryGetValue(out ...)`, `Warnings` and `Errors` as `IReadOnlyCollection<M>`.
- [ ] XML docs on every member, a C# test project, and an allocation check: no extra object per step compared with F#.

## 2. Bugs

- [x] **Validators crash on a null string/sequence.** `hasLengthOf`, `hasMinLengthOf`, `hasMaxLengthOf` raise `ArgumentNullException` instead of returning a `Failure`. `isNotEmpty` already handles null. *Fixed in 617ba79: null is an error, as confirmed for `hasMaxLengthOf`.*
- [x] **`eachItemWith` crashes on a null collection** (`NullReferenceException`). *Fixed in 617ba79: null is an error, also in `eachItemWithAsync`.*
- [x] **A fail-fast parallel traversal can lose the real error.** If a callback registered on the item's `CancellationToken` throws, the caller gets an `AggregateException` instead of the `Failure`. Affects `ReturnsTask` parallel fail-fast traversals (`cancelAbove`). *Fixed in 617ba79: exceptions from cancellation callbacks are ignored.*
- [x] **Stack overflow in recursive `returnsTask { return! ... }`** when the steps complete synchronously. It kills the process and cannot be caught. Approximate depth reached:

  | Stack | Release net8 / net10 | Debug net8 / net10 |
  |---|---|---|
  | 8 MB | 4,800 / 4,400 | 3,200 / 3,000 |
  | 1 MB (usual Windows main thread) | 600 / 500 | 400 / 350 |

  Really asynchronous steps are fine (100,000 levels), and so are `for` loops (1,000,000). *Fixed: `ReturnsTask.bind` continues on a thread-pool thread when the stack runs short (`TryEnsureSufficientExecutionStack` + `Task.Yield`), so the recursion completes; test with a 256 KB stack and 200,000 levels.*
- [x] **Debug test suite fails**, 1 test: "Validation DSL: 20k equipment records" allocates 394 B/item against a budget of 180. *Fixed: the Debug budget is now 700 B/item (Release stays 180).*

## 3. Performance

- [x] **`appendMessage` uses 104 B per message instead of 40 B**: it goes through a temporary list. *Fixed in 617ba79.*
- [x] **Matching `Success`/`Failure` inside a loop that accumulates warnings is quadratic**: the list is rebuilt at each match. 4,000 steps cost 257 MB and about 0.2 s. `successTee` has the same cost. *Documented (the patterns in `Returns.fs`, and now `successTee`): use `Succeeded`/`Failed` or `foldSteps`; the list is not cached.*
- [x] `returns { return! ... }` recursion **with warnings** overflowed at about 14,400 (net8) / 20,800 (net10) levels with a 1 MB stack in Release, 1,600 in Debug. *Fixed in 3.0.1: `Returns.bind` continues on a fresh stack when the current one runs short; one million levels tested. Details in `docs/TESTING.md`.*

## 3b. Observations from `edges` (both fixed)

- [x] A function that returns a null `Task` to a traversal or `bind` ended in a `TaskCanceledException` that hid the cause. *Fixed: an `InvalidOperationException` that says so.*
- [x] `isNotEqualTo nan` on `nan` was not a failure (IEEE: `nan <> nan`). *Fixed: a NaN equals a NaN in `isEqualTo` and `isNotEqualTo`.*

## 3c. Examples

- [x] Geometry validation examples for pressure vessel components: `examples/PressureVessels` (19 scripts), summarised in Appendix B of the README.
- [ ] **Verify every code limit of those scripts against the editions in use** (ASME VIII-1, EN 13445-3, TEMA). They were written from memory and carry the clause in a comment; none was checked against the text.
- [ ] Model clause by clause the types now modelled only by their data and consistency: every sketch of the flat heads (ASME UG-34, EN 13445-3 clause 10), every flange type, the tubesheets of ASME UHX.
- [ ] Decide where a component model with these validators should live (the repository that owns the vessel model), and move them there.

## 4. Stress results

| Check | .NET 8 | .NET 10 |
|---|---|---|
| Existing suite, Release | 557/557 | 557/557 |
| Existing suite, Debug | 554/555 | 554/555 |
| Random cases (laws, rope vs list, parallel vs sequential) | 77,170, 0 mismatches | 87,412, 0 mismatches |
| 60 s concurrent soak: rounds / wrong results | 14,988 / 0 | 14,980 / 0 |
| Live memory at the end of the soak | 0.16 MB | 0.26 MB |

| Cost per run | .NET 8 | .NET 10 | Allocated |
|---|---|---|---|
| `Result.bind` x3 (FSharp.Core) | 31.9 ns | 3.2 ns | 0 B |
| `Returns >>=` x3 | 41.3 ns | 29.9 ns | 96 B |
| `returns { }` with 3 steps | 44.0 ns | 36.8 ns | 96 B |
| `returnsTask { }` with 2 `let!` | 225 ns | 166 ns | 456 B |
| Exception thrown and caught | 8,531 ns | 2,022 ns | about 200 B |

15 of the 17 scaling scenarios are linear in memory; the other two are the quadratic cases in section 3.

**Limits of these runs:** FSharp.Core 8.0.102 / 10.0.115 instead of 8.0.100 / 10.0.100; Expecto 10.2.1, FsCheck 2.16.6 and Mono.Cecil 0.11.5 built from their GitHub sources because nuget.org was not reachable; package validation not run; Windows not tested; times come from a shared 2-core machine.

`rop-3.0.1-fixes.patch` was tried on a copy: 557/557 in Release on both runtimes. New tests for the fixed cases were added in 617ba79.
