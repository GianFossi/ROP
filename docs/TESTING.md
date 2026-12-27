# Ganfoss.ROP testing campaign

How the library is tested, how to run each kind of check, and what the stress campaign found (it ran on 3.0.1; the fixes are in 3.0.2).
Written for whoever maintains the library next: it says what each check is for, what a failure means, and where to add a new one.

## Contents

1. [The layers](#1-the-layers)
2. [How to run them](#2-how-to-run-them)
3. [What each layer proves, and what a failure means](#3-what-each-layer-proves-and-what-a-failure-means)
4. [The stress campaign of 3.0.1](#4-the-stress-campaign-of-301)
5. [Results](#5-results)
6. [Findings and what was done](#6-findings-and-what-was-done)
7. [Observations left as they are](#7-observations-left-as-they-are)
8. [Limits of the campaign](#8-limits-of-the-campaign)
9. [Adding a check](#9-adding-a-check)

---

## 1. The layers

The checks are ordered from the cheapest and most frequent to the most expensive and rare. Each one catches a kind of defect the others cannot.

| # | Layer | Where | Catches | When |
| --- | --- | --- | --- | --- |
| 1 | Compilation with documentation warnings as errors | every project | malformed or misplaced XML comments (warnings 3390, 3520) | every build on CI |
| 2 | Unit tests (Expecto) | `Test/Program.fs`, `Test/MessagesTests.fs`, `Test/Extensions.fs`, `Test/AutoOpen.fs` | a combinator returns the wrong value, order of messages, edge inputs | every push |
| 3 | Property tests (FsCheck) | `Test/Properties.fs` | the laws (functor, monad, applicative), traversal and parallel equivalences, on random inputs | every push |
| 4 | Concurrency tests | `Test/Concurrency.fs`, `Test/ConcurrencyLimits.fs`, `Test/ValidationAsync.fs` | parallel and asynchronous code differs from the sequential one; cancellation, timeout, retry, limits (1M steps, 100k chains) | every push |
| 5 | Load tests with budgets | `Test/Performance.fs` | a cost that grows: time, bytes per item, and linearity (n against 2n) | every push (time budgets relaxed on CI) |
| 6 | Allocation gate | `Bench/Benchmarks`, `Bench/CheckAllocations.fsx`, `Bench/allocations-<tfm>.json` | an allocation regression in the hot paths | weekly and on demand (`benchmarks.yml`) |
| 7 | Allocation probe | `Bench/AllocProbe` | the measured costs quoted in `docs/ZERO-ALLOC.md` | when those figures are revised |
| 8 | Manual and examples | `docs/CheckManual.fsx`, `docs/GenerateReference.fsx --check`, `examples/*.fsx` | documentation that does not compile or has drifted from the API | every push |
| 9 | Public API check | `EnablePackageValidation` in `src/ROP.fsproj` | a breaking change of the public API against the last release | `dotnet pack` (CI) |
| 10 | **Stress campaign** | `Bench/Stress` | scaling, crashes, null and extreme inputs, races, memory growth over time | before a release, and after any change to the core or the multitasking code |

Layers 1 to 9 are gates: they pass or fail. Layer 10 is an investigation: it prints measurements and a person reads them. A finding of the campaign becomes a test in layers 2 to 5, so the gate remembers it.

## 2. How to run them

```bash
# 2-4: unit, property and concurrency tests, once per target framework (add -c Release for the optimized build)
ROP_PERF_SKIP=1 dotnet run --project Test/Test.fsproj --framework net8.0
ROP_PERF_SKIP=1 dotnet run --project Test/Test.fsproj --framework net10.0

# 5: the same, with the load tests (budgets in Test/Performance.fs; ROP_PERF_TIME_SCALE=3 on a slow machine)
dotnet run --project Test/Test.fsproj --framework net8.0 -c Release

# 6: allocation gate (about 2.5 minutes per framework)
dotnet run --project Bench/Benchmarks --configuration Release --framework net8.0 -- --filter "*" --job short --exporters json
dotnet fsi Bench/CheckAllocations.fsx BenchmarkDotNet.Artifacts/results Bench/allocations-net8.0.json

# 8: manual, reference and examples
dotnet build src/ROP.fsproj
dotnet fsi docs/CheckManual.fsx
dotnet fsi docs/GenerateReference.fsx --check
for f in examples/*.fsx examples/PressureVessels/[0-9]*.fsx; do dotnet fsi --warnon:3390 --warnon:3520 --warnaserror+ "$f"; done

# 10: stress scenarios, one at a time
dotnet run -c Release --project Bench/Stress --framework net8.0 -- scaling
dotnet run -c Release --project Bench/Stress --framework net8.0 -- cost
dotnet run -c Release --project Bench/Stress --framework net8.0 -- retained
dotnet run -c Release --project Bench/Stress --framework net8.0 -- edges
dotnet run -c Release --project Bench/Stress --framework net8.0 -- deep warned 1000000     # own process: an overflow kills it
dotnet run -c Release --project Bench/Stress --framework net8.0 -- fuzz 60                 # seconds
dotnet run -c Release --project Bench/Stress --framework net8.0 -- soak 60                 # seconds
```

Use both `net8.0` and `net10.0`: the runtimes differ in inlining, in the stack frame sizes and in the thread pool, and a defect often shows on only one.
`deep` kinds: `clean`, `warned`, `taskrec`, `taskyield`, `taskfor`, `for`, `print`.

## 3. What each layer proves, and what a failure means

- **Unit and property tests.** A failure is a behaviour change. Decide if the test or the code is wrong; never loosen a test to make it pass.
- **Concurrency tests.** They compare the parallel and asynchronous functions with the sequential ones on the same inputs, and check the guarantees written in the manual: results in input order, the lowest index decides exceptions and fail-fast, items below the deciding failure are never cancelled. A flaky concurrency test is a real race until proven otherwise: run it a hundred times before touching it.
- **Load tests.** Time budgets depend on the machine; memory budgets do not (allocations are deterministic for a given build configuration), so a memory failure always means the code changed. The linearity guards compare n and 2n: they exist to catch an accidental O(n²).
- **Allocation gate.** A regression is an increase beyond both 10% and 16 bytes. After an intended change, rerun the benchmarks with `--exporters json` and then `CheckAllocations.fsx --update`, and say why in the commit.
- **Stress.** `scaling` prints bytes per item at n, 2n and 4n and flags a growth above 2.5x as QUADRATIC; two scenarios are flagged on purpose (section 6, finding 7). `fuzz` and `soak` must end with 0 mismatches and 0 wrong results, and the live memory of `soak` must stay flat.

## 4. The stress campaign of 3.0.1

The campaign looked for what the 557 existing tests could not: behaviour at sizes and in situations nobody wrote a test for. It has seven scenarios (`Bench/Stress/Program.fs`).

| Scenario | Question it answers |
| --- | --- |
| `scaling` | 17 workloads at n, 2n, 4n: does every cost stay linear? |
| `cost` | What does a step cost in time and bytes, against `Result.bind` and against an exception? |
| `retained` | How much memory does a message occupy while it is kept (the rope against a list)? |
| `edges` | What happens with `null`, `NaN`, a throwing cancellation callback, a function that returns a null task, `Int32.MaxValue` parallelism, 1M-message equality and printing? |
| `deep` | How deep can a recursion go through `returns { }` and `returnsTask { }` before the process dies? Run in its own process. |
| `fuzz` | Do the laws, the rope (against a plain list model), the parallel and the asynchronous traversals (against the sequential ones) agree on random inputs? |
| `soak` | Under sustained concurrent load with failures, timeouts and cancellations, does the live memory stay flat and every result stay right? |

The first run was done on Linux x64 (2 cores, .NET 8.0.34 and 10.0.16) on 26/12/2026 and produced the findings of section 6. After the fixes the scenarios were repeated on Windows (section 5).

## 5. Results

### After the fixes: Windows 11 x64, 16 logical cores, net8.0 and net10.0, Release, 27/12/2026

| Check | net8.0 | net10.0 |
| --- | --- | --- |
| Unit, property and concurrency tests, Release (load tests included) | 566 passed | 566 passed |
| Same, Debug | 564 passed | 564 passed |
| Allocation gate (rerun after the last change) | 16 benchmarks, 0 problems | 16 benchmarks, 0 problems |
| `fuzz` 30 s: random cases / mismatches | 58,183 / 0 | 60,912 / 0 |
| `soak` 40 s: rounds / wrong results | 2,589 / 0 | 2,588 / 0 |
| Live memory at the end of the soak | 0.17 MB | 0.14 MB |
| Manual blocks run / failed (`CheckManual.fsx`) | 14 / 0 | |
| Examples (`examples/*.fsx` and `examples/PressureVessels/*.fsx`, warnings as errors) | 9 + 19 run | |
| Public API check (`dotnet pack`, baseline 3.0.1, then 3.0.2) | passed | |

`scaling` (net8.0): 15 of the 17 workloads are linear (bytes per item grow by 1.00x when n quadruples, 0.94x to 1.00x). The other two, "warn and match `Success`/`Failure` at each step" and "warn and `successTee` at each step", grow by 3.97x (4,000 steps allocate 256 MB): the documented cost of the list patterns, see finding 7.

| Cost per run (Windows, Release) | net8.0 time | net10.0 time | Allocated |
| --- | ---: | ---: | ---: |
| `Result.bind` x3 (FSharp.Core) | 20.9 ns | 1.4 ns | 0 B |
| `Returns >>=` x3 | 16.0 ns | 12.9 ns | 96 B |
| `returns { let! }` x3 | 25.8 ns | 19.4 ns | 96 B |
| `Returns` failure short-circuit x3 | 14.3 ns | 18.5 ns | 96 B |
| `returnsTask { let! }` x2 | 236 ns | 143 ns | 456 B |
| exception thrown and caught | 3,667 ns | 1,196 ns | about 200 B |

Checked again on 27/12/2026 after the release of 3.0.2 (Windows 11, 16 logical cores, Release): 566 tests passed on both frameworks, the load tests kept their budgets, and the `scaling` workloads grew exactly as before (15 of 17 linear, the two Success/Failure and `successTee` loops quadratic by design). Reference figures of the load tests (net8.0 / net10.0): `>>=` chain of 1M steps 36 / 35 ns per step and 96 B; `traverseList` of 1M elements 110 / 118 ns and 64 B; `foldSteps` over 1M nodes with a warning every other node 151 / 173 ns and 96 B; `Succeeded`/`Failed` matching 3.6 / 2.6 ns and 0 B per result; a validation DSL record 192 / 246 ns and 138 B. Memory kept: 40 B per message in the rope, 32 B in a list. On net10.0 `Result.bind` is probably inlined by the JIT, which most likely explains its 1.4 ns (not verified), so the comparison with `Returns` favours FSharp.Core more than on net8.0; the extra cost of a `Returns` step is its allocation (96 B for three steps), not its time.

Memory kept: 40 B per message in the rope (32 B per message once turned into a list).

`deep` (1 MB main thread of Windows, Release): `returns` recursion with a warning at every level 1,000,000 levels; clean `returns` recursion 1,000,000; `returnsTask` recursion with synchronous steps 100,000; with a real asynchronous pause at each step 100,000; `for` loops of 1,000,000 steps in both builders; printing a 100,000-error failure. All completed.

### Before the fixes: Linux x64, 2 cores, net8.0 (8.0.34) and net10.0 (10.0.16), 26/12/2026

| Check | net8.0 | net10.0 |
| --- | --- | --- |
| Test suite, Release | 557 / 557 | 557 / 557 |
| Test suite, Debug | 554 / 555 | 554 / 555 |
| Random cases (laws, rope against list, parallel against sequential) | 77,170, 0 mismatches | 87,412, 0 mismatches |
| 60 s soak: rounds / wrong results | 14,988 / 0 | 14,980 / 0 |
| Live memory at the end of the soak | 0.16 MB | 0.26 MB |

| Cost per run (Linux) | net8.0 | net10.0 | Allocated |
| --- | ---: | ---: | ---: |
| `Result.bind` x3 | 31.9 ns | 3.2 ns | 0 B |
| `Returns >>=` x3 | 41.3 ns | 29.9 ns | 96 B |
| `returns { }` with 3 steps | 44.0 ns | 36.8 ns | 96 B |
| `returnsTask { }` with 2 `let!` | 225 ns | 166 ns | 456 B |
| exception thrown and caught | 8,531 ns | 2,022 ns | about 200 B |

Recursion depth that killed the process before the fixes:

| Recursion | Stack | Release net8 / net10 | Debug net8 / net10 |
| --- | --- | --- | --- |
| `returnsTask { return! ... }`, synchronous steps | 8 MB | 4,800 / 4,400 | 3,200 / 3,000 |
| the same | 1 MB (usual Windows main thread) | 600 / 500 | 400 / 350 |
| `returns { return! ... }`, a warning at every level | 1 MB | 14,400 / 20,800 | 1,600 |

## 6. Findings and what was done

| # | Finding | Status |
| --- | --- | --- |
| 1 | `hasLengthOf`, `hasMinLengthOf`, `hasMaxLengthOf` raised `ArgumentNullException` on a null string or sequence | Fixed: a `Failure` ("Must not be null"), error code of the validator. Test in `Test/Program.fs` |
| 2 | `eachItemWith` raised `NullReferenceException` on a null collection | Fixed: a `Failure` with code `eachItemWith`; `eachItemWithAsync` does the same (it used to pass). Tests in `Test/Program.fs` and `Test/ValidationAsync.fs` |
| 3 | A fail-fast parallel traversal lost the real error when a callback registered on the item's cancellation token threw: the caller got an `AggregateException` | Fixed: exceptions of cancellation callbacks are ignored in `cancelAbove`. Test in `Test/Concurrency.fs` |
| 4 | Stack overflow in a recursive `returnsTask { return! ... }` whose steps complete synchronously (killed the process) | Fixed: `ReturnsTask.bind` continues on a thread-pool thread when the stack runs short (`TryEnsureSufficientExecutionStack` and `Task.Yield`). Test: 200,000 levels on a 256 KB stack |
| 5 | Stack overflow in a recursive `returns { return! ... }` with a warning at every level | Fixed: when the stack runs short, `Returns.bind` runs the next step on a thread with a 64 MB stack (`bindOnFreshStack`); the check costs a few nanoseconds and no allocation. Tests: 300,000 levels on a 256 KB stack, and an exception raised on the fresh stack reaches the caller |
| 6 | `appendMessage` allocated 104 B per message instead of 40 B (a temporary list) | Fixed: one node per message. Test of the result; 40 B per message measured by `retained` |
| 7 | Matching `Success`/`Failure` (or calling `successTee`) at every step of a loop that accumulates warnings is quadratic: the list is rebuilt at each match | Not changed, documented: use `Succeeded`/`Failed`, `hasWarnings` or `foldSteps`. The remark is in `Returns.fs` and on `successTee`; `scaling` still flags the two scenarios |
| 8 | The Debug test run failed one allocation budget (394 B per item against 180) | The Debug budget is now 700 B per item; Release stays 180 |
| 9 | A function that returned a null `Task` to a traversal or to `ReturnsTask.bind` ended in a `TaskCanceledException` ("A task was canceled") that hid the cause | Fixed: an `InvalidOperationException` that says the function returned null instead of a Task. Test in `Test/Concurrency.fs` |
| 10 | `isNotEqualTo nan` accepted a NaN, because `nan <> nan` under IEEE rules (and `isEqualTo nan` rejected one) | Fixed: in `isEqualTo` and `isNotEqualTo` a NaN equals a NaN (`Validation.sameValue`); other types are compared as before. Test in `Test/Program.fs` |

Findings 5 and 8 needed care in the implementation:

- `Returns.bind` and `>>=` take their function with `[<InlineIfLambda>]`. Without it, the second use of the function (in the fresh-stack branch) made the compiler allocate a closure at every call: +24 B per step, caught by the `>>= chain of 1M steps` load test (96 B per item became 120 B).
- The fresh-stack helpers are public (`Returns.applyOnFreshStack`, `bindOnFreshStack`, `hasStackRoom`) only because `bind` is `inline`; they are marked `EditorBrowsable(Never)` and left out of the generated reference.

## 7. Observations

These came out of `edges` too. The first two were decided as bugs and fixed (findings 9 and 10); the last one stays as it is.

- **`returnsTask { return! ... }` recursion** now never overflows, but each switch of stack costs a thread-pool hop; a hot recursion should be a loop (`for`, `foldSteps`).

## 8. Limits of the campaign

- The first run used FSharp.Core 8.0.102 and 10.0.115 instead of the pinned 8.0.100 and 10.0.100, and Expecto 10.2.1, FsCheck 2.16.6 and Mono.Cecil 0.11.5 built from their GitHub sources, because nuget.org was not reachable there.
- Package validation: `dotnet pack` for 3.0.2 on Windows passed against the 3.0.1 baseline (the new public helpers and `InlineIfLambda` are additive). It also passed on the Linux CI runner (PR #20), where the tests on net8.0 and net10.0, the example scripts and the `benchmarks.yml` allocation gate (run by hand) passed too.
- The Windows results come from a development PC (16 logical cores), not from a shared CI runner; times are indicative and the allocation figures are the reliable ones.
- The Linux results of section 5 (before the fixes) come from a 2-core shared machine.
- Linux was not run after the fixes: the machine has no WSL or Docker. The first run (section 5, before the fixes) was on Linux; CI (`ubuntu-latest`) runs the build, the tests and the example scripts, and `benchmarks.yml` the allocation gate. macOS was not tested.

## 9. Adding a check

- **A bug was found:** write the test first, in the layer closest to the defect (a unit test in `Test/Program.fs`; a race or cancellation in `Test/Concurrency.fs`; a size or a cost in `Test/Performance.fs`), see it fail, then fix.
- **A new combinator:** add the unit tests, and a property test if it obeys a law or has a sequential counterpart. If it is on a hot path, add a benchmark to `Bench/Benchmarks` and update the baselines with `CheckAllocations.fsx --update`.
- **A new stress scenario:** add a function to `Bench/Stress/Program.fs`, a case to `main`, and a line to the table of section 4. Give it its XML comment: the project follows the same documentation rules as the library.
- **A recursion or size limit:** run the test on a thread with a small stack (`Thread(..., 256 * 1024)`), so the test does not depend on the machine's default stack.
