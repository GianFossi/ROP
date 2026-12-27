// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests of ReturnsParallel, ReturnsTask and returnsTask { }.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Cancellation, tryCatch, timeout and retry.
// 08/12/2026: Standard file header and code comments.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// Tests of the multitasking support: ReturnsParallel (CPU-bound), ReturnsTask / returnsTask { } (async).
///
/// The guiding property is EQUIVALENCE: whatever the scheduling, the parallel and asynchronous functions return exactly
/// what their sequential namesakes return (same value, same warnings and errors, in input order). It is checked over
/// every combination of Returns shapes, several degrees of parallelism, and repeated stress runs with randomized timing.
module ConcurrencyTests

open System
open System.Threading
open System.Threading.Tasks
open Expecto
open ROP

// ----- helpers (self-contained: this file is compiled before Program.fs) -----

/// Waits for a task with a timeout, so a deadlock fails the test instead of hanging the run.
let private await (t: Task<'T>) : 'T =
    if not (t.Wait(TimeSpan.FromSeconds 60.)) then failtest "timeout: the task did not complete in 60 s"
    t.Result

/// Awaits a task that must fault, returning the exception (unwrapped from AggregateException).
let private awaitFault (t: Task<'T>) : exn =
    try
        await t |> ignore
        failtest "expected the task to fail"
    with
    | :? AggregateException as ae -> ae.InnerException
    | e -> e

/// <summary>Every shape of Returns (clean, warned, failed) built from a tag and a value.</summary>
/// <param name="tag">Prefix of the messages.</param>
/// <param name="value">Success value.</param>
/// <returns>The list of shapes.</returns>
let private shapes (tag: string) (value: int) : Returns<int,string> list =
    [ Success (value, [])
      Success (value, [ tag + "w1" ])
      Success (value, [ tag + "w1"; tag + "w2" ])
      Failure [ tag + "e1" ]
      Failure [ tag + "e1"; tag + "e2" ] ]

/// <summary>All lists of shapes up to a given length.</summary>
/// <param name="maxLen">Maximum list length.</param>
/// <returns>The lists.</returns>
let rec private shapeLists maxLen : Returns<int,string> list list =
    if maxLen = 0 then [ [] ]
    else
        let shorter = shapeLists (maxLen - 1)
        [ yield! shorter
          for tail in shorter |> List.filter (fun l -> l.Length = maxLen - 1) do
              for head in shapes $"[{maxLen}]" maxLen do
                  yield head :: tail ]

/// Runs an action that must throw, returning the exception.
let private catchExn (f: unit -> unit) : exn =
    try
        f ()
        failtest "expected an exception"
    with e -> e

/// <summary>Parallel options with the given degree of parallelism.</summary>
/// <param name="dop">Maximum degree of parallelism.</param>
/// <returns>The options.</returns>
let private opts (dop: int) = ParallelOptions(MaxDegreeOfParallelism = dop)
/// <summary>Degrees of parallelism exercised by the tests.</summary>
let private dops = [ 1; 2; 8 ]

/// A deterministic mix of shapes by value: multiples of 7 fail, multiples of 3 warn, the rest succeed.
let private classify (x: int) : Returns<int,string> =
    if x % 7 = 0 then Returns.fail $"e{x}"
    elif x % 3 = 0 then Returns.warn $"w{x}" (x * 2)
    else Returns.ok (x * 2)

/// <summary>Spins for a value-dependent time, so that items finish out of order.</summary>
/// <param name="x">Seed of the delay.</param>
/// <returns>Unit.</returns>
let private jitter (x: int) =
    // Varies the completion order from run to run without sleeping.
    Thread.SpinWait((x * 7919 + Environment.TickCount) % 200)

/// Increments the in-flight counter and records the maximum ever seen (thread-safe).
let private recordIn (inFlight: int array) (maxSeen: int array) : int =
    let now = Interlocked.Increment(&inFlight.[0])
    let rec bump () =
        let m = Volatile.Read(&maxSeen.[0])
        if now > m && Interlocked.CompareExchange(&maxSeen.[0], now, m) <> m then bump ()
    bump ()
    now

// ============================================================ ReturnsParallel

/// <summary>ReturnsParallel: equivalence, determinism, exceptions and cancellation.</summary>
let returnsParallelTests =
    testList "ReturnsParallel - equivalence, determinism, exceptions, cancellation" [

        test "traverseArray / traverseList equal the sequential ones on every shape combination, for dop 1, 2, 8" {
            for l in shapeLists 3 do
                for d in dops do
                    Expect.equal (ReturnsParallel.traverseArray (opts d) id (List.toArray l)) (Returns.traverseArray id (List.toArray l)) $"array dop={d} {l}"
                    Expect.equal (ReturnsParallel.traverseList (opts d) id l) (Returns.traverseList id l) $"list dop={d} {l}"
        }

        test "traverseArrayFailFast / traverseListFailFast equal the sequential ones on every shape combination" {
            for l in shapeLists 3 do
                for d in dops do
                    Expect.equal (ReturnsParallel.traverseArrayFailFast (opts d) id (List.toArray l)) (Returns.traverseArrayFailFast id (List.toArray l)) $"array dop={d} {l}"
                    Expect.equal (ReturnsParallel.traverseListFailFast (opts d) id l) (Returns.traverseListFailFast id l) $"list dop={d} {l}"
        }

        test "same result as the sequential function on a large input with a mixed function" {
            let xs = [| 1 .. 5000 |]
            Expect.equal (ReturnsParallel.traverseArray (opts 8) classify xs) (Returns.traverseArray classify xs) "accumulating"
            Expect.equal (ReturnsParallel.traverseArrayFailFast (opts 8) classify xs) (Returns.traverseArrayFailFast classify xs) "fail-fast"
        }

        test "stress: 40 runs with randomized timing always give the sequential result" {
            let xs = [| 1 .. 1500 |]
            let slow x = jitter x; classify x
            let expected = Returns.traverseArray classify xs
            let expectedFF = Returns.traverseArrayFailFast classify xs
            for run in 1 .. 40 do
                Expect.equal (ReturnsParallel.traverseArray (opts 8) slow xs) expected $"accumulating, run {run}"
                Expect.equal (ReturnsParallel.traverseArrayFailFast (opts 8) slow xs) expectedFF $"fail-fast, run {run}"
        }

        test "an empty input gives an empty Success" {
            Expect.equal (ReturnsParallel.traverseArray (opts 4) classify [||]) (Success ([||], [])) "array"
            Expect.equal (ReturnsParallel.traverseList (opts 4) classify []) (Success ([], [])) "list"
        }

        test "the degree of parallelism is respected" {
            let inFlight = [| 0 |]
            let maxSeen = [| 0 |]
            let f x =
                let now = recordIn inFlight maxSeen
                jitter x
                Interlocked.Decrement(&inFlight.[0]) |> ignore
                Returns.ok x
            ReturnsParallel.traverseArray (opts 3) f [| 1 .. 400 |] |> ignore
            Expect.isLessThanOrEqual maxSeen.[0] 3 "never more than 3 at once"
        }

        test "fail-fast with dop 1 does not visit the items after the first Failure" {
            let visited = [| 0 |]
            let f x =
                Interlocked.Increment(&visited.[0]) |> ignore
                if x = 5 then Returns.fail "boom" else Returns.ok x
            let r = ReturnsParallel.traverseArrayFailFast (opts 1) f [| 1 .. 100 |]
            Expect.equal r (Failure [ "boom" ]) "first failure"
            Expect.equal visited.[0] 5 "items 1..5 only"
        }

        test "an exception is rethrown unwrapped, and it is the one of the LOWEST index (deterministic)" {
            for run in 1 .. 30 do
                let f x =
                    jitter x
                    if x = 40 then failwith "high"
                    elif x = 3 then invalidOp "low"
                    else Returns.ok x
                let ex = catchExn (fun () -> ReturnsParallel.traverseArray (opts 8) f [| 1 .. 200 |] |> ignore)
                Expect.isTrue (ex :? InvalidOperationException) $"run {run}: original exception type"
                Expect.equal ex.Message "low" "lowest index wins"
        }

        test "a Failure below an exception wins in fail-fast mode (as the sequential traversal would stop first)" {
            let f x = if x = 2 then Returns.fail "failure" elif x = 9 then failwith "exception" else Returns.ok x
            Expect.equal (ReturnsParallel.traverseArrayFailFast (opts 8) f [| 1 .. 50 |]) (Failure [ "failure" ]) "failure first"
        }

        test "a cancelled token raises OperationCanceledException" {
            use cts = new CancellationTokenSource()
            cts.Cancel()
            let o = ParallelOptions(CancellationToken = cts.Token)
            Expect.throwsT<OperationCanceledException> (fun () -> ReturnsParallel.traverseArray o classify [| 1 .. 100 |] |> ignore) "cancelled"
        }

        test "null arguments are rejected" {
            Expect.throwsT<ArgumentNullException> (fun () -> ReturnsParallel.traverseArray null classify [| 1 |] |> ignore) "options"
            Expect.throwsT<ArgumentNullException> (fun () -> ReturnsParallel.traverseArray (opts 2) classify null |> ignore) "inputs"
        }

        test "the input array is not modified and results do not alias it" {
            let xs = [| 3; 1; 2 |]
            ReturnsParallel.traverseArray (opts 4) classify xs |> ignore
            Expect.equal xs [| 3; 1; 2 |] "input untouched"
        }
    ]

// ============================================================ ReturnsTask: bind / map / builder

/// <summary>ReturnsTask bind, map and the returnsTask { } builder.</summary>
let returnsTaskBuilderTests =
    testList "ReturnsTask - bind / map / returnsTask { }" [

        test "bind equals Returns.bind on every pair of shapes" {
            for r in shapes "a" 1 do
                for g in shapes "b" 2 do
                    let sync = Returns.bind (fun _ -> g) r
                    let asyn = ReturnsTask.bind (fun _ -> Task.FromResult g) (Task.FromResult r) |> await
                    Expect.equal asyn sync $"{r} >>= {g}"
        }

        test "map equals Returns.map on every shape" {
            for r in shapes "a" 1 do
                Expect.equal (ReturnsTask.map ((+) 10) (Task.FromResult r) |> await) (Returns.map ((+) 10) r) $"{r}"
        }

        test "map2 equals Returns.map2 on every pair of shapes (errors of both accumulated)" {
            for r1 in shapes "a" 1 do
                for r2 in shapes "b" 2 do
                    Expect.equal (ReturnsTask.map2 (+) (Task.FromResult r1) (Task.FromResult r2) |> await) (Returns.map2 (+) r1 r2) $"{r1} {r2}"
        }

        test "bind does not run the continuation after a Failure" {
            let ran = ref false
            let r = ReturnsTask.bind (fun x -> ran.Value <- true; Task.FromResult (Returns.ok x)) (Task.FromResult (Returns.fail "e")) |> await
            Expect.equal r (Failure [ "e" ]) "failure"
            Expect.isFalse ran.Value "not run"
        }

        test "let! / return over Returns and Task<Returns>: same warnings and order as returns { }" {
            for r1 in shapes "a" 1 do
                for r2 in shapes "b" 2 do
                    let sync =
                        returns {
                            let! a = r1
                            let! b = r2
                            return a + b
                        }
                    let asyn =
                        returnsTask {
                            let! a = r1
                            let! b = Task.FromResult r2
                            return a + b
                        } |> await
                    Expect.equal asyn sync $"{r1} {r2}"
        }

        test "and! accumulates the errors of every failing branch and merges warnings, like returns { }" {
            for r1 in shapes "a" 1 do
                for r2 in shapes "b" 2 do
                    for r3 in shapes "c" 3 do
                        let sync =
                            returns {
                                let! a = r1
                                and! b = r2
                                and! c = r3
                                return a + b + c
                            }
                        let asyn =
                            returnsTask {
                                let! a = Task.FromResult r1
                                and! b = Task.FromResult r2
                                and! c = Task.FromResult r3
                                return a + b + c
                            } |> await
                        Expect.equal asyn sync $"{r1} {r2} {r3}"
        }

        test "and! branches overlap in time (each waits for the other to start: it would deadlock if run one after the other)" {
            let started1, started2 = TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously), TaskCompletionSource<unit>(TaskCreationOptions.RunContinuationsAsynchronously)
            let branch (mine: TaskCompletionSource<unit>) (other: TaskCompletionSource<unit>) (v: int) : Task<Returns<int,string>> =
                task {
                    mine.SetResult ()
                    do! other.Task
                    return Returns.ok v
                }
            let r =
                returnsTask {
                    let! a = branch started1 started2 1
                    and! b = branch started2 started1 2
                    return a + b
                } |> await
            Expect.equal r (Success (3, [])) "both ran at the same time"
        }

        test "for loop: warnings in order, same as returns { }; a Failure stops it and keeps earlier warnings first" {
            let step (x: int) = if x = 3 then Returns.failMany [ "e3" ] else Returns.warn $"w{x}" ()
            let sync = returns { for x in [ 1; 2; 3; 4 ] do do! step x }
            let asyn = returnsTask { for x in [ 1; 2; 3; 4 ] do do! step x } |> await
            Expect.equal asyn sync "same as sync"
            Expect.equal asyn (Failure [ "w1"; "w2"; "e3" ]) "chronological"
            let ok = returnsTask { for x in [ 1; 2; 4 ] do do! step x } |> await
            Expect.equal ok (Success ((), [ "w1"; "w2"; "w4" ])) "all warnings"
        }

        test "while loop with an asynchronous body" {
            let i = ref 0
            let r =
                returnsTask {
                    while i.Value < 3 do
                        do! Task.Delay 1
                        i.Value <- i.Value + 1
                        do! Returns.warn $"w{i.Value}" ()
                } |> await
            Expect.equal r (Success ((), [ "w1"; "w2"; "w3" ])) "three iterations"
        }

        test "an exception thrown synchronously in the block faults the task instead of escaping" {
            let t : Task<Returns<int,string>> = returnsTask { failwith "boom"; return 1 }
            Expect.equal (awaitFault t).Message "boom" "faulted task"
        }

        test "try ... with turns an exception into a Failure" {
            let r =
                returnsTask {
                    try
                        failwith "boom"
                        return 1
                    with e -> return! Returns.fail e.Message
                } |> await
            Expect.equal r (Failure [ "boom" ]) "handled"
        }

        test "try ... finally and use dispose even when the block fails" {
            let log = ResizeArray<string>()
            let disposable = { new IDisposable with member _.Dispose() = log.Add "disposed" }
            let r : Returns<int,string> =
                returnsTask {
                    try
                        use _d = disposable
                        do! Returns.fail "stop"
                        return 1
                    finally log.Add "finally"
                } |> await
            Expect.equal r (Failure [ "stop" ]) "failure kept"
            Expect.equal (List.ofSeq log) [ "disposed"; "finally" ] "both ran, inner first"
        }

        test "ofTask / ofReturns wrap values" {
            Expect.equal (ReturnsTask.ofTask (Task.FromResult 5) |> await) (Success (5, []) : Returns<int,string>) "ofTask"
            Expect.equal (ReturnsTask.ofReturns (Returns.warn "w" 1) |> await) (Success (1, [ "w" ])) "ofReturns"
        }
    ]

// ============================================================ ReturnsTask: traversals

/// <summary>Asynchronous traversals equal the synchronous ones.</summary>
let returnsTaskTraverseTests =
    let asyncId (r: Returns<int,string>) = Task.FromResult r
    let ct = CancellationToken.None
    testList "ReturnsTask - traversals: sequential and bounded-parallel equal the synchronous ones" [

        test "sequential traverseArray/List and their FailFast variants equal Returns.* on every shape combination" {
            for l in shapeLists 3 do
                let arr = List.toArray l
                Expect.equal (ReturnsTask.traverseArray asyncId arr |> await) (Returns.traverseArray id arr) $"array {l}"
                Expect.equal (ReturnsTask.traverseArrayFailFast asyncId arr |> await) (Returns.traverseArrayFailFast id arr) $"array ff {l}"
                Expect.equal (ReturnsTask.traverseList asyncId l |> await) (Returns.traverseList id l) $"list {l}"
                Expect.equal (ReturnsTask.traverseListFailFast asyncId l |> await) (Returns.traverseListFailFast id l) $"list ff {l}"
        }

        test "parallel traversals equal the sequential ones on every shape combination, for dop 1, 2, 8" {
            for l in shapeLists 3 do
                let arr = List.toArray l
                for d in dops do
                    Expect.equal (ReturnsTask.traverseArrayParallel d ct asyncId arr |> await) (Returns.traverseArray id arr) $"array dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseArrayParallelFailFast d ct asyncId arr |> await) (Returns.traverseArrayFailFast id arr) $"array ff dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseListParallel d ct asyncId l |> await) (Returns.traverseList id l) $"list dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseListParallelFailFast d ct asyncId l |> await) (Returns.traverseListFailFast id l) $"list ff dop={d} {l}"
        }

        test "stress: 25 runs with random asynchronous delays always give the sequential result, in input order" {
            let xs = [| 1 .. 1200 |]
            let slow x =
                task {
                    do! Task.Delay (x % 3)
                    jitter x
                    return classify x
                }
            let expected = Returns.traverseArray classify xs
            let expectedFF = Returns.traverseArrayFailFast classify xs
            for run in 1 .. 25 do
                Expect.equal (ReturnsTask.traverseArrayParallel 16 ct slow xs |> await) expected $"accumulating, run {run}"
                Expect.equal (ReturnsTask.traverseArrayParallelFailFast 16 ct slow xs |> await) expectedFF $"fail-fast, run {run}"
        }

        test "at most dop items run at once, and several do overlap" {
            let inFlight = [| 0 |]
            let maxSeen = [| 0 |]
            let f x =
                task {
                    recordIn inFlight maxSeen |> ignore
                    do! Task.Delay 15
                    Interlocked.Decrement(&inFlight.[0]) |> ignore
                    return Returns.ok x
                }
            ReturnsTask.traverseArrayParallel 4 ct f [| 1 .. 40 |] |> await |> ignore
            Expect.isLessThanOrEqual maxSeen.[0] 4 "bounded by dop"
            Expect.isGreaterThanOrEqual maxSeen.[0] 2 "really concurrent"
        }

        test "fail-fast with dop 1 does not start the items after the first Failure" {
            let started = [| 0 |]
            let f x =
                task {
                    Interlocked.Increment(&started.[0]) |> ignore
                    return (if x = 5 then Returns.fail "boom" else Returns.ok x)
                }
            let r = ReturnsTask.traverseArrayParallelFailFast 1 ct f [| 1 .. 100 |] |> await
            Expect.equal r (Failure [ "boom" ]) "first failure"
            Expect.equal started.[0] 5 "items 1..5 only"
        }

        test "fail-fast picks the first failure BY INDEX even if a later one completes first" {
            // Item 2 fails slowly, item 6 fails immediately: the sequential traversal reports item 2.
            let f x =
                task {
                    if x = 2 then do! Task.Delay 80
                    return (if x = 2 || x = 6 then Returns.fail $"e{x}" else Returns.ok x)
                }
            for _ in 1 .. 5 do
                Expect.equal (ReturnsTask.traverseArrayParallelFailFast 8 ct f [| 1 .. 10 |] |> await) (Failure [ "e2" ]) "index order"
        }

        test "an exception faults the task with the exception of the LOWEST index (deterministic), after the running items finish" {
            for run in 1 .. 15 do
                let f x =
                    task {
                        do! Task.Delay (x % 4)
                        if x = 40 then failwith "high"
                        if x = 3 then invalidOp "low"
                        return Returns.ok x
                    }
                let ex = awaitFault (ReturnsTask.traverseArrayParallel 8 ct f [| 1 .. 100 |])
                Expect.equal ex.Message "low" $"run {run}"
                Expect.isTrue (ex :? InvalidOperationException) "original exception type, not wrapped"
        }

        test "a synchronous exception thrown by the function (before returning a task) is captured the same way" {
            let f (x: int) : Task<Returns<int,string>> = if x = 2 then invalidOp "sync" else Task.FromResult (Returns.ok x)
            Expect.equal (awaitFault (ReturnsTask.traverseArrayParallel 4 ct f [| 1 .. 5 |])).Message "sync" "captured"
        }

        test "a cancelled token raises OperationCanceledException and starts nothing" {
            use cts = new CancellationTokenSource()
            cts.Cancel()
            let started = [| 0 |]
            let f x =
                task {
                    Interlocked.Increment(&started.[0]) |> ignore
                    return Returns.ok x
                }
            let ex = awaitFault (ReturnsTask.traverseArrayParallel 4 cts.Token f [| 1 .. 50 |])
            Expect.isTrue (ex :? OperationCanceledException) "cancelled"
            Expect.equal started.[0] 0 "nothing started"
        }

        test "cancelling in the middle stops starting items, waits for the running ones, then raises OperationCanceledException" {
            use cts = new CancellationTokenSource()
            let started = [| 0 |]
            let f x =
                task {
                    if Interlocked.Increment(&started.[0]) = 5 then cts.Cancel()
                    do! Task.Delay 20
                    return Returns.ok x
                }
            let ex = awaitFault (ReturnsTask.traverseArrayParallel 2 cts.Token f [| 1 .. 1000 |])
            Expect.isTrue (ex :? OperationCanceledException) "cancelled"
            Expect.isLessThan started.[0] 1000 "did not run everything"
        }

        test "invalid dop and null arguments are rejected immediately" {
            Expect.throwsT<ArgumentException> (fun () -> ReturnsTask.traverseArrayParallel 0 ct asyncId [| Returns.ok 1 |] |> ignore) "dop 0"
            Expect.throwsT<ArgumentException> (fun () -> ReturnsTask.traverseArrayParallelFailFast (-3) ct asyncId [| Returns.ok 1 |] |> ignore) "dop negative"
            Expect.throwsT<ArgumentNullException> (fun () -> ReturnsTask.traverseArray (Unchecked.defaultof<int -> Task<Returns<int,string>>>) [| 1 |] |> ignore) "null function"
        }

        test "an empty input gives an empty Success" {
            Expect.equal (ReturnsTask.traverseArrayParallel 4 ct asyncId ([||]: Returns<int,string> array) |> await) (Success ([||], []) : Returns<int array,string>) "array"
            Expect.equal (ReturnsTask.traverseListParallelFailFast 4 ct asyncId ([]: Returns<int,string> list) |> await) (Success ([], []) : Returns<int list,string>) "list"
        }
    ]

/// The cancellable variants: the function receives a token that is cancelled when its result can no longer matter.
let returnsTaskCancellableTests =
    let asyncId (r: Returns<int,string>) = Task.FromResult r
    let ct = CancellationToken.None
    let withTok (r: Returns<int,string>) (_: CancellationToken) = Task.FromResult r
    testList "ReturnsTask - cancellable traversals (the token reaches the running work)" [

        test "without any cancellation they equal the sequential results on every shape, for dop 1, 2, 8" {
            for l in shapeLists 3 do
                let arr = List.toArray l
                for d in dops do
                    Expect.equal (ReturnsTask.traverseArrayParallelCancellable d ct withTok arr |> await) (Returns.traverseArray id arr) $"array dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseArrayParallelCancellableFailFast d ct withTok arr |> await) (Returns.traverseArrayFailFast id arr) $"array ff dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseListParallelCancellable d ct withTok l |> await) (Returns.traverseList id l) $"list dop={d} {l}"
                    Expect.equal (ReturnsTask.traverseListParallelCancellableFailFast d ct withTok l |> await) (Returns.traverseListFailFast id l) $"list ff dop={d} {l}"
        }

        test "fail-fast: a failure cancels the token of the RUNNING items above it, and returns without waiting for their full duration" {
            let cancelled = Array.zeroCreate<int> 6
            let f (i: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    if i = 0 then
                        do! Task.Delay 100
                        return Returns.fail "e0"
                    else
                        try
                            do! Task.Delay(TimeSpan.FromSeconds 30., token)
                            return Returns.ok i
                        with :? OperationCanceledException ->
                            cancelled.[i] <- 1
                            return Returns.ok i
                }
            let sw = Diagnostics.Stopwatch.StartNew()
            let r = ReturnsTask.traverseArrayParallelCancellableFailFast 8 ct f [| 0 .. 5 |] |> await
            Expect.equal r (Failure [ "e0" ]) "the first failure by index"
            Expect.isLessThan sw.Elapsed.TotalSeconds 10. "did not wait for the 30 s tasks"
            Expect.equal (Array.sum cancelled) 5 "all five running items above the failure saw the cancellation"
        }

        test "fail-fast: a throwing cancellation callback does not hide the real failure" {
            let ready = TaskCompletionSource()
            let f (i: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    if i = 0 then
                        do! ready.Task
                        return Returns.fail "real error"
                    else
                        use _ = token.Register(fun () -> failwith "callback boom")
                        ready.SetResult()
                        try do! Task.Delay(TimeSpan.FromSeconds 30., token) with _ -> ()
                        return Returns.ok i
                }
            let r = ReturnsTask.traverseArrayParallelCancellableFailFast 2 ct f [| 0; 1 |] |> await
            Expect.equal r (Failure [ "real error" ]) "the failure, not an AggregateException"
        }

        test "recursive returnsTask { return! } with synchronous steps does not overflow a small stack" {
            let rec go (i: int) : Task<Returns<int,string>> =
                returnsTask {
                    if i = 0 then return 0
                    else
                        let! x = (Returns.ok (i - 1) : Returns<int,string>)
                        return! go x
                }
            // 20,000 levels is far beyond what 256 KB of stack holds in either configuration (a few hundred in Release, tens in Debug).
            // The thread reports an exception instead of dying with it, so a failure is a failed test and not a crashed run.
            let mutable outcome = Unchecked.defaultof<Returns<int,string>>
            let mutable failure : exn = null
            let t = Thread((fun () -> try outcome <- go 20_000 |> await with e -> failure <- e), 256 * 1024)
            t.Start()
            t.Join()
            Expect.isNull failure "no exception"
            Expect.equal outcome (Returns.ok 0) "completed, no stack overflow"
        }

        test "a function that returns a null Task is reported as such, in every traversal and in bind" {
            let nullTask (_: int) : Task<Returns<int,string>> = null
            let nullTaskTok (_: int) (_: CancellationToken) : Task<Returns<int,string>> = null
            let mentionsNull (e: exn) =
                let rec root (e: exn) = match e with :? AggregateException as a -> root a.InnerException | _ -> e
                match root e with
                | :? InvalidOperationException as i -> i.Message.Contains "returned null"
                | _ -> false
            let faults name (t: Task<Returns<int array,string>>) = Expect.isTrue (mentionsNull (awaitFault t)) $"{name}: an InvalidOperationException that says the function returned null"
            faults "traverseArray" (ReturnsTask.traverseArray nullTask [| 1 |])
            faults "traverseArrayFailFast" (ReturnsTask.traverseArrayFailFast nullTask [| 1 |])
            faults "traverseArrayParallel" (ReturnsTask.traverseArrayParallel 2 ct nullTask [| 1; 2 |])
            faults "traverseArrayParallelFailFast" (ReturnsTask.traverseArrayParallelFailFast 2 ct nullTask [| 1; 2 |])
            faults "traverseArrayParallelCancellable" (ReturnsTask.traverseArrayParallelCancellable 2 ct nullTaskTok [| 1; 2 |])
            Expect.isTrue (mentionsNull (awaitFault (ReturnsTask.bind nullTask (Task.FromResult (Returns.ok 1))))) "bind"
        }

        test "an item BELOW the deciding failure is never cancelled, whatever finishes first" {
            // index 5 fails at once; index 2 fails later. Indexes 0..2 must run to completion (3 and 4 may be cancelled by the failure at 2), so "e2" wins.
            let sawCancel = Array.zeroCreate<int> 6
            let f (i: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    if i = 5 then
                        return Returns.fail "e5"
                    else
                        do! Task.Delay 150
                        if token.IsCancellationRequested then sawCancel.[i] <- 1
                        return (if i = 2 then Returns.fail "e2" else Returns.ok i)
                }
            for run in 1 .. 5 do
                Array.fill sawCancel 0 6 0
                let r = ReturnsTask.traverseArrayParallelCancellableFailFast 8 ct f [| 0 .. 5 |] |> await
                Expect.equal r (Failure [ "e2" ]) $"run {run}: lowest failing index decides"
                Expect.equal (Array.sum sawCancel.[0 .. 2]) 0 $"run {run}: items up to the deciding index 2 were never cancelled"
        }

        test "an exception at index i cancels items above i only" {
            let cancelled = Array.zeroCreate<int> 4
            let f (i: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    match i with
                    | 0 -> return Returns.ok 0
                    | 1 ->
                        do! Task.Delay 100
                        return failwith "boom"
                    | _ ->
                        try
                            do! Task.Delay(TimeSpan.FromSeconds 30., token)
                            return Returns.ok i
                        with :? OperationCanceledException ->
                            cancelled.[i] <- 1
                            return Returns.ok i
                }
            let ex = awaitFault (ReturnsTask.traverseArrayParallelCancellable 8 ct f [| 0 .. 3 |])
            Expect.equal ex.Message "boom" "the exception of the lowest index"
            Expect.equal (Array.sum cancelled) 2 "items 2 and 3 were cancelled"
        }

        test "the caller's token reaches the running items, and the call raises OperationCanceledException" {
            use cts = new CancellationTokenSource()
            let f (_: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    do! Task.Delay(TimeSpan.FromSeconds 30., token)
                    return Returns.ok 1
                }
            let t = ReturnsTask.traverseArrayParallelCancellable 4 cts.Token f [| 1 .. 8 |]
            cts.CancelAfter 100
            let sw = Diagnostics.Stopwatch.StartNew()
            let ex = awaitFault t
            Expect.isTrue (ex :? OperationCanceledException) "cancelled"
            Expect.isLessThan sw.Elapsed.TotalSeconds 10. "stopped early"
        }

        test "non-failing items are not cancelled by a plain Failure in the accumulating variant" {
            let sawCancel = Array.zeroCreate<int> 4
            let f (i: int) (token: CancellationToken) : Task<Returns<int,string>> =
                task {
                    do! Task.Delay (50 * (4 - i))
                    if token.IsCancellationRequested then sawCancel.[i] <- 1
                    return (if i = 3 then Returns.fail "e3" else Returns.ok i)
                }
            let r = ReturnsTask.traverseArrayParallelCancellable 4 ct f [| 0 .. 3 |] |> await
            Expect.equal r (Failure [ "e3" ]) "accumulates"
            Expect.equal (Array.sum sawCancel) 0 "nobody cancelled"
        }
    ]

/// <summary>tryCatch and tryCatchWith.</summary>
let returnsTaskTryCatchTests =
    testList "ReturnsTask - tryCatch / tryCatchWith" [
        test "a successful operation gives a clean Success" {
            let r = ReturnsTask.tryCatch (fun (x: int) -> Task.FromResult (x + 1)) 1 |> await
            Expect.equal r (Success (2, []) : Returns<int,exn>) "ok"
        }

        test "an exception inside the task becomes a Failure with the (unwrapped) exception" {
            let op (_: int) : Task<int> = task { do! Task.Delay 5
                                                 return invalidOp "inside" }
            match ReturnsTask.tryCatch op 1 |> await with
            | Failure [ e ] -> Expect.isTrue (e :? InvalidOperationException && e.Message = "inside") "InvalidOperationException"
            | other -> failtestf "unexpected %A" other
        }

        test "an exception thrown synchronously, before any task exists, is caught too" {
            let op (_: int) : Task<int> = raise (ArgumentException "sync")
            Expect.equal (ReturnsTask.tryCatchWith (fun e -> e.Message) op 1 |> await) (Failure [ "sync" ]) "mapped"
        }

        test "tryCatchWith maps the exception to any message type" {
            let op (_: string) : Task<int> = task { return failwith "bad" }
            Expect.equal (ReturnsTask.tryCatchWith (fun e -> $"E:{e.Message}") op "x" |> await) (Failure [ "E:bad" ]) "mapped"
        }

        test "a cancellation is NOT turned into a Failure: the task is cancelled" {
            use cts = new CancellationTokenSource()
            cts.Cancel()
            let op (_: int) : Task<int> = Task.FromCanceled<int> cts.Token
            Expect.isTrue (awaitFault (ReturnsTask.tryCatch op 1) :? OperationCanceledException) "still cancelled"
        }

        test "it composes with the traversals: every failing item reports, in input order" {
            let op (x: int) : Task<int> = task { return (if x % 2 = 0 then failwith $"e{x}" else x) }
            let r = ReturnsTask.traverseArrayParallel 4 CancellationToken.None (ReturnsTask.tryCatchWith (fun e -> e.Message) op) [| 1 .. 6 |] |> await
            Expect.equal r (Failure [ "e2"; "e4"; "e6" ]) "accumulated, ordered"
        }

        test "null arguments are rejected immediately" {
            Expect.throwsT<ArgumentNullException> (fun () -> ReturnsTask.tryCatchWith (Unchecked.defaultof<exn -> string>) (fun (x: int) -> Task.FromResult x) 1 |> ignore) "null mapError"
            Expect.throwsT<ArgumentNullException> (fun () -> ReturnsTask.tryCatch (Unchecked.defaultof<int -> Task<int>>) 1 |> ignore) "null operation"
        }
    ]

/// <summary>withTimeout and retry.</summary>
let returnsTaskTimeoutRetryTests =
    let ct = CancellationToken.None
    let policy attempts =
        { MaxAttempts = attempts; BaseDelay = TimeSpan.FromMilliseconds 1.; MaxDelay = TimeSpan.FromMilliseconds 4.; Jitter = true }
    /// Fails the first `failures` calls, then succeeds with the number of the call.
    let flaky (failures: int) (calls: int array) (_: int) (_: CancellationToken) : Task<Returns<int,string>> =
        let n = Interlocked.Increment(&calls.[0])
        Task.FromResult (if n <= failures then Returns.fail $"e{n}" else Returns.ok n)
    let slow (_: int) (token: CancellationToken) : Task<Returns<int,string>> =
        task {
            do! Task.Delay(TimeSpan.FromSeconds 30., token)
            return Returns.ok 1
        }
    let onTimeout (x: int) = $"timeout {x}"
    testList "ReturnsTask - withTimeout and retry" [
        test "withTimeout turns a cooperative operation that overruns into a Failure" {
            let r = ReturnsTask.withTimeout (TimeSpan.FromMilliseconds 50.) onTimeout slow 7 ct |> await
            Expect.equal r (Failure [ "timeout 7" ]) "timed out"
        }

        test "withTimeout returns the operation's own result when it finishes in time, or when it ignores the token" {
            let fast (x: int) (_: CancellationToken) : Task<Returns<int,string>> = Task.FromResult (Returns.warn "w" x)
            Expect.equal (ReturnsTask.withTimeout (TimeSpan.FromSeconds 30.) onTimeout fast 3 ct |> await) (Success (3, [ "w" ])) "in time"
            let deaf (x: int) (_: CancellationToken) : Task<Returns<int,string>> =
                task {
                    do! Task.Delay 100
                    return Returns.ok x
                }
            Expect.equal (ReturnsTask.withTimeout (TimeSpan.FromMilliseconds 10.) onTimeout deaf 4 ct |> await) (Success (4, [])) "ignores the token"
        }

        test "withTimeout: a cancellation by the caller is not reported as a timeout" {
            use cts = new CancellationTokenSource()
            let t = ReturnsTask.withTimeout (TimeSpan.FromSeconds 20.) onTimeout slow 1 cts.Token
            cts.CancelAfter 50
            Expect.isTrue (awaitFault t :? OperationCanceledException) "cancelled"
        }

        test "withTimeout composes with the cancellable traversals" {
            let op (x: int) (token: CancellationToken) = if x = 2 then slow x token else Task.FromResult (Returns.ok x)
            let guarded = ReturnsTask.withTimeout (TimeSpan.FromMilliseconds 100.) onTimeout op
            let r = ReturnsTask.traverseArrayParallelCancellable 4 ct guarded [| 1; 2; 3 |] |> await
            Expect.equal r (Failure [ "timeout 2" ]) "only the slow item"
        }

        test "retry stops at the first Success" {
            let calls = [| 0 |]
            Expect.equal (ReturnsTask.retry (policy 5) (fun _ -> true) (flaky 2 calls) 0 ct |> await) (Success (3, [])) "third call"
            Expect.equal calls.[0] 3 "three calls"
        }

        test "retry returns the last Failure when the attempts are used up" {
            let calls = [| 0 |]
            Expect.equal (ReturnsTask.retry (policy 3) (fun _ -> true) (flaky 10 calls) 0 ct |> await) (Failure [ "e3" ]) "last only"
            Expect.equal calls.[0] 3 "three calls"
        }

        test "retry does not repeat when shouldRetry says no, or with a single attempt" {
            let calls = [| 0 |]
            Expect.equal (ReturnsTask.retry (policy 5) (fun _ -> false) (flaky 10 calls) 0 ct |> await) (Failure [ "e1" ]) "refused"
            Expect.equal (ReturnsTask.retry (policy 1) (fun _ -> true) (flaky 10 calls) 0 ct |> await) (Failure [ "e2" ]) "one attempt"
            Expect.equal calls.[0] 2 "one call each"
        }

        test "retry: cancelling during the pause stops it" {
            use cts = new CancellationTokenSource()
            let calls = [| 0 |]
            let longPause = { MaxAttempts = 3; BaseDelay = TimeSpan.FromSeconds 30.; MaxDelay = TimeSpan.FromSeconds 30.; Jitter = false }
            let t = ReturnsTask.retry longPause (fun _ -> true) (flaky 10 calls) 0 cts.Token
            cts.CancelAfter 50
            Expect.isTrue (awaitFault t :? OperationCanceledException) "cancelled"
            Expect.equal calls.[0] 1 "no second call"
        }

        test "invalid arguments are rejected immediately" {
            Expect.throwsT<ArgumentException> (fun () -> ReturnsTask.withTimeout TimeSpan.Zero onTimeout slow 1 ct |> ignore) "zero timeout"
            Expect.throwsT<ArgumentException> (fun () -> ReturnsTask.retry (policy 0) (fun _ -> true) slow 1 ct |> ignore) "no attempts"
            Expect.throwsT<ArgumentException> (fun () -> ReturnsTask.retry { policy 2 with BaseDelay = TimeSpan.FromMilliseconds -5. } (fun _ -> true) slow 1 ct |> ignore) "negative delay"
        }
    ]
