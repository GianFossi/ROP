// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Asynchronous support for Returns (ReturnsTask and returnsTask { }): traversals, cancellation, timeout and retry.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Cancellable parallel traversals.
// 08/12/2026: tryCatch and tryCatchWith.
// 08/12/2026: withTimeout and retry.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Completed the XML documentation (summary, parameters and return value).
// 09/12/2026: Loops build their lists in order with ListCollector: no reversed copy, faster when there are no messages.
// 09/12/2026: retry with a zero base delay no longer fails from the 1026th attempt.
// 27/12/2026: 3.0.2: bind continues on the thread pool when the stack runs short; exceptions of cancellation callbacks are ignored in fail-fast traversals.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

namespace ROP

open System
open Microsoft.FSharp.Core.CompilerServices
open System.Runtime.ExceptionServices
open System.Threading
open System.Threading.Tasks

/// <summary>How <c>ReturnsTask.retry</c> repeats a failed operation.</summary>
type RetryPolicy =
    {
        /// <summary>
        /// Total number of attempts, the first one included (at least 1).
        /// </summary>
        MaxAttempts: int
        /// <summary>
        /// Pause before the second attempt; it doubles at every following attempt.
        /// </summary>
        BaseDelay: TimeSpan
        /// <summary>
        /// Upper limit of a pause.
        /// </summary>
        MaxDelay: TimeSpan
        /// <summary>
        /// When true each pause is a random value between half of it and all of it.
        /// </summary>
        Jitter: bool
    }

/// <summary>
/// Operations on <c>Task&lt;Returns&lt;'T,'M&gt;&gt;</c>: the asynchronous counterpart of the <c>Returns</c> module.
/// Every function has the SAME semantics as its synchronous namesake (same value, same warnings in the same order,
/// same errors); only the way the work is scheduled differs.
/// </summary>
/// <remarks>
/// <para><b>Exceptions are not failures.</b> An exception thrown by a user function faults the returned <c>Task</c>
/// (it is not turned into a <c>Failure</c>); use <c>ReturnsTask.tryCatch</c> / <c>tryCatchWith</c>, <c>try ... with</c> inside
/// <c>returnsTask { }</c>, or <c>Returns.tryCatch</c> if you want it as a Failure.</para>
/// <para><b>Order is by input index, never by completion time.</b> That holds for the parallel traversals too.</para>
/// </remarks>
[<RequireQualifiedAccess>]
module ReturnsTask =

    /// <summary>Wraps an existing <c>Returns</c> into a completed task.</summary>
    /// <param name="returns">The value to wrap.</param>
    /// <returns>A task already completed with <paramref name="returns"/>.</returns>
    let ofReturns (returns: Returns<'TSuccess,'TMessage>) : Task<Returns<'TSuccess,'TMessage>> =
        Task.FromResult returns

    /// <summary>Turns the result of a task into a warning-free Success (an exception still faults the task).</summary>
    /// <param name="source">The task producing a plain value.</param>
    /// <returns>A task of a Success of the value.</returns>
    let ofTask (source: Task<'TSuccess>) : Task<Returns<'TSuccess,'TMessage>> =
        task { let! x = source in return Returns.ok x }

    /// <summary>Checks that a function given to a traversal or to <c>bind</c> returned a task: a <c>null</c> would otherwise surface as a
    /// <c>TaskCanceledException</c> or a <c>NullReferenceException</c>, with no hint of the cause.</summary>
    /// <param name="caller">The name of the function that received the user function, for the message.</param>
    /// <param name="task">The task the user function returned.</param>
    /// <returns>The same task.</returns>
    let private taskOrFail (caller: string) (task: Task<'T>) : Task<'T> =
        if isNull (box task) then raise (InvalidOperationException(sprintf "The function passed to %s returned null instead of a Task" caller))
        else task

    /// <summary>Asynchronous <c>Returns.bind</c>: the continuation runs only if the first step is a Success; its warnings are merged exactly as <c>Returns.bind</c> does.</summary>
    /// <param name="switchFunction">The asynchronous next step.</param>
    /// <param name="source">The task of the first step.</param>
    /// <returns>A task of the bound result. When steps that all complete synchronously nest deeply (recursive <c>return!</c>) and the stack runs short, the chain continues on a thread-pool thread instead of overflowing the stack.</returns>
    let bind (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (source: Task<Returns<'TSuccess1,'TMessage>>) : Task<Returns<'TSuccess2,'TMessage>> =
        task {
            let! r = source
            match r with
            | Failed (first, rest) -> return Failed (first, rest)
            | Succeeded (x, _) ->
                // Steps that complete synchronously nest on the call stack: when it runs short, continue on a
                // thread-pool thread with a fresh stack instead of overflowing it (a recursive `return!` then just works).
                if not (System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) then
                    do! Task.Yield()
                let! next = taskOrFail "bind" (switchFunction x)
                // `bind` itself does the message merging, so the ordering rule cannot drift from the synchronous one.
                return Returns.bind (fun _ -> next) r
        }

    /// <summary>Asynchronous <c>Returns.map</c>.</summary>
    /// <param name="mapping">The function applied to the Success value.</param>
    /// <param name="source">The task of the input.</param>
    /// <returns>A task of the mapped result.</returns>
    let map (mapping: 'TSuccess1 -> 'TSuccess2) (source: Task<Returns<'TSuccess1,'TMessage>>) : Task<Returns<'TSuccess2,'TMessage>> =
        task {
            let! r = source
            return Returns.map mapping r
        }

    /// <summary>Asynchronous <c>Returns.map2</c> with both branches running CONCURRENTLY (the tasks are already started when passed in); errors of both are accumulated.</summary>
    /// <param name="mapping">The function applied to both Success values.</param>
    /// <param name="source1">The first branch.</param>
    /// <param name="source2">The second branch.</param>
    /// <returns>A task of the combined result.</returns>
    let map2 (mapping: 'TSuccess1 -> 'TSuccess2 -> 'TSuccess3) (source1: Task<Returns<'TSuccess1,'TMessage>>) (source2: Task<Returns<'TSuccess2,'TMessage>>) : Task<Returns<'TSuccess3,'TMessage>> =
        task {
            // Both are awaited even if one faults, so no exception is left unobserved.
            do! Task.WhenAll(source1 :> Task, source2 :> Task)
            return Returns.map2 mapping source1.Result source2.Result
        }

    /// <summary>
    /// Runs an asynchronous function and turns an exception it throws (synchronously or inside the task) into a <c>Failure</c>
    /// holding <paramref name="mapError"/> of that exception: the asynchronous counterpart of <c>Returns.tryCatch</c>, for the
    /// boundary with I/O (<c>HttpClient</c>, a database, a file).
    /// </summary>
    /// <remarks><see cref="OperationCanceledException"/> is NOT turned into a Failure: a cancellation is a decision of the caller, not
    /// an error of the operation, so it keeps faulting the task. Catch it yourself if you want it as a value.</remarks>
    /// <param name="mapError">Converts the exception into the error message type (for example <c>string</c> via <c>fun e -&gt; e.Message</c>).</param>
    /// <param name="operation">The asynchronous function to run.</param>
    /// <param name="input">Its argument.</param>
    /// <returns>A task of a Success of the result, or of a Failure with the mapped exception.</returns>
    let tryCatchWith (mapError: exn -> 'TMessage) (operation: 'TInput -> Task<'TSuccess>) (input: 'TInput) : Task<Returns<'TSuccess,'TMessage>> =
        if isNull (box mapError) then nullArg (nameof mapError)
        if isNull (box operation) then nullArg (nameof operation)
        task {
            try
                let! value = operation input
                return Returns.ok value
            with e when not (e :? OperationCanceledException) ->
                return Returns.fail (mapError e)
        }

    /// <summary>Like <see cref="tryCatchWith"/>, keeping the exception itself as the error (the asynchronous <c>Returns.tryCatch</c>).</summary>
    /// <param name="operation">The asynchronous function to run.</param>
    /// <param name="input">Its argument.</param>
    /// <returns>A task of a Success of the result, or of a Failure with the exception.</returns>
    let tryCatch (operation: 'TInput -> Task<'TSuccess>) (input: 'TInput) : Task<Returns<'TSuccess,exn>> =
        tryCatchWith id operation input

    // ---------------------------------------------------------------------------------------------------- //
    // Timeout and retry
    // ---------------------------------------------------------------------------------------------------- //

    // Task.Delay and CancelAfter accept at most Int32.MaxValue milliseconds.
    /// <summary>Whether a delay is non-negative and accepted by Task.Delay and CancelAfter.</summary>
    /// <param name="delay">The delay to check.</param>
    /// <returns>True when usable.</returns>
    let private isValidDelay (delay: TimeSpan) =
        delay >= TimeSpan.Zero && delay.TotalMilliseconds <= float Int32.MaxValue

    /// <summary>
    /// Gives each call of <paramref name="operation"/> a time limit. The operation receives a token that is cancelled when
    /// the time is up (or when the caller cancels); if it then stops with <c>OperationCanceledException</c>, the result is a
    /// <c>Failure</c> holding <paramref name="onTimeout"/> of the input. The shape composes with the <c>...Cancellable</c>
    /// traversals: <c>traverseArrayParallelCancellable 8 ct (withTimeout limit onTimeout fetch) ids</c>.
    /// </summary>
    /// <remarks>The timeout is COOPERATIVE: the operation must pass the token to its I/O calls. An operation that ignores it
    /// runs to completion and its own result is returned, so nothing is ever left running behind the caller's back.
    /// A cancellation by the caller is not a timeout: it still raises <c>OperationCanceledException</c>.</remarks>
    /// <param name="timeout">The time limit of one call (more than zero).</param>
    /// <param name="onTimeout">Builds the error message of a timed-out call.</param>
    /// <param name="operation">The asynchronous operation, given its input and token.</param>
    /// <param name="input">The argument of the operation.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>A task of the operation's result, or of a Failure when the time is up.</returns>
    let withTimeout (timeout: TimeSpan) (onTimeout: 'TInput -> 'TMessage) (operation: 'TInput -> CancellationToken -> Task<Returns<'TSuccess,'TMessage>>) (input: 'TInput) (cancellationToken: CancellationToken) : Task<Returns<'TSuccess,'TMessage>> =
        if isNull (box onTimeout) then nullArg (nameof onTimeout)
        if isNull (box operation) then nullArg (nameof operation)
        if timeout = TimeSpan.Zero || not (isValidDelay timeout) then invalidArg (nameof timeout) "must be more than zero and at most Int32.MaxValue milliseconds"
        task {
            cancellationToken.ThrowIfCancellationRequested()
            use source = CancellationTokenSource.CreateLinkedTokenSource cancellationToken
            source.CancelAfter timeout
            try
                return! operation input source.Token
            with :? OperationCanceledException when source.IsCancellationRequested && not cancellationToken.IsCancellationRequested ->
                return Returns.fail (onTimeout input)
        }

    // The pause before attempt `attempt + 1`: BaseDelay * 2^(attempt - 1), capped at MaxDelay. With jitter, a random value
    // between half of it and all of it, so that many callers failing together do not retry together.
    /// <summary>Computes the pause before the next attempt (exponential, capped, optionally jittered).</summary>
    /// <param name="policy">The retry policy.</param>
    /// <param name="attempt">Number of the attempt just failed, from 1.</param>
    /// <returns>The pause.</returns>
    let private backoff (policy: RetryPolicy) (attempt: int) =
        // A zero base delay is handled apart: from attempt 1025 the power is infinite, and zero times infinity is NaN.
        let full =
            if policy.BaseDelay = TimeSpan.Zero then 0.0
            else min policy.MaxDelay.TotalMilliseconds (policy.BaseDelay.TotalMilliseconds * Math.Pow(2.0, float (attempt - 1)))
        let milliseconds = if policy.Jitter then full * (0.5 + Random.Shared.NextDouble() * 0.5) else full
        TimeSpan.FromMilliseconds milliseconds

    /// <summary>
    /// Runs <paramref name="operation"/> again while it returns a <c>Failure</c> that <paramref name="shouldRetry"/> accepts,
    /// up to <c>policy.MaxAttempts</c> attempts, pausing between them with exponential backoff (no thread is blocked).
    /// </summary>
    /// <remarks>
    /// <para>The result is that of the LAST attempt, unchanged: messages of the earlier attempts are not accumulated.</para>
    /// <para>Exceptions are not retried (they fault the task): turn them into failures first, with <see cref="tryCatchWith"/>.
    /// Cancelling the token during a pause raises <c>OperationCanceledException</c>.</para>
    /// <para>Only retry operations that are safe to repeat.</para>
    /// </remarks>
    /// <param name="policy">Number of attempts and pauses (see <c>RetryPolicy</c>).</param>
    /// <param name="shouldRetry">Whether the errors of a Failure are worth another attempt.</param>
    /// <param name="operation">The asynchronous operation, given its input and token.</param>
    /// <param name="input">The argument of the operation.</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <returns>A task of the first Success, or of the last Failure.</returns>
    let retry (policy: RetryPolicy) (shouldRetry: 'TMessage list -> bool) (operation: 'TInput -> CancellationToken -> Task<Returns<'TSuccess,'TMessage>>) (input: 'TInput) (cancellationToken: CancellationToken) : Task<Returns<'TSuccess,'TMessage>> =
        if isNull (box policy) then nullArg (nameof policy)
        if isNull (box shouldRetry) then nullArg (nameof shouldRetry)
        if isNull (box operation) then nullArg (nameof operation)
        if policy.MaxAttempts < 1 then invalidArg (nameof policy) "MaxAttempts must be at least 1"
        if not (isValidDelay policy.BaseDelay && isValidDelay policy.MaxDelay) then
            invalidArg (nameof policy) "delays must be between zero and Int32.MaxValue milliseconds"
        task {
            cancellationToken.ThrowIfCancellationRequested()
            let! first = operation input cancellationToken
            let mutable result = first
            let mutable attempt = 1
            let mutable again = true
            while again do
                match result with
                | Failure errors when attempt < policy.MaxAttempts && shouldRetry errors ->
                    do! Task.Delay(backoff policy attempt, cancellationToken)
                    let! next = operation input cancellationToken
                    result <- next
                    attempt <- attempt + 1
                | _ -> again <- false
            return result
        }

    // ---------------------------------------------------------------------------------------------------- //
    // Traversals
    // ---------------------------------------------------------------------------------------------------- //

    /// <summary>Raises ArgumentNullException when the function or the input collection is null.</summary>
    /// <param name="name">Parameter name of the function.</param>
    /// <param name="f">The function, boxed.</param>
    /// <param name="inputs">The collection, boxed.</param>
    /// <returns>Unit.</returns>
    let private checkArgs (name: string) (f: obj) (inputs: obj) =
        if isNull f then nullArg name
        if isNull inputs then nullArg "inputs"

    /// <summary>
    /// Sequential asynchronous traversal: items are processed one after the other and ALL failures are accumulated, like
    /// <c>Returns.traverseArray</c>.
    /// </summary>
    /// <param name="switchFunction">The asynchronous function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of a Success of the values, or of a Failure with every error in order.</returns>
    let traverseArray (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task {
            let results = ResizeArray<Returns<'TSuccess2,'TMessage>>(inputs.Length)
            for x in inputs do
                let! r = taskOrFail "traverseArray" (switchFunction x)
                results.Add r
            return Returns.traverseArray id (results.ToArray())
        }

    /// <summary>
    /// Sequential asynchronous traversal that stops at the first Failure (later items are not visited), like
    /// <c>Returns.traverseArrayFailFast</c>.
    /// </summary>
    /// <param name="switchFunction">The asynchronous function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of a Success of the values, or of the first Failure with the warnings collected before it.</returns>
    let traverseArrayFailFast (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task {
            let results = ResizeArray<Returns<'TSuccess2,'TMessage>>(inputs.Length)
            let mutable i = 0
            let mutable failed = false
            while not failed && i < inputs.Length do
                let! r = taskOrFail "traverseArrayFailFast" (switchFunction inputs.[i])
                results.Add r
                match r with
                | Failed _ -> failed <- true
                | Succeeded _ -> ()
                i <- i + 1
            return Returns.traverseArrayFailFast id (results.ToArray())
        }

    // Lowers the "stop index" to i (never raises it). Items above it that have not started are skipped.
    /// <summary>Atomically lowers the stop index (never raises it).</summary>
    /// <param name="stopAt">One-cell array holding the stop index.</param>
    /// <param name="i">Candidate index.</param>
    /// <returns>Unit.</returns>
    let rec private lowerTo (stopAt: int array) (i: int) =
        let current = Volatile.Read(&stopAt.[0])
        if i < current && Interlocked.CompareExchange(&stopAt.[0], i, current) <> current then lowerTo stopAt i

    /// <summary>Reads the current stop index with a volatile read.</summary>
    /// <param name="stopAt">One-cell array holding the stop index.</param>
    /// <returns>The stop index.</returns>
    let private readStop (stopAt: int array) = Volatile.Read(&stopAt.[0])

    // Bounded-parallel engine. Starts items in index order, at most `maxDegreeOfParallelism` at a time, each on the
    // thread pool. After a failure (fail-fast) or an exception at index i, items above i that have not started are
    // skipped AND the token of every running item above i is cancelled (each item has its own linked token, so the
    // items below i, which still decide the result, are never cancelled); every item below i always runs, so "the
    // first failure by index" is deterministic.
    /// <summary>Shared engine of the bounded-parallel asynchronous traversals.</summary>
    /// <param name="failFast">True to stop at the first failure by index.</param>
    /// <param name="maxDegreeOfParallelism">Items running at once (at least 1).</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="switchFunction">Operation applied to each item, given its own token.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of the combined result, in input order.</returns>
    let private traverseParallelCore (failFast: bool) (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> CancellationToken -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        if maxDegreeOfParallelism < 1 then invalidArg (nameof maxDegreeOfParallelism) "must be at least 1"
        task {
            cancellationToken.ThrowIfCancellationRequested()
            let n = inputs.Length
            let results : Returns<'TSuccess2,'TMessage> array = Array.zeroCreate n
            let errors : exn array = Array.zeroCreate n
            let stopAt = [| Int32.MaxValue |]
            let sources : CancellationTokenSource array = Array.zeroCreate n
            let started = ResizeArray<Task>(n)
            use gate = new SemaphoreSlim(maxDegreeOfParallelism)
            // Registers the item's token source; if a stop index below it is already set, cancels it at once.
            let register (i: int) (source: CancellationTokenSource) =
                lock sources (fun () ->
                    sources.[i] <- source
                    if i > readStop stopAt then source.Cancel())
            // Cancels the running items above i (called after the stop index has been lowered to i).
            let cancelAbove (i: int) =
                lock sources (fun () ->
                    for j in i + 1 .. n - 1 do
                        if not (isNull sources.[j]) then (try sources.[j].Cancel() with :? AggregateException -> ()))
            let stopAtIndex (i: int) =
                lowerTo stopAt i
                cancelAbove (readStop stopAt)
            let work (i: int) (source: CancellationTokenSource) : Task =
                task {
                    try
                        try
                            let token = source.Token
                            // Task.Run so that even a synchronous-heavy function runs on the pool, in parallel.
                            let! r = Task.Run<Returns<'TSuccess2,'TMessage>>(Func<Task<Returns<'TSuccess2,'TMessage>>>(fun () -> taskOrFail "the parallel traversal" (switchFunction inputs.[i] token)), token)
                            results.[i] <- r
                            match r with
                            | Failed _ when failFast -> stopAtIndex i
                            | _ -> ()
                        with e ->
                            errors.[i] <- e
                            stopAtIndex i
                    finally
                        gate.Release() |> ignore
                } :> Task
            let loopError : exn ref = ref null
            try
                for i in 0 .. n - 1 do
                    do! gate.WaitAsync cancellationToken
                    if i > readStop stopAt then gate.Release() |> ignore
                    else
                        let source = CancellationTokenSource.CreateLinkedTokenSource cancellationToken
                        register i source
                        started.Add (work i source)
            with e -> loopError.Value <- e
            // Every started item is awaited before anything is returned or thrown: nothing keeps running behind the caller's back.
            do! Task.WhenAll(started) // exceptions of the items were captured per index, so this does not throw
            for source in sources do
                if not (isNull source) then source.Dispose()
            // Resolve in INPUT order: the first exception, or (fail-fast) the first Failure, decides.
            let mutable stop = -1
            let mutable i = 0
            while stop < 0 && i < n do
                if not (isNull errors.[i]) then
                    ExceptionDispatchInfo.Capture(errors.[i]).Throw()
                elif isNull (box results.[i]) then
                    // Not run: only possible above a stop index, or because the caller cancelled in the loop.
                    stop <- i
                else
                    match results.[i] with
                    | Failed _ when failFast -> stop <- i
                    | _ -> ()
                i <- i + 1
            if not (isNull loopError.Value) && (stop < 0 || isNull (box results.[stop])) then
                ExceptionDispatchInfo.Capture(loopError.Value).Throw()
            let effective = if stop >= 0 then Array.sub results 0 (stop + 1) else results
            return
                if failFast then Returns.traverseArrayFailFast id effective
                else Returns.traverseArray id effective
        }

    /// <summary>
    /// Bounded-parallel asynchronous traversal accumulating ALL failures: at most <paramref name="maxDegreeOfParallelism"/>
    /// items run at once. Same result as <see cref="traverseArray"/> (messages in input order), and an exception from
    /// the function is the one of the LOWEST index.
    /// </summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">Stops starting new items; the call raises <c>OperationCanceledException</c> after the running ones finish.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of a Success of the values, or of a Failure with every error in order.</returns>
    let traverseArrayParallel (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        traverseParallelCore false maxDegreeOfParallelism cancellationToken (fun x _ -> switchFunction x) inputs

    /// <summary>
    /// Bounded-parallel asynchronous traversal that stops at the first Failure BY INDEX (not by completion time):
    /// items above it that have not started are not run, and the result equals <see cref="traverseArrayFailFast"/>.
    /// </summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">Stops starting new items.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of a Success of the values, or of the first Failure with the warnings collected before it.</returns>
    let traverseArrayParallelFailFast (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        traverseParallelCore true maxDegreeOfParallelism cancellationToken (fun x _ -> switchFunction x) inputs

    /// <summary>
    /// Like <see cref="traverseArrayParallel"/>, but the function receives a <c>CancellationToken</c> that is cancelled when its
    /// result can no longer matter: the caller cancelled, or an item with a LOWER index has raised an exception. Pass the token
    /// to the I/O calls (<c>HttpClient</c>, database, <c>Task.Delay</c>, ...) so they stop early. Items below the deciding index
    /// are never cancelled, so the result stays deterministic.
    /// </summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">The caller's token; it is linked to each item's token.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item, given its token.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <see cref="traverseArrayParallel"/>.</returns>
    let traverseArrayParallelCancellable (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> CancellationToken -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        traverseParallelCore false maxDegreeOfParallelism cancellationToken switchFunction inputs

    /// <summary>
    /// Like <see cref="traverseArrayParallelFailFast"/>, but the function receives a <c>CancellationToken</c> that is cancelled as
    /// soon as an item with a LOWER index fails (or raises), so the residual work of the items above it is interrupted instead of
    /// running to completion. Items below the deciding index are never cancelled, so the result equals <see cref="traverseArrayFailFast"/>.
    /// </summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">The caller's token; it is linked to each item's token.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item, given its token.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <see cref="traverseArrayParallelFailFast"/>.</returns>
    let traverseArrayParallelCancellableFailFast (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> CancellationToken -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 array) : Task<Returns<'TSuccess2 array,'TMessage>> =
        traverseParallelCore true maxDegreeOfParallelism cancellationToken switchFunction inputs

    /// <summary>List version of <see cref="traverseArrayParallelCancellable"/>.</summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item, given its token.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <c>Returns.traverseList</c>.</returns>
    let traverseListParallelCancellable (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> CancellationToken -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArrayParallelCancellable maxDegreeOfParallelism cancellationToken switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

    /// <summary>List version of <see cref="traverseArrayParallelCancellableFailFast"/>.</summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">The caller's token.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item, given its token.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <c>Returns.traverseListFailFast</c>.</returns>
    let traverseListParallelCancellableFailFast (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> CancellationToken -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArrayParallelCancellableFailFast maxDegreeOfParallelism cancellationToken switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

    /// <summary>List version of <see cref="traverseArray"/>.</summary>
    /// <param name="switchFunction">The asynchronous function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of the same result as <c>Returns.traverseList</c>.</returns>
    let traverseList (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArray switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

    /// <summary>List version of <see cref="traverseArrayFailFast"/>.</summary>
    /// <param name="switchFunction">The asynchronous function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of the same result as <c>Returns.traverseListFailFast</c>.</returns>
    let traverseListFailFast (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArrayFailFast switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

    /// <summary>List version of <see cref="traverseArrayParallel"/>.</summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">Stops starting new items.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of the same result as <c>Returns.traverseList</c>.</returns>
    let traverseListParallel (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArrayParallel maxDegreeOfParallelism cancellationToken switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

    /// <summary>List version of <see cref="traverseArrayParallelFailFast"/>.</summary>
    /// <param name="maxDegreeOfParallelism">How many items may run at the same time (at least 1).</param>
    /// <param name="cancellationToken">Stops starting new items.</param>
    /// <param name="switchFunction">The asynchronous, thread-safe function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A task of the same result as <c>Returns.traverseListFailFast</c>.</returns>
    let traverseListParallelFailFast (maxDegreeOfParallelism: int) (cancellationToken: CancellationToken) (switchFunction: 'TSuccess1 -> Task<Returns<'TSuccess2,'TMessage>>) (inputs: 'TSuccess1 list) : Task<Returns<'TSuccess2 list,'TMessage>> =
        checkArgs "switchFunction" (box switchFunction) (box inputs)
        task { let! r = traverseArrayParallelFailFast maxDegreeOfParallelism cancellationToken switchFunction (List.toArray inputs) in return Returns.map List.ofArray r }

// ****************************************************************************************************** //

/// <summary>
/// The <c>returnsTask { ... }</c> computation expression: the asynchronous version of <c>returns { ... }</c>, over
/// <c>Task&lt;Returns&lt;'T,'M&gt;&gt;</c>. <c>let!</c> binds a <c>Returns</c> or a <c>Task&lt;Returns&gt;</c>
/// sequentially (stopping at the first Failure, same warning order as <c>returns { }</c>); <c>and!</c> runs the
/// branches CONCURRENTLY and accumulates the errors of all of them; <c>for</c> and <c>while</c> loops are supported.
/// </summary>
/// <remarks>The body runs when the builder's task is created (like <c>task { }</c>). Exceptions fault the task; use
/// <c>try ... with</c> in the block to handle them.</remarks>
type ReturnsTaskBuilder() =

    /// <summary>Normalizes a plain <c>Returns</c> used in <c>let!</c> / <c>and!</c> into a completed task.</summary>
    /// <param name="returns">The value.</param>
    /// <returns>A completed task of <paramref name="returns"/>.</returns>
    member _.Source(returns: Returns<'T,'M>) : Task<Returns<'T,'M>> = Task.FromResult returns

    /// <summary>Identity hook for a task of <c>Returns</c> used in <c>let!</c> / <c>and!</c>.</summary>
    /// <param name="source">The task.</param>
    /// <returns><paramref name="source"/>, unchanged.</returns>
    member _.Source(source: Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> = source

    /// <summary>Lets <c>do! someTask</c> / <c>let! () = someTask</c> await a plain (non-generic) <c>Task</c>, e.g. <c>Task.Delay</c>; an exception faults the block.</summary>
    /// <param name="source">The task to await.</param>
    /// <returns>A task of a warning-free Success of unit.</returns>
    member _.Source(source: Task) : Task<Returns<unit,'M>> =
        task {
            do! source
            return Returns.ok ()
        }

    /// <summary>Identity hook for the sequence of a <c>for</c> loop.</summary>
    /// <param name="source">The sequence.</param>
    /// <returns><paramref name="source"/>, unchanged.</returns>
    member _.Source(source: seq<'T>) : seq<'T> = source

    /// <summary>Implements <c>let! x = m in ...</c>: sequential, short-circuiting.</summary>
    /// <param name="m">The task being bound.</param>
    /// <param name="f">The continuation.</param>
    /// <returns><c>ReturnsTask.bind f m</c>.</returns>
    member _.Bind(m: Task<Returns<'T,'M>>, f: 'T -> Task<Returns<'U,'M>>) : Task<Returns<'U,'M>> = ReturnsTask.bind f m

    /// <summary>Implements <c>let! x = m in return f x</c>.</summary>
    /// <param name="m">The task being bound.</param>
    /// <param name="f">The mapping function.</param>
    /// <returns><c>ReturnsTask.map f m</c>.</returns>
    member _.BindReturn(m: Task<Returns<'T,'M>>, f: 'T -> 'R) : Task<Returns<'R,'M>> = ReturnsTask.map f m

    /// <summary>Implements <c>and!</c>: both tasks run concurrently; errors of every failing branch are accumulated, warnings merged in order.</summary>
    /// <param name="t1">The first branch.</param>
    /// <param name="t2">The second branch.</param>
    /// <returns>The tupled result.</returns>
    member _.MergeSources(t1: Task<Returns<'T1,'M>>, t2: Task<Returns<'T2,'M>>) : Task<Returns<'T1 * 'T2,'M>> =
        ReturnsTask.map2 (fun a b -> (a, b)) t1 t2

    /// <summary>Implements <c>return x</c>.</summary>
    /// <param name="x">The value.</param>
    /// <returns>A completed task of a warning-free Success.</returns>
    member _.Return(x: 'T) : Task<Returns<'T,'M>> = Task.FromResult (Returns.ok x)

    /// <summary>Implements <c>return! m</c> for a <c>Returns</c>.</summary>
    /// <param name="x">The value.</param>
    /// <returns>A completed task of <paramref name="x"/>.</returns>
    member _.ReturnFrom(x: Returns<'T,'M>) : Task<Returns<'T,'M>> = Task.FromResult x

    /// <summary>Implements <c>return! m</c> for a <c>Task&lt;Returns&gt;</c>.</summary>
    /// <param name="x">The task.</param>
    /// <returns><paramref name="x"/>, unchanged.</returns>
    member _.ReturnFrom(x: Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> = x

    /// <summary>The empty block: a warning-free Success of unit.</summary>
    /// <returns>A completed task.</returns>
    member _.Zero() : Task<Returns<unit,'M>> = Task.FromResult (Returns.ok ())

    /// <summary>Sequencing of two statements: the second runs only if the first succeeded.</summary>
    /// <param name="a">The first statement.</param>
    /// <param name="b">The delayed second statement.</param>
    /// <returns><c>ReturnsTask.bind b a</c>.</returns>
    member _.Combine(a: Task<Returns<unit,'M>>, b: unit -> Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> =
        ReturnsTask.bind (fun () -> b ()) a

    /// <summary>Delays the body until the block is run.</summary>
    /// <param name="f">The thunk.</param>
    /// <returns><paramref name="f"/>, unchanged.</returns>
    member _.Delay(f: unit -> Task<Returns<'T,'M>>) : unit -> Task<Returns<'T,'M>> = f

    /// <summary>Runs the delayed body; an exception thrown synchronously by it faults the returned task instead of escaping.</summary>
    /// <param name="f">The thunk.</param>
    /// <returns>The task of the block.</returns>
    member _.Run(f: unit -> Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> = task { return! f () }

    /// <summary>Implements <c>try ... with ...</c>.</summary>
    /// <param name="body">The protected block.</param>
    /// <param name="handler">The handler, invoked on an exception.</param>
    /// <returns>The result of the body or of the handler.</returns>
    member _.TryWith(body: unit -> Task<Returns<'T,'M>>, handler: exn -> Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> =
        task {
            try return! body ()
            with e -> return! handler e
        }

    /// <summary>Implements <c>try ... finally ...</c>.</summary>
    /// <param name="body">The protected block.</param>
    /// <param name="compensation">The cleanup, always run.</param>
    /// <returns>The result of the body.</returns>
    member _.TryFinally(body: unit -> Task<Returns<'T,'M>>, compensation: unit -> unit) : Task<Returns<'T,'M>> =
        task {
            try return! body ()
            finally compensation ()
        }

    /// <summary>Implements <c>use d = ... in ...</c> (a null resource is tolerated).</summary>
    /// <param name="d">The resource.</param>
    /// <param name="body">The block using it.</param>
    /// <returns>The result of the body; the resource is disposed afterwards.</returns>
    member x.Using(d: 'D when 'D :> IDisposable, body: 'D -> Task<Returns<'T,'M>>) : Task<Returns<'T,'M>> =
        x.TryFinally((fun () -> body d), fun () -> if not (isNull (box d)) then d.Dispose())

    /// <summary>Implements <c>while guard do body</c>: warnings of every iteration collected in order; the first Failure stops the loop and carries the warnings collected so far before its errors (as in <c>returns { }</c>).</summary>
    /// <param name="guard">The loop condition.</param>
    /// <param name="body">The delayed loop body.</param>
    /// <returns>The result of the loop.</returns>
    member _.While(guard: unit -> bool, body: unit -> Task<Returns<unit,'M>>) : Task<Returns<unit,'M>> =
        task {
            let mutable warnings = ListCollector<'M>()
            let mutable failure : Returns<unit,'M> option = None
            while failure.IsNone && guard () do
                let! r = body ()
                match r with
                | Succeeded ((), msgs) -> Messages.addTo (&warnings, msgs)
                | Failed (first, rest) -> failure <- Some (failureAfter (Messages.ofList (warnings.Close())) first rest)
            match failure with
            | Some f -> return f
            | None -> return Succeeded ((), Messages.ofList (warnings.Close()))
        }

    /// <summary>Implements <c>for x in s do body</c> as a <c>while</c> over the sequence's enumerator.</summary>
    /// <param name="s">The sequence (enumerated by this block only).</param>
    /// <param name="body">The loop body.</param>
    /// <returns>The result of the loop.</returns>
    member x.For(s: seq<'T>, body: 'T -> Task<Returns<unit,'M>>) : Task<Returns<unit,'M>> =
        x.Using(s.GetEnumerator(), fun enum -> x.While((fun () -> enum.MoveNext()), x.Delay(fun () -> body enum.Current)))

/// <summary>Hosts the shared <see cref="ReturnsTaskBuilder"/> instance used to enter <c>returnsTask { ... }</c>.</summary>
[<AutoOpen>]
module ReturnsTaskBuilder =
    /// <summary>
    /// The asynchronous counterpart of <c>returns { }</c>.
    /// </summary>
    /// <returns>The builder instance behind <c>returnsTask { }</c>.</returns>
    let returnsTask = ReturnsTaskBuilder()
