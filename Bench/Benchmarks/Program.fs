// BenchmarkDotNet suite: time and allocation per operation, tracked over time by .github/workflows/benchmarks.yml.
// Not part of ROP.sln. Run with:
//   dotnet run -c Release --project Bench/Benchmarks --framework net8.0 -- --filter "*"
// A quick smoke run:  ... -- --filter "*" --job short
// (Bench/AllocProbe stays as the lightweight probe behind docs/ZERO-ALLOC.md.)

open BenchmarkDotNet.Attributes
open BenchmarkDotNet.Running
open ROP
open ROP.Returns.Operators

let private step (x: int) : Returns<int,string> = Returns.ok (x + 1)
let private stepWarn (x: int) : Returns<int,string> = Returns.warn "w" (x + 1)
let private stepFail (x: int) : Returns<int,string> = if x % 10 = 0 then Returns.fail "bad" else Returns.ok x
let private check (limit: int) (x: int) : Returns<int,string> = if x < limit then Returns.ok x else Returns.fail "too big"

[<MemoryDiagnoser>]
type Pipeline() =
    [<Benchmark(Baseline = true, Description = "bind x5 (clean)")>]
    member _.bind_x5_clean () =
        Returns.ok 1 >>= step >>= step >>= step >>= step >>= step

    [<Benchmark(Description = "bind x5 (warnings)")>]
    member _.bind_x5_warnings () =
        Returns.ok 1 >>= stepWarn >>= stepWarn >>= stepWarn >>= stepWarn >>= stepWarn

    [<Benchmark(Description = "returns CE x5")>]
    member _.returns_CE_x5 () =
        returns {
            let! a = step 1
            let! b = step a
            let! c = step b
            let! d = step c
            return! step d
        }

    [<Benchmark(Description = "five parallel checks (&&&)")>]
    member _.five_parallel_checks () =
        (check 10 &&& check 20 &&& check 30 &&& check 40 &&& check 50) 5

[<MemoryDiagnoser>]
type Traversals() =
    let mutable items : int list = []
    let mutable arr : int array = [||]

    [<Params(100, 10_000)>]
    member val Size = 0 with get, set

    [<GlobalSetup>]
    member this.Setup () =
        items <- List.init this.Size id
        arr <- Array.init this.Size id

    [<Benchmark(Baseline = true)>]
    member _.traverseList () = Returns.traverseList step items

    [<Benchmark>]
    member _.traverseListFailFast () = Returns.traverseListFailFast step items

    [<Benchmark>]
    member _.traverseArray () = Returns.traverseArray step arr

    [<Benchmark(Description = "traverseList (10% failures)")>]
    member _.traverseList_10_failures () = Returns.traverseList stepFail items

    [<Benchmark(Description = "traverseList (warnings)")>]
    member _.traverseList_warnings () = Returns.traverseList stepWarn items

[<MemoryDiagnoser>]
type Warnings() =
    let items = List.init 1_000 id

    [<Benchmark(Baseline = true)>]
    member _.foldSteps () =
        items |> Returns.foldSteps (fun acc x -> if x % 100 = 0 then Returns.warn "w" (acc + x) else Returns.ok (acc + x)) 0

    [<Benchmark>]
    member _.dedupeWarnings () =
        Returns.traverseList stepWarn items |> Returns.dedupeWarnings

[<EntryPoint>]
let main argv =
    BenchmarkSwitcher.FromAssemblies([| typeof<Pipeline>.Assembly |]).Run(argv) |> ignore
    0
