// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     09/12/2026
// Purpose:  Typical scenarios and limit tests of ReturnsParallel, ReturnsTask and returnsTask { }.
//
// REVISIONS:
//
// 09/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>Typical uses of the multitasking support, and tests that push it to its limits.</summary>
module ConcurrencyLimitTests

open System
open System.Collections.Concurrent
open System.Threading
open System.Threading.Tasks
open Expecto
open ROP

// ----- helpers -----

/// <summary>Waits for a task, failing the test instead of hanging the run on a deadlock.</summary>
/// <param name="t">The task.</param>
/// <returns>The result of the task.</returns>
let private await (t: Task<'T>) : 'T =
    if not (t.Wait(TimeSpan.FromSeconds 120.)) then failtest "timeout: the task did not complete in 120 s"
    t.Result

/// <summary>Awaits a task that must fault or be cancelled.</summary>
/// <param name="t">The task.</param>
/// <returns>The exception, unwrapped.</returns>
let private fault (t: Task<'T>) : exn =
    try
        await t |> ignore
        failtest "expected the task to fail"
    with
    | :? AggregateException as e -> e.InnerException
    | e -> e

/// <summary>Multiples of 7 fail, multiples of 3 warn, the others succeed.</summary>
/// <param name="x">The item.</param>
/// <returns>The result for the item.</returns>
let private classify (x: int) : Returns<int, string> =
    if x % 7 = 0 then Returns.fail $"e{x}"
    elif x % 3 = 0 then Returns.warn $"w{x}" (x * 2)
    else Returns.ok (x * 2)

/// <summary>An asynchronous version of <c>classify</c> that really yields.</summary>
/// <param name="x">The item.</param>
/// <returns>A task of the result.</returns>
let private classifyAsync (x: int) =
    task {
        do! Task.Yield()
        return classify x
    }

/// <summary>Runs one item but records how many run at the same time.</summary>
/// <param name="running">One-cell counter of running items.</param>
/// <param name="peak">One-cell maximum seen.</param>
/// <param name="x">The item.</param>
/// <returns>A task of the item.</returns>
let private tracked (running: int array) (peak: int array) (x: int) : Task<Returns<int, string>> =
    task {
        let now = Interlocked.Increment(&running.[0])
        lock peak (fun () -> peak.[0] <- max peak.[0] now)
        do! Task.Delay 2
        Interlocked.Decrement(&running.[0]) |> ignore
        return Returns.ok x
    }

// ----- typical scenarios -----

/// <summary>Everyday uses: service calls, pipelines, retries and timeouts.</summary>
let typicalConcurrencyTests =
    testList "Multitasking - typical scenarios" [

        test "fan-out of 300 service calls: values, warnings and errors come back in input order" {
            let inputs = Array.init 300 id
            let call (x: int) =
                task {
                    // Later items answer sooner, so completion order is the reverse of input order.
                    do! Task.Delay((300 - x) % 5)
                    return classify x
                }
            let actual = ReturnsTask.traverseArrayParallel 32 CancellationToken.None call inputs |> await
            Expect.equal actual (Returns.traverseArray classify inputs) "same as the sequential traversal"
        }

        test "load, then validate in parallel, then combine, inside returnsTask { }" {
            let load id = task { return Returns.warn "cached" [ id; id + 1; id + 2 ] }
            let price (x: int) = task { return Returns.ok (x * 10) }
            let result =
                returnsTask {
                    let! ids = load 1
                    let! prices = ReturnsTask.traverseListParallel 4 CancellationToken.None price ids
                    and! label = task { return Returns.warn "default label" "order" }
                    return label, List.sum prices
                }
                |> await
            match result with
            | Success (value, warnings) ->
                Expect.equal value ("order", 60) "value"
                Expect.equal warnings [ "cached"; "default label" ] "warnings in order"
            | Failure e -> failtestf "unexpected failure %A" e
        }

        test "flaky calls with retry inside a parallel traversal all succeed" {
            let attempts = ConcurrentDictionary<int, int>()
            // Every item fails twice before succeeding.
            let flaky (x: int) (_: CancellationToken) : Task<Returns<int, string>> =
                task {
                    let n = attempts.AddOrUpdate(x, 1, fun _ v -> v + 1)
                    return (if n < 3 then Returns.fail "transient" else Returns.ok x)
                }
            let policy = { MaxAttempts = 3; BaseDelay = TimeSpan.FromMilliseconds 1.; MaxDelay = TimeSpan.FromMilliseconds 2.; Jitter = true }
            let call = ReturnsTask.retry policy (fun _ -> true) flaky
            let actual = ReturnsTask.traverseArrayParallelCancellable 16 CancellationToken.None call (Array.init 100 id) |> await
            Expect.equal actual (Returns.ok (Array.init 100 id)) "all values, no errors"
            Expect.equal (attempts.Values |> Seq.sum) 300 "three attempts per item"
        }

        test "slow calls are reported by timeout, fast ones succeed" {
            let call (x: int) (ct: CancellationToken) : Task<Returns<int, string>> =
                task {
                    if x % 10 = 0 then do! Task.Delay(Timeout.Infinite, ct)
                    return Returns.ok x
                }
            let guarded = ReturnsTask.withTimeout (TimeSpan.FromMilliseconds 50.) (sprintf "timeout %d") call
            let actual = ReturnsTask.traverseArrayParallelCancellable 8 CancellationToken.None guarded (Array.init 40 id) |> await
            Expect.equal actual (Failure [ "timeout 0"; "timeout 10"; "timeout 20"; "timeout 30" ]) "the four slow items"
        }

        test "CPU-bound parallel traversal of 100k items equals the sequential one" {
            let inputs = Array.init 100_000 id
            let actual = ReturnsParallel.traverseArray (ParallelOptions()) classify inputs
            Expect.equal actual (Returns.traverseArray classify inputs) "same result"
        }
    ]

// ----- limits -----

/// <summary>Sizes, depths and degrees of parallelism far from everyday values.</summary>
let concurrencyLimitTests =
    testList "Multitasking - limits" [

        test "100k asynchronous items, dop 64: complete and in input order" {
            let inputs = Array.init 100_000 id
            let actual = ReturnsTask.traverseArrayParallel 64 CancellationToken.None classifyAsync inputs |> await
            Expect.equal actual (Returns.traverseArray classify inputs) "same result"
        }

        test "a million errors from the CPU-bound traversal are all kept, in order" {
            let actual = ReturnsParallel.traverseArray (ParallelOptions()) (fun (x: int) -> Returns.fail x : Returns<int, int>) (Array.init 1_000_000 id)
            match actual with
            | Failed (first, rest) ->
                let errors = first :: Messages.toList rest
                Expect.equal errors.Length 1_000_000 "count"
                Expect.equal errors (List.init 1_000_000 id) "order"
            | Succeeded _ -> failtest "expected a Failure"
        }

        test "a degree of parallelism far above the number of items, or Int32.MaxValue, works" {
            for dop in [ 1_000_000; Int32.MaxValue ] do
                let actual = ReturnsTask.traverseListParallel dop CancellationToken.None classifyAsync [ 1; 2; 3 ] |> await
                Expect.equal actual (Returns.traverseList classify [ 1; 2; 3 ]) $"dop {dop}"
        }

        test "unbounded ParallelOptions (-1) works" {
            let options = ParallelOptions(MaxDegreeOfParallelism = -1)
            let inputs = Array.init 10_000 id
            Expect.equal (ReturnsParallel.traverseArray options classify inputs) (Returns.traverseArray classify inputs) "same result"
        }

        test "500 items overlapping: the degree of parallelism is never exceeded" {
            for dop in [ 1; 3; 50 ] do
                let running, peak = [| 0 |], [| 0 |]
                ReturnsTask.traverseArrayParallel dop CancellationToken.None (tracked running peak) (Array.init 500 id) |> await |> ignore
                Expect.isLessThanOrEqual peak.[0] dop $"peak with dop {dop}"
        }

        test "functions that block their thread still run in parallel" {
            // Four items that wait for each other: only possible if they run on different threads at the same time.
            use barrier = new Barrier(4)
            let blocking (x: int) : Task<Returns<int, string>> =
                let met = barrier.SignalAndWait(TimeSpan.FromSeconds 30.)
                Task.FromResult(if met then Returns.ok x else Returns.fail "not parallel")
            let actual = ReturnsTask.traverseArrayParallel 4 CancellationToken.None blocking [| 1; 2; 3; 4 |] |> await
            Expect.equal actual (Returns.ok [| 1; 2; 3; 4 |]) "all met at the barrier"
        }

        test "200 traversals running at the same time do not interfere" {
            let inputs = Array.init 500 id
            let expected = Returns.traverseArray classify inputs
            let all =
                Task.WhenAll [| for _ in 1 .. 200 -> ReturnsTask.traverseArrayParallel 8 CancellationToken.None classifyAsync inputs |]
                |> await
            for actual in all do
                Expect.equal actual expected "same result"
        }

        test "parallel traversals nested three levels deep complete (no thread-pool deadlock)" {
            let leaf (x: int) = classifyAsync x
            let middle (x: int) = ReturnsTask.traverseArrayParallel 2 CancellationToken.None leaf [| x + 1; x + 2; x + 4 |]
            let outer (x: int) = ReturnsTask.traverseArrayParallel 2 CancellationToken.None middle [| x; x + 10; x + 20 |]
            let actual = ReturnsTask.traverseArrayParallel 4 CancellationToken.None outer (Array.init 20 (fun i -> i * 100)) |> await
            let expected =
                Array.init 20 (fun i -> i * 100)
                |> Returns.traverseArray (fun x ->
                    [| x; x + 10; x + 20 |] |> Returns.traverseArray (fun y -> Returns.traverseArray classify [| y + 1; y + 2; y + 4 |]))
            Expect.equal actual expected "same result"
        }

        test "nested CPU-bound traversals complete" {
            let inner (x: int) = ReturnsParallel.traverseArray (ParallelOptions()) classify (Array.init 64 (fun i -> x + i))
            let actual = ReturnsParallel.traverseArray (ParallelOptions()) inner (Array.init 64 id)
            let expected = Array.init 64 id |> Returns.traverseArray (fun x -> Returns.traverseArray classify (Array.init 64 (fun i -> x + i)))
            Expect.equal actual expected "same result"
        }

        test "sequential traversal of 1M already-completed tasks does not overflow the stack" {
            let completed = Task.FromResult(Returns.ok 1 : Returns<int, string>)
            let actual = ReturnsTask.traverseArray (fun (_: int) -> completed) (Array.zeroCreate 1_000_000) |> await
            Expect.equal (Returns.map Array.length actual) (Returns.ok 1_000_000) "all items"
        }

        test "a for loop of 1M synchronous steps in returnsTask { } does not overflow the stack" {
            let actual =
                returnsTask {
                    let total = ref 0
                    for i in 1 .. 1_000_000 do
                        if i % 100_000 = 0 then do! Returns.warn $"at {i}" ()
                        total.Value <- total.Value + 1
                    return total.Value
                }
                |> await
            match actual with
            | Success (total, warnings) ->
                Expect.equal total 1_000_000 "iterations"
                Expect.equal warnings.Length 10 "warnings"
            | Failure e -> failtestf "unexpected failure %A" e
        }

        test "a chain of 100k binds waiting on one pending task completes when it is released" {
            let gate = TaskCompletionSource<Returns<int, string>>()
            let mutable chain = gate.Task
            for _ in 1 .. 100_000 do
                chain <- chain |> ReturnsTask.bind (fun v -> Task.FromResult(Returns.ok (v + 1)))
            gate.SetResult(Returns.ok 0)
            Expect.equal (await chain) (Returns.ok 100_000) "every step ran"
        }

        test "1000 operations that never complete are all stopped by their timeout" {
            let never (_: int) (ct: CancellationToken) : Task<Returns<int, string>> =
                task {
                    do! Task.Delay(Timeout.Infinite, ct)
                    return Returns.ok 0
                }
            let guarded = ReturnsTask.withTimeout (TimeSpan.FromMilliseconds 20.) (sprintf "timeout %d") never
            let actual = ReturnsTask.traverseArrayParallelCancellable 250 CancellationToken.None guarded (Array.init 1000 id) |> await
            Expect.equal actual (Failure (List.init 1000 (sprintf "timeout %d"))) "every item, in order"
        }

        test "retry with 10 000 immediate attempts neither overflows nor loses the last errors" {
            let count = ref 0
            let failing (_: unit) (_: CancellationToken) : Task<Returns<int, int>> =
                count.Value <- count.Value + 1
                Task.FromResult(Returns.fail count.Value)
            let policy = { MaxAttempts = 10_000; BaseDelay = TimeSpan.Zero; MaxDelay = TimeSpan.Zero; Jitter = false }
            let actual = ReturnsTask.retry policy (fun _ -> true) failing () CancellationToken.None |> await
            Expect.equal actual (Failure [ 10_000 ]) "errors of the last attempt"
        }

        test "when every item throws, the exception is the one of the first item" {
            let boom (x: int) : Task<Returns<int, string>> = task { return failwithf "boom %d" x }
            let e = ReturnsTask.traverseArrayParallel 16 CancellationToken.None boom (Array.init 10_000 id) |> fault
            Expect.equal e.Message "boom 0" "lowest index"
        }

        test "a function returning a null task faults the traversal instead of hanging it" {
            let broken (_: int) : Task<Returns<int, string>> = null
            let e = ReturnsTask.traverseArrayParallel 4 CancellationToken.None broken [| 1; 2 |] |> fault
            Expect.isNotNull (box e) "an exception"
        }

        test "cancelling at random moments gives either the full result or a cancellation, never a partial one" {
            let inputs = Array.init 200 id
            let expected = Returns.traverseArray classify inputs
            let random = Random 12345
            for run in 1 .. 100 do
                use source = new CancellationTokenSource()
                let work = ReturnsTask.traverseArrayParallel 8 source.Token classifyAsync inputs
                if run % 2 = 0 then source.Cancel() else source.CancelAfter(random.Next 3)
                try
                    Expect.equal (await work) expected $"run {run}: a completed call returns everything"
                with
                | :? AggregateException as ae when (ae.InnerException :? OperationCanceledException) -> ()
        }

        test "nothing is still running after a fail-fast traversal returns" {
            let running = [| 0 |]
            let call (x: int) : Task<Returns<int, string>> =
                task {
                    Interlocked.Increment(&running.[0]) |> ignore
                    do! Task.Delay(x % 4)
                    Interlocked.Decrement(&running.[0]) |> ignore
                    return (if x = 50 then Returns.fail "stop" else Returns.ok x)
                }
            for _ in 1 .. 20 do
                let actual = ReturnsTask.traverseArrayParallelFailFast 16 CancellationToken.None call (Array.init 1000 id) |> await
                Expect.equal actual (Failure [ "stop" ]) "the failing item"
                Expect.equal (Volatile.Read(&running.[0])) 0 "no item left running"
        }
    ]
