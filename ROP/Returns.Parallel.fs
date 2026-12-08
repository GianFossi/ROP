// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  CPU-bound parallel traversals over Returns (ReturnsParallel). Results are combined in input order.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Standard file header and code comments.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

namespace ROP

open System
open System.Runtime.ExceptionServices
open System.Threading.Tasks

/// <summary>
/// Parallel (multi-threaded, CPU-bound) counterparts of <c>Returns.traverseArray</c> / <c>traverseList</c> and of their
/// <c>FailFast</c> variants, built on <c>Parallel.For</c>.
/// </summary>
/// <remarks>
/// <para><b>Same result as the sequential function, whatever the scheduling.</b> The function is applied to the items
/// concurrently, but the outcomes are then combined in input order, so the value, the warnings and the errors are
/// exactly those of the sequential traversal. Messages are never ordered by completion time.</para>
/// <para><b>Rules for the function you pass:</b> it must be safe to call from several threads at once. It should not
/// mutate shared state, and its side effects (logging, counters) happen in an unspecified order. Items are enumerated
/// once, up front: a lazy sequence is never touched by two threads.</para>
/// <para><b>Exceptions:</b> if the function throws, the exception of the LOWEST input index is rethrown as-is
/// (not wrapped in an <c>AggregateException</c>), which is what the sequential traversal would have thrown.
/// Cancellation through <c>ParallelOptions.CancellationToken</c> raises <c>OperationCanceledException</c>.</para>
/// <para><b>Fail-fast:</b> after a Failure at index <c>i</c>, items above <c>i</c> that have not started are skipped;
/// items already running finish, and every item below <c>i</c> is guaranteed to run (so the first Failure by index
/// is always found). The result is the same as the sequential <c>FailFast</c> traversal.</para>
/// </remarks>
[<RequireQualifiedAccess>]
module ReturnsParallel =

    // Shared engine. `failFast = false` accumulates every failure; `true` keeps the first one (by index).
    /// <summary>Shared engine of the parallel array traversals.</summary>
    /// <param name="failFast">True to stop at the first failure by index, false to accumulate every failure.</param>
    /// <param name="options">Parallel.For options.</param>
    /// <param name="switchFunction">Function applied to each item.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The combined result, in input order.</returns>
    let private traverseArrayCore (failFast: bool) (options: ParallelOptions) (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 array) : Returns<'TSuccess2 array,'TMessage> =
        if isNull (box options) then nullArg "options"
        if isNull (box switchFunction) then nullArg "switchFunction"
        if isNull (box inputs) then nullArg "inputs"
        let n = inputs.Length
        let results : Returns<'TSuccess2,'TMessage> array = Array.zeroCreate n
        let errors : exn array = Array.zeroCreate n
        // Parallel.For writes to distinct slots only (no shared mutable state between iterations).
        // Break() guarantees that every iteration with a LOWER index still runs to completion, which is what makes
        // "the first failing index" well defined; iterations above it may be skipped.
        let body (i: int) (state: ParallelLoopState) =
            try
                let r = switchFunction inputs.[i]
                results.[i] <- r
                if failFast then
                    match r with
                    | Failure _ -> state.Break()
                    | Success _ -> ()
            with e ->
                errors.[i] <- e
                state.Break()
        Parallel.For(0, n, options, Action<int, ParallelLoopState>(fun i s -> body i s)) |> ignore
        // Sequential, input-order resolution: the first exception, or (fail-fast) the first Failure, decides.
        let mutable stop = -1
        let mutable i = 0
        while stop < 0 && i < n do
            if not (isNull errors.[i]) then
                ExceptionDispatchInfo.Capture(errors.[i]).Throw()
            elif isNull (box results.[i]) then
                // Cannot happen: only iterations above a Break are skipped, and a Break always has a cause found above.
                invalidOp "ReturnsParallel: an iteration was skipped without a cause."
            else
                match results.[i] with
                | Failure _ when failFast -> stop <- i
                | _ -> ()
            i <- i + 1
        let effective = if stop >= 0 then Array.sub results 0 (stop + 1) else results
        if failFast then Returns.traverseArrayFailFast id effective
        else Returns.traverseArray id effective

    /// <summary>
    /// Applies <paramref name="switchFunction"/> to every item in parallel and accumulates ALL failures, like
    /// <c>Returns.traverseArray</c>. Same result as the sequential function.
    /// </summary>
    /// <param name="options">Degree of parallelism and cancellation (e.g. <c>ParallelOptions(MaxDegreeOfParallelism = 4)</c>).</param>
    /// <param name="switchFunction">A thread-safe function from an item to a <c>Returns</c>.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A Success of the values (warnings in input order) or a Failure with every error, in input order.</returns>
    let traverseArray (options: ParallelOptions) (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 array) : Returns<'TSuccess2 array,'TMessage> =
        traverseArrayCore false options switchFunction inputs

    /// <summary>
    /// Like <see cref="traverseArray"/> but stops at the first Failure by index, like <c>Returns.traverseArrayFailFast</c>.
    /// Items above the failing one that have not started are not run.
    /// </summary>
    /// <param name="options">Degree of parallelism and cancellation.</param>
    /// <param name="switchFunction">A thread-safe function from an item to a <c>Returns</c>.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>A Success of the values, or the first Failure with the warnings collected before it.</returns>
    let traverseArrayFailFast (options: ParallelOptions) (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 array) : Returns<'TSuccess2 array,'TMessage> =
        traverseArrayCore true options switchFunction inputs

    /// <summary>List version of <see cref="traverseArray"/>.</summary>
    /// <param name="options">Degree of parallelism and cancellation.</param>
    /// <param name="switchFunction">A thread-safe function from an item to a <c>Returns</c>.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <c>Returns.traverseList</c>.</returns>
    let traverseList (options: ParallelOptions) (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 list) : Returns<'TSuccess2 list,'TMessage> =
        traverseArrayCore false options switchFunction (List.toArray inputs) |> Returns.map List.ofArray

    /// <summary>List version of <see cref="traverseArrayFailFast"/>.</summary>
    /// <param name="options">Degree of parallelism and cancellation.</param>
    /// <param name="switchFunction">A thread-safe function from an item to a <c>Returns</c>.</param>
    /// <param name="inputs">The items.</param>
    /// <returns>The same result as <c>Returns.traverseListFailFast</c>.</returns>
    let traverseListFailFast (options: ParallelOptions) (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 list) : Returns<'TSuccess2 list,'TMessage> =
        traverseArrayCore true options switchFunction (List.toArray inputs) |> Returns.map List.ofArray
