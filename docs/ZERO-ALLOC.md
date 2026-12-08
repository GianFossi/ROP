# Zero-allocation paths and `Returns`

**Decision (v1.1.0, still valid in v1.3.0):** there is no `[<Struct>]` variant of `Returns`. Code that must not allocate per evaluation does not use ROP. It uses plain struct values and a bit-flag diagnostics set, and converts to `Returns` **once**, at a documented boundary. This note explains why, and where that boundary sits.

## What `Returns` actually costs

Measured with [`Bench/AllocProbe`](../Bench/AllocProbe/Program.fs): bytes allocated per call and time per call, averaged over 5M calls (100k for the 100-element collections) after warm-up. To reproduce, run `dotnet run -c Release --project Bench/AllocProbe --framework net8.0` (or `net10.0`). Pass a scenario-name fragment as an argument to run a single scenario.

The v1.1.0 byte figures below were **measured again on v1.3.0** (December 2026, .NET SDK 10.0.201, net8.0 and net10.0) and are unchanged. The time table has not been replaced: single-run timings vary too much between machines and runs to compare.

For statistically sound timings use the BenchmarkDotNet suite, [`Bench/Benchmarks`](../Bench/Benchmarks/Program.fs).

### Memory, bytes per call

| Scenario | v1.0.2 net8.0 | v1.0.2 net10.0 | v1.1.0–1.3.0 net8.0 | v1.1.0–1.3.0 net10.0 |
| --- | ---: | ---: | ---: | ---: |
| Plain `float` arithmetic (baseline) | 0 | 0 | 0 | 0 |
| `Returns.ok x` | 32 | 32 | 32 | 32 |
| `ok x >>= s >>= s >>= s`, no warnings | 560 | 408 | **128** | **128** |
| `returns { let! … ×3 }`, no warnings | 448 | 349 | **128** | **128** |
| `returns { let! … and! … and! … }`, no warnings | 288 | 288 | **128** | **128** |
| 3 steps, each adding one warning | 816 | 662 | **448** | **448** |
| `Returns.map` | 96 | 96 | **64** | **64** |
| `Returns.map2` | 184 | 184 | **96** | **96** |
| `f <!> a <*> b <*> c` | 280 | 280 | **248** | **248** |
| `&&&` ×5, no warnings | 288 | 288 | **160** | **160** |
| `validateAll` ×5, no warnings | 440 | 440 | **192** | **192** |
| `warnIf` (false) with an interpolated message | 336 | 336 | 336 | 336 |
| `warnIfLazy` (false), same message | n/a | n/a | **32** | **32** |
| `mapWarnings` on a Success with no warnings | 64 | 64 | **32** | **32** |
| `traverseList`, 100 elements | 12,912 | 12,912 | **7,280** | **7,280** |
| `sequenceList`, 100 elements | 9,688 | 9,688 | **4,056** | **4,056** |
| `traverseArray`, 100 elements | n/a | n/a | 4,080 | 4,080 |
| `fold`, 100 elements | 5,760 | 5,760 | **104** | **104** |
| `Validation` DSL, 4 properties / 7 checks, valid record | 1,096 | 1,096 | **56** | **56** |
| *Prototype* struct variant, 3 binds, no warnings | 0 | 0 | 0 | 0 |
| *Prototype* struct variant, one warning | 64 | 64 | 64 | 64 |

### Time, ns per call (net8.0; net10.0 is within noise of these)

| Scenario | Before the rewrite | v1.1.0 |
| --- | ---: | ---: |
| `returns { let! … ×3 }` | 64 | **15** |
| `returns { let! … and! … and! … }` | 79 | **26** |
| `Returns.map` / `map2` | 14 / 32 | **10 / 16** |
| `&&&` ×5 | 90 | **78** |
| `validateAll` ×5 | 217 | **81** |
| `warnIfLazy` (false) | 14 | **7** |
| `mapWarnings` / `failOnWarnings`, clean Success | 28 / 18 | **12 / 10** |
| `traverseList`, 100 elements | 3,751 | **1,908** |
| `sequenceList`, 100 elements | 2,797 | **1,043** |
| `fold`, 100 elements | 2,044 | **692** |
| `Validation` DSL, valid record | 671 | **112** |

### What changed in v1.1.0

Every rewrite below keeps the semantics exactly: same values, same warnings and errors, in the same order, including edge cases such as `Failure []`. The test suite checks this by comparing each rewritten combinator against a verbatim copy of its previous implementation, on every combination of clean Success, Success with warnings, Failure, and `Failure []`.

- **`bind` / `>>=` / `jointMessages`**: no longer allocate closures (via `either`) on every call, and no longer re-wrap a result when there are no warnings to merge. A clean pipeline costs exactly one `Success` (32 B) per step, the minimum for a reference-type union, on both runtimes. On net10.0, the fractional v1.0.2 figures came from the JIT removing some of those closures, but only sometimes.
- **`returns { }`**: the hot builder members are `inline` with `[<InlineIfLambda>]`, so the continuation of each `let!` is not allocated as a closure. `Bind2Return` and `Bind3Return` handle `let! … and! … return` directly, without the nested tuples of `MergeSources`.
- **`map`, `map2`, `map3`, `map4`**: matched directly instead of lifting the function with `ok` and chaining `apply`.
- **`&&&`**: returns the first branch's result as-is when it would otherwise be re-wrapped unchanged.
- **`validateAll`, `traverseList`, `sequenceList`, `traverseListFailFast`, `fold`**: a single pass over mutable locals. There is no accumulator object per element, and values are consed into the result list exactly once.
- **`warnIfLazy`, `warnIfWith`**: `inline`, so call-site lambdas allocate nothing.
- **`failOnWarnings`**: `List.isEmpty` instead of generic structural equality against `[]`. `mapWarnings`, `dedupeWarnings` and `summariseWarnings` return early when there is nothing to do.
- **`Validation`**:
  - A record is validated in one pass with no intermediate lists, and is boxed once.
  - `isEqualTo`, `isNotEqualTo`, `isGreaterThan(OrEqualTo)` and `isLessThan(OrEqualTo)` are `inline`, so comparisons are specialized to the property type instead of boxing both operands.
  - `hasLengthOf`, `hasMinLengthOf`, `hasMaxLengthOf`, `isNotEmpty` and `isEmpty` read `string.Length` instead of enumerating the string character by character.

**Quadratic patterns to avoid.** Warnings are immutable lists, so appending to the end of one copies it.
- **`warnIf` on the same accumulating value.** Each call costs O(warnings already present).
- **Long `&&&` chains where every validator warns.** They grow the same way: 1,000 / 2,000 / 4,000 validators allocate 16 / 64 / 257 MB.

`warnIf` itself cannot be made cheaper without changing the type: `Returns` holds an ordinary F# list, and there is nowhere to keep a hidden accumulator. What helps is restructuring the loop. Below, a marching calculation threads a state through the nodes, with a warning at every other node (net10.0 Release):

| Strategy | 20,000 steps | 1,000,000 steps | Warning order |
| --- | --- | --- | --- |
| `r <- r \|> Returns.map step \|> Returns.warnIf …` (the trap) | 427 ms · 1,606 MB | impractical (~4 TB) | chronological |
| `warnIf` inside the step of a `>>=` chain | 2.2 ms · 6.0 MB | 189 ms · 311 MB | newest first |
| `for` loop in `returns { }`, state in a ref cell | 6.1 ms · 7.1 MB | 258 ms · 303 MB | chronological |
| **`Returns.foldSteps`** | 4.0 ms · 5.7 MB | 179 ms · 295 MB | chronological |
| **`Returns.foldSteps` + `warnIfLazy`** | **1.5 ms · 4.0 MB** | **115 ms · 204 MB** | chronological |

`Returns.foldSteps step initial items` (added in 1.2.0) is a monadic fold. It threads the state through the items, adds each warning once, keeps chronological order, and stops at the first failing step. Without a state to thread, `traverseList`/`traverseArray` and `validateAll` are linear too; `validateAll` with 4,000 warning validators allocates 0.8 MB, where the equivalent `&&&` chain allocates 257 MB. The linearity guards in `Test/Performance.fs` check all of these.

**Stack safety.** `traverseList`, `traverseListFailFast`, `traverseArray`, `sequenceList`, `fold`, `partition`, `validateAll`, a 1M-step `>>=` chain, a 1M-iteration `for` loop in `returns { }`, and `eachItemWith` over 1M items all complete without deep recursion. The load tests cover several of these.

What remains is inherent. Each step's own `Success` costs 32 B. The partial-application closures of `f <!> a <*> b <*> c` are built into curried applicative style; use `map3` or `and!` when that matters. Warnings are lists. None of this can be removed without a different type, and the next section explains why that isn't worth it.

## Keeping the figures honest

The [benchmark workflow](../.github/workflows/benchmarks.yml) runs weekly and on demand. [`Bench/CheckAllocations.fsx`](../Bench/CheckAllocations.fsx) compares the bytes allocated by each benchmark with the committed baseline (`Bench/allocations-net8.0.json`, `allocations-net10.0.json`) and fails the run on an increase beyond both 10% and 16 B. Only allocations are checked, because they are practically deterministic. After an intended change:

```bash
dotnet run -c Release --project Bench/Benchmarks --framework net8.0 -- --filter "*" --exporters json
dotnet fsi Bench/CheckAllocations.fsx BenchmarkDotNet.Artifacts/results Bench/allocations-net8.0.json --update
```

### Tried and rejected: collecting traversal warnings differently

Two ways of reducing the allocations of `traverseList` when items carry warnings were measured on 10,000 items (net8.0, BenchmarkDotNet short job, so timings are rough):

| Version | With warnings | With 10% failures |
| --- | --- | --- |
| Current code | 1,602 KB, 771 µs | 437 KB |
| One array slot per item | 1,367 KB, 638 µs | 484 KB (worse) |
| Growable buffer (`ResizeArray`) | 1,545 KB, 1,787 µs (much slower) | 422 KB |

Neither improved one case without hurting another, so the code was left as it is. `bind` and `&&&` already return their input unchanged when there is nothing to append. A real gain needs a different message collection, planned for 2.0.

## Asynchronous and parallel code (v1.3.0)

`ReturnsParallel`, `ReturnsTask` and `returnsTask { }` belong to the **edge** layer described below, never to a kernel: besides the `Returns` of each item they allocate tasks, delegates and, for the bounded-parallel traversals, a semaphore and (for the cancellable engine) one linked `CancellationTokenSource` per item. Their allocations are not measured by the probe. To parallelise numerical work, split it into chunks, run the allocation-free kernel inside each chunk, and build one `Returns` per chunk.

## Is a struct variant viable?

Technically yes. A struct union such as

```fsharp
[<Struct>]
type ValueReturns<'T,'M> =
    | VSuccess of value: 'T * warnings: 'M list
    | VFailure of errors: 'M list
```

allocates nothing on the clean path, because `[]` is a shared singleton (see the prototype in the probe). It still doesn't pay for itself:

1. **The warning channel still allocates.** Every warning costs a list cell, and usually the message object as well (64 B in the probe). "Zero allocation" survives only while nothing goes wrong. Removing that cost requires a different warning representation, and each option has a problem:
   - *No warnings*: this is just `ValueResult`/`Result`, so there is nothing ROP-specific left to add.
   - *A single warning*: the second warning is silently lost, the kind of trap this library exists to prevent.
   - *A bit-flag set* (`'M : enum`): this works, but it is exactly the struct-state + flags design the consuming kernels already have. A library type would only give it a new name.
2. **The whole API would be duplicated.** `bind`, `map`, `apply`, `and!`, the CE builder, the traversals, `Validation`, and the operators would all need a second copy. The operators are let-bound functions in `Returns.Operators`, so they can't serve both types without SRTP dispatch, and that would hurt type inference for every existing caller.
3. **Struct unions store every case's fields side by side.** Each value carries the tag, `'T`, and two list references. For a large `'T`, the copies made at each step can cost more than the allocation they avoid.
4. **You still need a boundary.** A consumer of the struct form still converts to `Returns` somewhere to report to the outside world. So the boundary below is needed either way, and the struct form only moves it.

## The boundary

| Layer | Examples | Uses |
| --- | --- | --- |
| **Kernel**: runs per node, per iteration, per integration point | correlation evaluation, a marching step, a residual assembly | plain values, `[<Struct>]` state, a `[<Flags>]` diagnostics enum. **No `Returns`.** |
| **Edge**: runs once per solve or request | "solve this heat exchanger", "load these 48 records" | converts the kernel's flags to `Returns` once, then everything upstream is ordinary ROP |

Inside the kernel, flags combine with `|||` and cost nothing. That also removes the duplicate warnings for free, because 100 nodes that are out of range set the same bit once:

```fsharp
[<Flags>]
type Diag =
    | None         = 0
    | ReBelowRange = 1
    | PrAboveRange = 2
    | Diverged     = 4

[<Struct>]
type NodeResult = { Nu: float; Diag: Diag }

// Kernel: no Returns, no allocation.
let inline nusselt (re: float) (pr: float) : NodeResult =
    let diag = (if re < 3000.0 then Diag.ReBelowRange else Diag.None)
           ||| (if pr > 2000.0 then Diag.PrAboveRange else Diag.None)
    { Nu = 0.023 * re ** 0.8 * pr ** 0.4; Diag = diag }

// Edge: converts once per solve. Only here are messages (and strings) built.
let decode (d: Diag) : Msg list =
    [ if d.HasFlag Diag.ReBelowRange then CorrelationExtrapolated ("Gnielinski", "Re below 3000")
      if d.HasFlag Diag.PrAboveRange then CorrelationExtrapolated ("Gnielinski", "Pr above 2000") ]

let solve (nodes: Node[]) : Returns<Profile, Msg> =
    let mutable diag = Diag.None
    let nu = Array.zeroCreate nodes.Length
    for i in 0 .. nodes.Length - 1 do
        let r = nusselt nodes.[i].Re nodes.[i].Pr
        nu.[i] <- r.Nu
        diag <- diag ||| r.Diag
    if diag.HasFlag Diag.Diverged then Returns.fail Diverged
    else Returns.warnmany (decode diag) (Profile nu)
```

If per-node detail matters (for example, which nodes were out of range), keep the flags per node in a scratch `Diag[]` and decode that at the edge instead.

### Combinators on each side

- **Kernel:** none from this library. That is deliberate: a `Returns` inside the kernel is the signal that the boundary is in the wrong place.
- **Edge conversion:** `Returns.ok`, `Returns.warnmany`, `Returns.fail`/`failmany`. For kernels that already return `Result`, use `Returns.ofPlainResult`.
- **Warm paths** (run per solve, not per node) can use `Returns` freely. Three things keep them cheap:
  - `warnIfLazy`, so messages are formatted only when a warning is actually raised.
  - `traverseArray`/`traverseArrayFailFast`, which avoid the intermediate lists that `traverseList` builds.
  - `dedupeWarnings`/`summariseWarnings`, applied once before reporting.

## When to revisit

Revisit this if a profile of a real consumer shows `Returns` allocation dominating a path where a flags enum can't express the diagnostics, for example when every warning needs a distinct runtime payload. If that happens, measure again with `Bench/AllocProbe` first. The fair comparison is the struct form against the v1.1.0 figures above, not against v1.0.2.
