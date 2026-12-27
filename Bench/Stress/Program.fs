// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Stress scenarios for ROP (scaling, cost, retained memory, edge cases, deep recursion, fuzz, soak).
//           The campaign they belong to is described in docs/TESTING.md.
//
// REVISIONS:
//
// 27/12/2026: Start (written during the 3.0.1 stress campaign, added to the repository).
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// Stress tests for ROP. Usage: <c>dotnet run -c Release --project Bench/Stress --framework net8.0 -- &lt;scenario&gt; [n]</c>, with the scenario
/// one of <c>scaling</c>, <c>cost</c>, <c>retained</c>, <c>edges</c>, <c>deep &lt;kind&gt; &lt;n&gt;</c>, <c>fuzz [seconds]</c>, <c>soak [seconds]</c>.
/// Each scenario prints its measurements; nothing here is a pass/fail gate (the gates are in Test/ and Bench/CheckAllocations.fsx).
/// </summary>
module Stress
open System
open System.Diagnostics
open System.Threading
open System.Threading.Tasks
open ROP
open ROP.Returns.Operators
open ROP.Validation

/// <summary>The result type used by every scenario (int value, text messages).</summary>
type R = Returns<int,string>

/// <summary>Best time of 3 runs and bytes allocated by all threads.</summary>
/// <param name="f">The workload.</param>
/// <returns>The best time in milliseconds and the bytes allocated by the last run.</returns>
let measure (f: unit -> 'a) =
    let mutable best, bytes = Double.MaxValue, 0L
    for _ in 1 .. 3 do
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect()
        let b0 = GC.GetTotalAllocatedBytes true
        let sw = Stopwatch.StartNew()
        f () |> ignore
        sw.Stop()
        bytes <- GC.GetTotalAllocatedBytes true - b0
        best <- min best sw.Elapsed.TotalMilliseconds
    best, bytes

/// <summary>Runs at n, 2n, 4n: per-item cost constant = linear; doubling = quadratic.</summary>
/// <param name="name">Label of the line printed.</param>
/// <param name="n">The base size.</param>
/// <param name="f">The workload, given a size.</param>
let scale name n (f: int -> 'a) =
    f (n / 4) |> ignore
    let r = [ for k in [ n; 2 * n; 4 * n ] -> k, measure (fun () -> f k) ]
    let per = r |> List.map (fun (k, (_, b)) -> float b / float k)
    let growth = per.[2] / max 1.0 per.[0]
    let tg = let t i = (let k, (t, _) = r.[i] in t / float k) in t 2 / t 0
    printfn "%-58s %s | B/item x%.2f time x%.2f %s" name
        (r |> List.map (fun (k, (t, b)) -> sprintf "n=%d %.1fms %.1fMB" k t (float b / 1e6)) |> String.concat " ; ")
        growth tg (if growth > 2.5 then "<== QUADRATIC" else "")

/// <summary>A right-nested chain of <paramref name="n"/> steps that each warn, the last one failing.</summary>
/// <param name="n">Depth of the chain.</param>
/// <returns>The Failure carrying every warning.</returns>
let warnFail n = // right-nested: every step warns, the last fails
    let rec go i : R = if i = 0 then Returns.fail "end" else Returns.warn "w" i |> Returns.bind (fun _ -> go (i - 1))
    go n
/// <summary>Like <c>warnFail</c>, but the last step succeeds.</summary>
/// <param name="n">Depth of the chain.</param>
/// <returns>The Success carrying every warning.</returns>
let warnOk n =
    let rec go i : R = if i = 0 then Returns.ok 0 else Returns.warn "w" i |> Returns.bind (fun _ -> go (i - 1))
    go n
/// <summary>Runs <paramref name="f"/> on a thread with a 1 GB stack, so the recursion scenarios measure memory and not the stack limit.</summary>
/// <param name="f">The scenario body.</param>
let onBigStack f = let t = Thread((fun () -> f ()), 1 <<< 30) in t.Start(); t.Join()

/// <summary>Scaling: every scenario at n, 2n and 4n; the bytes per item must stay constant (linear). A growth above 2.5x is flagged QUADRATIC.</summary>
let scaling () =
    onBigStack (fun () ->
        scale "warnIf in loop" 20000 (fun n -> let mutable r : R = Returns.ok 0 in (for _ in 1 .. n do r <- Returns.warnIf (fun _ -> true) "w" r); r)
        scale "loop: warn + match Success/Failure each step" 1000 (fun n ->
            let mutable r : R = Returns.ok 0
            for i in 1 .. n do
                r <- Returns.appendMessage "w" r
                match r with Success (_, _) -> () | Failure _ -> ()
            r)
        scale "loop: warn + hasWarnings each step" 1000 (fun n ->
            let mutable r : R = Returns.ok 0
            for i in 1 .. n do
                r <- Returns.appendMessage "w" r
                Returns.hasWarnings r |> ignore
            r)
        scale "loop: warn + successTee each step" 1000 (fun n ->
            let mutable r : R = Returns.ok 0
            for i in 1 .. n do r <- r |> Returns.appendMessage "w" |> Returns.successTee ignore
            r)
        scale "recursion, warning each level, success at end" 2000 warnOk
        scale "recursion, warning each level, FAILURE at end" 1000 warnFail
        scale "left >>= chain, warnings, then failure" 10000 (fun n ->
            let mutable r : R = Returns.ok 0
            for i in 1 .. n do r <- r >>= (fun x -> if i = n then Returns.fail "e" else Returns.warn "w" x)
            r)
        scale "&&& chain, all fail" 1000 (fun n ->
            let f = Seq.fold (fun acc _ -> acc &&& (fun (_: int) -> Returns.fail "e" : R)) (fun x -> Returns.ok x : R) (seq { 1 .. n })
            f 1)
        scale "map2 accumulation, all fail" 10000 (fun n -> Seq.fold (fun (a: R) _ -> Returns.map2 (+) a (Returns.fail "e")) (Returns.ok 0) (seq { 1 .. n }))
        scale "traverseArray all fail" 20000 (fun n -> Returns.traverseArray (fun i -> (Returns.fail "e" : R)) (Array.init n id))
        scale "partition mixed" 20000 (fun n -> Returns.partition [ for i in 1 .. n -> if i % 2 = 0 then (Returns.fail "e" : R) else Returns.warn "w" i ])
        scale "dedupeWarnings" 20000 (fun n -> Returns.dedupeWarnings (Returns.warnMany (Seq.init n (fun i -> string (i % 100))) 1))
        scale "eachItemWith, all invalid" 5000 (fun n -> eachItemWith (fun (i: int) -> Returns.fail { message = "m"; property = "p"; errorCode = "c" }) "Items" (Seq.init n id))
        scale "ReturnsParallel.traverseArray" 20000 (fun n -> ReturnsParallel.traverseArray (ParallelOptions()) (fun i -> (Returns.ok i : R)) (Array.init n id))
        scale "ReturnsTask.traverseArray (sequential)" 20000 (fun n -> (ReturnsTask.traverseArray (fun i -> Task.FromResult (Returns.ok i : R)) (Array.init n id)).Result)
        scale "ReturnsTask.traverseArrayParallel dop=8" 20000 (fun n -> (ReturnsTask.traverseArrayParallel 8 CancellationToken.None (fun i -> Task.FromResult (Returns.ok i : R)) (Array.init n id)).Result)
        scale "ReturnsTask parallel fail-fast, all fail, dop=n" 1000 (fun n ->
            let go = TaskCompletionSource<unit>()
            let t = ReturnsTask.traverseArrayParallelFailFast n CancellationToken.None (fun i -> task {
                let! () = go.Task
                return (Returns.fail "e" : R) }) (Array.init n id)
            go.SetResult()
            t.Result))

/// <summary>ns and bytes per operation, against plain Result and exceptions.</summary>
let cost () =
    let n = 2_000_000
    let mutable sink = 0
    let bench name k (f: int -> int) =
        let run () = (let mutable s = 0 in (for i in 1 .. k do s <- s + f i); sink <- sink + s)
        run ()
        let ms, b = measure run
        printfn "%-58s %8.1f ns %8.1f B" name (ms * 1e6 / float k) (float b / float k)
    let inline step x : R = if x < 0 then Returns.fail "neg" else Returns.ok (x + 1)
    let stepR x : Result<int,string> = if x < 0 then Error "neg" else Ok (x + 1)
    bench "Result.bind x3 (FSharp.Core)" n (fun i -> match stepR i |> Result.bind stepR |> Result.bind stepR with Ok v -> v | Error _ -> 0)
    bench "Returns >>= x3" n (fun i -> match step i >>= step >>= step with Succeeded (v, _) -> v | Failed _ -> 0)
    bench "returns { let! x3 }" n (fun i -> match returns { let! a = step i in let! b = step a in return! step b } with Succeeded (v, _) -> v | Failed _ -> 0)
    bench "Returns failure short-circuit x3" n (fun i -> match step -i >>= step >>= step with Succeeded (v, _) -> v | Failed _ -> 0)
    bench "try/throw/catch" 20000 (fun i -> try (if i > 0 then failwith "neg" else i) with _ -> 0)
    let ms, b = measure (fun () -> (returnsTask { let! a = step 1 in let! b = step a in return b }).Result)
    let k = 200000
    let ms, b = measure (fun () -> for _ in 1 .. k do (returnsTask { let! a = step 1 in let! b = step a in return b }).Result |> ignore)
    printfn "%-58s %8.1f ns %8.1f B" "returnsTask { let! x2 }" (ms * 1e6 / float k) (float b / float k)

/// <summary>Retained memory of the message rope against a list.</summary>
let retained () =
    let live () = GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); GC.GetTotalMemory true
    let n = 1_000_000
    let b0 = live ()
    let mutable r : R = Returns.ok 0
    for _ in 1 .. n do r <- Returns.appendMessage "w" r
    let b1 = live ()
    let l = match r with Succeeded (_, w) -> w.AsList | _ -> []
    let b2 = live ()
    printfn "1M warnings retained: rope %.1f B/msg, list %.1f B/msg" (float (b1 - b0) / float n) (float (b2 - b1) / float n)
    GC.KeepAlive r; GC.KeepAlive l

/// <summary>Reports the outcome of an edge case.</summary>
/// <param name="name">Label of the line printed.</param>
/// <param name="f">The case; returns the text to print. Run on the pool with a 15 s limit, an exception is reported as the outcome.</param>
let edge name (f: unit -> string) =
    let t = Task.Run(fun () -> try f () with e -> "EXN " + (match e with :? AggregateException as a -> "Aggregate/" + a.InnerException.GetType().Name + ": " + a.InnerException.Message | _ -> e.GetType().Name + ": " + e.Message))
    printfn "%-58s %s" name (if t.Wait 15000 then t.Result.Replace("\n", " ") else "HANG (>15 s)")

/// <summary>The record validated by the null-handling edge cases.</summary>
type Rec = { Name: string; Items: int list }
/// <summary>Edge cases (null inputs, NaN, throwing cancellation callbacks, null tasks, limits): prints what each one does, never throws.</summary>
let edges () =
    let ct = CancellationToken.None
    edge "null string with hasMaxLengthOf" (fun () -> let v = createValidatorFor<Rec>() { validate (fun r -> r.Name) [ hasMaxLengthOf 5 ] } in string (v { Name = null; Items = [] }))
    edge "null string with hasMinLengthOf" (fun () -> let v = createValidatorFor<Rec>() { validate (fun r -> r.Name) [ hasMinLengthOf 5 ] } in string (v { Name = null; Items = [] }))
    edge "null string with hasLengthOf" (fun () -> let v = createValidatorFor<Rec>() { validate (fun r -> r.Name) [ hasLengthOf 5 ] } in string (v { Name = null; Items = [] }))
    edge "null list with eachItemWith" (fun () -> string (eachItemWith (fun (_: int) -> valid) "Items" null))
    edge "NaN with isGreaterThan 0 / isLessThan 0" (fun () -> sprintf "%b %b" (Returns.isFailure (isGreaterThan 0.0 "x" nan)) (Returns.isFailure (isLessThan 0.0 "x" nan)))
    edge "NaN with isNotEqualTo nan" (fun () -> sprintf "failure=%b" (Returns.isFailure (isNotEqualTo nan "x" nan)))
    // fail-fast at item 0 while item 1 has registered a cancellation callback that throws
    let throwing (cbThrows: bool) () =
        let ready = TaskCompletionSource()
        let r =
            (ReturnsTask.traverseArrayParallelCancellableFailFast 2 ct (fun i (tok: CancellationToken) ->
                task {
                    if i = 0 then
                        do! ready.Task
                        return (Returns.fail "real error" : R)
                    else
                        use _ = tok.Register(fun () -> if cbThrows then failwith "callback boom")
                        ready.SetResult()
                        try do! Task.Delay(3000, tok) with _ -> ()
                        return Returns.ok i
                }) [| 0; 1 |]).Result
        string r
    edge "fail-fast, cancel callback ok" (throwing false)
    edge "fail-fast, cancel callback THROWS" (throwing true)
    // cancel callback that needs another item's progress: is user code run while the library holds its lock?
    edge "cancel callback waits for another failing item" (fun () ->
        let ready, other = new CountdownEvent(2), new ManualResetEventSlim()
        let sw = Stopwatch.StartNew()
        let mutable waited = "callback not run"
        let r =
            (ReturnsTask.traverseArrayParallelCancellableFailFast 3 ct (fun i (tok: CancellationToken) ->
                task {
                    do! Task.Yield()
                    match i with
                    | 0 -> ready.Wait(); return (Returns.fail "zero" : R)
                    | 1 ->
                        // fails too; its completion needs the library lock
                        ready.Signal() |> ignore
                        tok.WaitHandle.WaitOne() |> ignore
                        other.Set()
                        return Returns.fail "one"
                    | _ ->
                        use _ = tok.Register(fun () -> ())
                        ready.Signal() |> ignore
                        try do! Task.Delay(5000, tok) with _ -> ()
                        return Returns.ok i
                }) [| 0; 1; 2 |]).Result
        sprintf "%O in %d ms" r sw.ElapsedMilliseconds)
    edge "function returns null task" (fun () -> string (ReturnsTask.traverseArrayParallel 2 ct (fun (_: int) -> (null : Task<R>)) [| 1 |]).Result)
    edge "map2 with one faulted branch" (fun () -> string (ReturnsTask.map2 (+) (Task.FromException<R>(exn "boom")) (Task.FromResult (Returns.ok 1 : R))).Result)
    edge "dop = Int32.MaxValue" (fun () -> string (Returns.isSuccess (ReturnsTask.traverseArrayParallel Int32.MaxValue ct (fun i -> Task.FromResult (Returns.ok i : R)) [| 1 .. 1000 |]).Result))
    edge "ReturnsParallel empty input" (fun () -> string (ReturnsParallel.traverseArray (ParallelOptions()) (fun i -> (Returns.ok i : R)) [||]))
    edge "ReturnsParallel two exceptions: lowest index" (fun () -> string (ReturnsParallel.traverseArray (ParallelOptions()) (fun i -> if i >= 3 then failwithf "i=%d" i else (Returns.ok i : R)) [| 0 .. 99 |]))
    edge "retry zero delay x5000" (fun () ->
        let mutable c = 0
        let r = (ReturnsTask.retry { MaxAttempts = 5000; BaseDelay = TimeSpan.Zero; MaxDelay = TimeSpan.Zero; Jitter = true } (fun _ -> true) (fun () _ -> c <- c + 1; Task.FromResult (Returns.fail "e" : R)) () ct).Result
        sprintf "%O attempts=%d" r c)
    edge "equality/hash of 1M-message ropes" (fun () ->
        let mk () = Seq.fold (fun (r: R) _ -> Returns.appendMessage "w" r) (Returns.ok 0) (seq { 1 .. 1_000_000 })
        let a, b = mk (), mk ()
        sprintf "eq=%b hash=%b" (a = b) (hash a = hash b))
    edge "ToString of 1M-message rope" (fun () -> let r = Seq.fold (fun (r: R) _ -> Returns.appendMessage "w" r) (Returns.ok 0) (seq { 1 .. 1_000_000 }) in sprintf "len=%d" (r.ToString().Length))

/// <summary>Clean recursion through the builder.</summary>
let rec goClean i : R =
    if i = 0 then Returns.ok 0
    else returns {
        let! x = Returns.ok (i - 1)
        return! goClean x }
/// <summary>Task recursion, every step already completed.</summary>
let rec goTask i : Task<R> =
    returnsTask {
        if i = 0 then return 0
        else
            let! x = (Returns.ok (i - 1) : R)
            return! goTask x }
/// <summary>Task recursion with a real asynchronous pause at each step.</summary>
let rec goYield i : Task<R> =
    returnsTask {
        do! Task.Run(fun () -> ())
        if i = 0 then return 0
        else return! goYield (i - 1) }

/// <summary>Deep recursion; run in its own process because an overflow kills it.</summary>
/// <param name="what">Kind: clean, warned, taskrec, taskyield, taskfor, for or print.</param>
/// <param name="n">Depth.</param>
let deep what n =
    match what with
    | "clean" -> goClean n |> ignore
    | "warned" -> warnOk n |> ignore
    | "taskrec" -> (goTask n).Result |> ignore
    | "taskyield" -> (goYield n).Result |> ignore
    | "taskfor" -> (returnsTask { for _ in 1 .. n do do! (Returns.warn "w" () : Returns<unit,string>) }).Result |> ignore
    | "for" -> returns { for _ in 1 .. n do do! (Returns.warn "w" () : Returns<unit,string>) } |> ignore
    | "print" -> sprintf "%A" (Returns.failMany (Seq.init n string) : R) |> ignore
    | _ -> failwith "?"
    printfn "deep %s n=%d ok" what n

/// <summary>Random inputs: laws, rope against a list model, parallel against sequential.</summary>
/// <param name="seconds">How long to keep generating cases.</param>
let fuzz seconds =
    let rnd = Random 12345
    let sw = Stopwatch.StartNew()
    let mutable cases, bad = 0, 0
    let check name ok info = (if not ok then bad <- bad + 1; (if bad <= 5 then printfn "  MISMATCH %s %s" name info))
    let gen () : R =
        let ms k = List.init (rnd.Next k) (fun _ -> string (rnd.Next 5))
        if rnd.Next 4 = 0 then Failure ("e" :: ms 4) else Success (rnd.Next 100, ms 4)
    let rec rope d : Messages<int> * int list =
        match (if d = 0 then rnd.Next 3 else rnd.Next 5) with
        | 0 -> Messages.empty, []
        | 1 -> let x = rnd.Next 9 in Messages.singleton x, [ x ]
        | 2 -> let l = List.init (rnd.Next 4) (fun _ -> rnd.Next 9) in Messages.ofList l, l
        | 3 -> let a, la = rope (d - 1) in let x = rnd.Next 9 in Messages.add x a, la @ [ x ]
        | _ -> let a, la = rope (d - 1) in let b, lb = rope (d - 1) in Messages.append a b, la @ lb
    let ct = CancellationToken.None
    while sw.Elapsed.TotalSeconds < seconds do
        cases <- cases + 1
        let m, l = rope 7
        check "rope" (m.AsList = l && m.Count = l.Length && m = Messages.ofList l && hash m = hash (Messages.ofList l) && Messages.toList (Messages.map ((*) 2) m) = List.map ((*) 2) l) ""
        let a, b, c = gen (), gen (), gen ()
        let f _ = b
        let g _ = c
        check "assoc" (((a >>= f) >>= g) = (a >>= (fun x -> f x >>= g))) (sprintf "%A %A %A" a b c)
        check "map/bind" (Returns.map ((+) 1) a = (a >>= (fun x -> Returns.ok (x + 1)))) (sprintf "%A" a)
        let xs = Array.init (rnd.Next 40) (fun _ -> gen ())
        let idx = Array.init xs.Length id
        let slow i = (if i % 7 = 0 then Thread.SpinWait 200); xs.[i]
        let dop = 1 + rnd.Next 8
        let po = ParallelOptions(MaxDegreeOfParallelism = dop)
        let s, sf = Returns.traverseArray slow idx, Returns.traverseArrayFailFast slow idx
        let slowT i = task {
            if i % 3 = 0 then do! Task.Yield()
            return slow i }
        check "parallel" (ReturnsParallel.traverseArray po slow idx = s) ""
        check "parallel ff" (ReturnsParallel.traverseArrayFailFast po slow idx = sf) ""
        check "task" ((ReturnsTask.traverseArrayParallel dop ct slowT idx).Result = s) ""
        check "task ff" ((ReturnsTask.traverseArrayParallelFailFast dop ct slowT idx).Result = sf) ""
        check "list" (Returns.traverseList slow (List.ofArray idx) = Returns.map List.ofArray s) ""
        check "listff" (Returns.traverseListFailFast slow (List.ofArray idx) = Returns.map List.ofArray sf) ""
    printfn "fuzz: %d cases, %d mismatches" cases bad

/// <summary>Sustained concurrent load with failures, timeouts and cancellations; live memory must stay flat.</summary>
let soak seconds =
    let live () = GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); float (GC.GetTotalMemory true) / 1e6
    let sw = Stopwatch.StartNew()
    let rnd = Random 1
    let mutable rounds, wrong = 0, 0
    use parent = new CancellationTokenSource() // long-lived caller token: linked sources must be released
    let mutable next = 0.0
    while sw.Elapsed.TotalSeconds < seconds do
        let bad = rnd.Next 400
        let op i (tok: CancellationToken) = task {
            if i = bad then return (Returns.fail "bad" : R)
            else
                if i % 50 = 0 then do! Task.Delay(1, tok)
                return Returns.warn "w" i }
        let timed = ReturnsTask.withTimeout (TimeSpan.FromSeconds 5.0) (fun _ -> "timeout") op
        let r = (ReturnsTask.traverseArrayParallelCancellableFailFast 16 parent.Token timed [| 0 .. 399 |]).Result
        (match r with Failed _ -> () | _ -> wrong <- wrong + 1)
        rounds <- rounds + 1
        if sw.Elapsed.TotalSeconds >= next then
            printfn "  t=%4.0fs rounds=%d live=%.2f MB rss=%d MB threads=%d" sw.Elapsed.TotalSeconds rounds (live ()) (Process.GetCurrentProcess().WorkingSet64 / 1000000L) ThreadPool.ThreadCount
            next <- next + seconds / 5.0
    printfn "soak: %d rounds, %d wrong results, live=%.2f MB" rounds wrong (live ())

/// <summary>Entry point: picks the scenario from the first argument.</summary>
/// <param name="argv">Scenario name and its arguments.</param>
/// <returns>0.</returns>
[<EntryPoint>]
let main argv =
    let arg i d = if argv.Length > i then argv.[i] else d
    match arg 0 "" with
    | "scaling" -> scaling ()
    | "cost" -> cost ()
    | "retained" -> retained ()
    | "edges" -> edges ()
    | "deep" -> deep (arg 1 "") (int (arg 2 "0"))
    | "fuzz" -> fuzz (float (arg 1 "10"))
    | "soak" -> soak (float (arg 1 "20"))
    | s -> printfn "unknown scenario %s" s
    0
