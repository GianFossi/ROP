// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  BenchmarkDotNet suite for time and allocations.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Standard file header and code comments.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// BenchmarkDotNet suite: time and allocation per operation, tracked over time by .github/workflows/benchmarks.yml.
// Not part of ROP.sln. Run with:
//   dotnet run -c Release --project Bench/Benchmarks --framework net8.0 -- --filter "*"
// A quick smoke run:  ... -- --filter "*" --job short
// (Bench/AllocProbe stays as the lightweight probe behind docs/ZERO-ALLOC.md.)

open BenchmarkDotNet.Attributes
open BenchmarkDotNet.Running
open ROP
open ROP.Returns.Operators

/// <summary>Clean step.</summary>
/// <param name="x">Input.</param>
/// <returns>x + 1.</returns>
let private step (x: int) : Returns<int,string> = Returns.ok (x + 1)
/// <summary>Step adding one warning.</summary>
/// <param name="x">Input.</param>
/// <returns>x + 1 with a warning.</returns>
let private stepWarn (x: int) : Returns<int,string> = Returns.warn "w" (x + 1)
/// <summary>Fails on multiples of 10.</summary>
/// <param name="x">Input.</param>
/// <returns>The value or a Failure.</returns>
let private stepFail (x: int) : Returns<int,string> = if x % 10 = 0 then Returns.fail "bad" else Returns.ok x
/// <summary>Upper-limit check.</summary>
/// <param name="limit">Exclusive limit.</param>
/// <param name="x">Value.</param>
/// <returns>The value or a Failure.</returns>
let private check (limit: int) (x: int) : Returns<int,string> = if x < limit then Returns.ok x else Returns.fail "too big"

/// <summary>Cost of composing results: bind, computation expression and applicative forms.</summary>
[<MemoryDiagnoser>]
type Pipeline() =
    /// <summary>Five binds without warnings.</summary>
    [<Benchmark(Baseline = true, Description = "bind x5 (clean)")>]
    member _.bind_x5_clean () =
        Returns.ok 1 >>= step >>= step >>= step >>= step >>= step

    /// <summary>Five binds, each adding a warning.</summary>
    [<Benchmark(Description = "bind x5 (warnings)")>]
    member _.bind_x5_warnings () =
        Returns.ok 1 >>= stepWarn >>= stepWarn >>= stepWarn >>= stepWarn >>= stepWarn

    /// <summary>Five steps in the returns { } builder.</summary>
    [<Benchmark(Description = "returns CE x5")>]
    member _.returns_CE_x5 () =
        returns {
            let! a = step 1
            let! b = step a
            let! c = step b
            let! d = step c
            return! step d
        }

    /// <summary>Five checks composed with &amp;&amp;&amp;.</summary>
    [<Benchmark(Description = "five parallel checks (&&&)")>]
    member _.five_parallel_checks () =
        (check 10 &&& check 20 &&& check 30 &&& check 40 &&& check 50) 5

/// <summary>Cost of traversing collections with a switch function.</summary>
[<MemoryDiagnoser>]
type Traversals() =
    // Inputs of the traversals, filled by the setup method before each benchmark.
    let mutable items : int list = []
    let mutable arr : int array = [||]

    /// <summary>Number of items in the collection.</summary>
    [<Params(100, 10_000)>]
    member val Size = 0 with get, set

    /// <summary>Builds the inputs for the current size.</summary>
    [<GlobalSetup>]
    member this.Setup () =
        items <- List.init this.Size id
        arr <- Array.init this.Size id

    /// <summary>List traversal (baseline).</summary>
    [<Benchmark(Baseline = true)>]
    member _.traverseList () = Returns.traverseList step items

    /// <summary>Fail-fast list traversal.</summary>
    [<Benchmark>]
    member _.traverseListFailFast () = Returns.traverseListFailFast step items

    /// <summary>Array traversal.</summary>
    [<Benchmark>]
    member _.traverseArray () = Returns.traverseArray step arr

    /// <summary>List traversal with 10% failures.</summary>
    [<Benchmark(Description = "traverseList (10% failures)")>]
    member _.traverseList_10_failures () = Returns.traverseList stepFail items

    /// <summary>List traversal with a warning per item.</summary>
    [<Benchmark(Description = "traverseList (warnings)")>]
    member _.traverseList_warnings () = Returns.traverseList stepWarn items

/// <summary>Cost of collecting and post-processing warnings.</summary>
[<MemoryDiagnoser>]
type Warnings() =
    // One thousand input values shared by every benchmark of the class.
    let items = List.init 1_000 id

    /// <summary>Monadic fold with occasional warnings.</summary>
    [<Benchmark(Baseline = true)>]
    member _.foldSteps () =
        items |> Returns.foldSteps (fun acc x -> if x % 100 = 0 then Returns.warn "w" (acc + x) else Returns.ok (acc + x)) 0

    /// <summary>Traversal followed by warning de-duplication.</summary>
    [<Benchmark>]
    member _.dedupeWarnings () =
        Returns.traverseList stepWarn items |> Returns.dedupeWarnings

/// <summary>Entry point: forwards the arguments to BenchmarkDotNet.</summary>
[<EntryPoint>]
let main argv =
    BenchmarkSwitcher.FromAssemblies([| typeof<Pipeline>.Assembly |]).Run(argv) |> ignore
    0
