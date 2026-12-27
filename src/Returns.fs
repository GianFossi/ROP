// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     18/07/2020
// Purpose:  The Returns type (success with warnings, or failure), its combinators, operators and the returns { } builder.
//
// REVISIONS:
//
// 18/07/2020: Start.
// 21/11/2021: General revision.
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 27/05/2026: Bug fixes, performance improvements, validation and calculation pipeline helpers.
// 07/07/2026: NuGet package publishing.
// 08/07/2026: Overall check, missing features implemented and bugs fixed.
// 19/09/2026: warnIfLazy and warnIfWith.
// 23/09/2026: 1.1.0 and 1.2.0: warning aggregation, fail-fast traversals, context, filter, recover, foldSteps, hot-path optimizations.
// 08/12/2026: Counterparts of the FSharp.Core Result functions (1.3.0).
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Completed the XML documentation (summary, parameters and return value).
// 08/12/2026: v3: messages kept in a Messages collection; warnings are chronological in every combinator.
// 09/12/2026: Loops build their lists in order with ListCollector: no reversed copy, faster when there are no messages.
// 25/12/2026: Bind and Combine no longer force the inlining of their continuation, which doubled the code at every let!.
// 27/12/2026: 3.0.2: appendMessage adds one node; bind continues on a fresh stack when the current one runs short; InlineIfLambda on bind and >>=.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// <summary>
// Contains error propagation functions and a computation expression builder for Railway-Oriented-Programming (ROP).
// </summary>
namespace ROP

// ****************************************************************************************************** //
// ****************************************************************************************************** //

// Open System name space.
open System
open Microsoft.FSharp.Core.CompilerServices

// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// <para>A <c>Returns</c> is a container (similar to 'Result' container) with a status that may be:</para>
/// <para> * a Success containing a VALID VALUE of type 'TSuccess along with WARNING MESSAGEs of type 'TMessage.</para>
/// <para> * a Failure containing one or more ERROR MESSAGEs of type 'TMessage.</para>
/// <para>Write <c>Success (value, warnings)</c> and <c>Failure errors</c> to build or match it: the cases below are the
/// internal representation, with constant-time concatenation of the messages.</para>
/// </summary>
/// <typeparam name="TSuccess">The type of the value carried by the Success case.</typeparam>
/// <typeparam name="TMessage">The type shared by both warning messages (Success) and error messages (Failure).</typeparam>
[<StructuredFormatDisplay("{Display}")>]
type Returns<'TSuccess, 'TMessage> =

    /// <summary>A successful computation: the value and the warnings, oldest first.</summary>
    | Succeeded of value: 'TSuccess * warnings: Messages<'TMessage>

    /// <summary>A failed computation: the first message and the following ones, so it can never be empty.</summary>
    | Failed of first: 'TMessage * rest: Messages<'TMessage>

    /// <summary>The text used by <c>%A</c>, in the form the value is written in code.</summary>
    member this.Display =
        match this with
        | Succeeded (value, warnings) -> sprintf "Success (%A, %A)" value warnings.AsList
        | Failed (first, rest) -> sprintf "Failure %A" (first :: rest.AsList)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Convert this <c>Returns</c> (result) container into a human-readable string, primarily intended for
    /// debugging/logging output.
    /// </summary>
    /// <returns>
    /// "Success: &lt;value&gt; - &lt;warnings&gt;" for a Success, or "Failure: &lt;errors&gt;" for a Failure.
    /// </returns>
    override this.ToString() =
        // Renders a message list as a single "; "-separated string, calling each message's own ToString().
        let printMsgs msgs =
            // Null-safe: a null message (e.g. a null string) renders as an empty string instead of throwing a
            // NullReferenceException from inside ToString, which would hide the original result in logs.
            msgs |> List.map (fun x -> match box x with null -> "" | o -> o.ToString()) |> String.concat "; "
        match this with
        // %A performs structural (reflection-based) formatting of the value, which is more informative than
        // %O for arbitrary record/tuple/list success values (at the cost of some reflection overhead) -
        // acceptable here since ToString() is a diagnostics/logging path, not a hot path.
        | Succeeded (value, warnings) -> sprintf "Success: %A - %s" value (printMsgs warnings.AsList)
        | Failed (first, rest)        -> sprintf "Failure: %s" (printMsgs (first :: rest.AsList))

// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// <c>Success</c> and <c>Failure</c> as patterns and as constructors, with plain lists. Matching builds the list from
/// the message collection (once per collection).
/// </summary>
[<AutoOpen>]
module ReturnsCases =

    /// <summary>Matches a <c>Returns</c> as a Success with its warnings, or a Failure with its errors.</summary>
    /// <param name="returns">The input <c>Returns</c>.</param>
    /// <returns>The matching case with the messages as a list.</returns>
    let inline (|Success|Failure|) (returns: Returns<'TSuccess,'TMessage>) =
        match returns with
        // Matching on the case lets the compiler drop the intermediate objects when there are no messages.
        | Succeeded (value, NoMessages) -> Success (value, [])
        | Succeeded (value, warnings) -> Success (value, warnings.AsList)
        | Failed (first, NoMessages) -> Failure [ first ]
        | Failed (first, rest) -> Failure (first :: rest.AsList)

    /// <summary>Builds a Success.</summary>
    /// <param name="value">The value.</param>
    /// <param name="warnings">The warnings, oldest first.</param>
    /// <returns>The Success.</returns>
    let inline Success (value: 'TSuccess, warnings: 'TMessage list) : Returns<'TSuccess,'TMessage> =
        Succeeded (value, Messages.ofList warnings)

    /// <summary>Builds a Failure.</summary>
    /// <param name="errors">The errors: at least one.</param>
    /// <returns>The Failure.</returns>
    /// <exception cref="System.ArgumentException">When <paramref name="errors"/> is empty.</exception>
    let inline Failure (errors: 'TMessage list) : Returns<'TSuccess,'TMessage> =
        match errors with
        | first :: rest -> Failed (first, Messages.ofList rest)
        | [] -> invalidArg (nameof errors) "A Failure needs at least one message"

    /// <summary>The errors of a Failure as a collection.</summary>
    /// <param name="returns">The input.</param>
    /// <returns>The errors; empty for a Success.</returns>
    let errorsOf (returns: Returns<'TSuccess,'TMessage>) : Messages<'TMessage> =
        match returns with
        | Failed (first, rest) -> Messages.append (Messages.singleton first) rest
        | Succeeded _ -> NoMessages

    /// <summary>Builds a Failure from a collection of errors.</summary>
    /// <param name="errors">The errors: at least one.</param>
    /// <returns>The Failure.</returns>
    /// <exception cref="System.ArgumentException">When <paramref name="errors"/> is empty.</exception>
    let failureOf (errors: Messages<'TMessage>) : Returns<'TSuccess,'TMessage> =
        match errors.AsList with
        | first :: rest -> Failed (first, Messages.ofList rest)
        | [] -> invalidArg (nameof errors) "A Failure needs at least one message"

    /// <summary>Builds a Failure whose errors follow the warnings raised before it (chronological order).</summary>
    /// <param name="earlier">The warnings raised before the failure.</param>
    /// <param name="first">The first error.</param>
    /// <param name="rest">The following errors.</param>
    /// <returns>The Failure holding the earlier warnings, then the errors.</returns>
    let failureAfter (earlier: Messages<'TMessage>) (first: 'TMessage) (rest: Messages<'TMessage>) : Returns<'TSuccess,'TMessage> =
        if earlier.IsEmpty then Failed (first, rest)
        else failureOf (Messages.append earlier (Messages.append (Messages.singleton first) rest))

// ****************************************************************************************************** //
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// Basic operations on <c>Returns</c> (result).
/// </summary>
[<RequireQualifiedAccess>]
module Returns =

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Wraps a value in a Success of a <c>Returns</c> (result) type (without any warning messages).
    /// </summary>
    /// <param name="x">The input value.</param>
    /// <returns>A Success carrying <paramref name="x"/> and an empty warning list.</returns>
    let inline ok<'TSuccess,'TMessage> (x:'TSuccess) : Returns<'TSuccess,'TMessage> =
        Succeeded (x, NoMessages)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Wraps a value in a Success of a <c>Returns</c> (result) type and adds a single warning message.
    /// </summary>
    /// <param name="msg">The Warning Message associated to the Success value.</param>
    /// <param name="x">The Success value.</param>
    /// <returns>A Success carrying <paramref name="x"/> and a single-element warning list containing <paramref name="msg"/>.</returns>
    let inline warn<'TSuccess,'TMessage> (msg:'TMessage) (x:'TSuccess) : Returns<'TSuccess,'TMessage> =
        Succeeded (x, Messages.singleton msg)

    /// <summary>
    /// Wraps a value in a Success of a <c>Returns</c> (result) type and adds a single warning message.
    /// </summary>
    /// <param name="msgs">The list of Warning Message associated to the Success value.</param>
    /// <param name="x">The Success value.</param>
    /// <returns>A Success carrying <paramref name="x"/> and the given sequence of warnings materialized as a list.</returns>
    let warnMany<'TSuccess,'TMessage> (msgs:'TMessage seq) (x:'TSuccess) : Returns<'TSuccess,'TMessage> =
        // Seq.toList forces evaluation once here, so the warnings are captured immediately rather than
        // re-enumerating a lazy sequence on every future read.
        Succeeded (x, Messages.ofSeq msgs)

    /// <summary>
    /// Appends a single warning to the current Success value if the predicate holds; passes through unchanged otherwise.
    /// Failures are always propagated unchanged.
    /// </summary>
    /// <param name="predicate">Condition evaluated against the current Success value.</param>
    /// <param name="message">Warning message to append when the predicate is true.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input with <paramref name="message"/> appended to its warnings when the predicate matches; otherwise the input unchanged.</returns>
    /// <remarks>
    /// Adding a warning costs O(1), so calling <c>warnIf</c> repeatedly on one accumulating value is linear (before 3.0
    /// it was quadratic). In a loop that threads a state (a marching solver), <see cref="foldSteps"/> is usually the
    /// clearer form; without a state, produce one <c>Returns</c> per item and combine them with
    /// <c>traverseList</c>/<c>traverseArray</c>, <c>validateAll</c> or a <c>for</c> loop inside <c>returns { }</c>.
    /// </remarks>
    let warnIf (predicate: 'TSuccess -> bool) (message: 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        // Only a Success whose value satisfies the predicate gets the new warning appended; every other
        // case (Success failing the predicate, or any Failure) falls through to the wildcard, unchanged.
        | Succeeded (value, msgs) when predicate value -> Succeeded (value, Messages.add message msgs)
        | _ -> returns

    /// <summary>
    /// Lazy-message variant of <see cref="warnIf"/>: appends a warning to the current Success value if the
    /// predicate holds, invoking the supplied thunk to build the message only when needed. Failures and
    /// non-matching Successes are propagated unchanged and the thunk is not evaluated.
    /// </summary>
    /// <param name="predicate">Condition evaluated against the current Success value.</param>
    /// <param name="buildMessage">Thunk that produces the warning message; invoked only when <paramref name="predicate"/> returns true.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input with the built message appended to its warnings when the predicate matches; otherwise the input unchanged.</returns>
    /// <remarks>
    /// Avoids the eager-argument trap of <c>warnIf</c>: F# evaluates every argument before the call, so
    /// <c>warnIf p (Msg $"Re = {re}")</c> formats the string even when <c>p</c> is false (the common case).
    /// The function is <c>inline</c>, so lambdas passed at the call site are inlined too and no closure is allocated.
    /// </remarks>
    let inline warnIfLazy (predicate: 'TSuccess -> bool) (buildMessage: unit -> 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        // The thunk fires only inside this guarded branch, so callers pay the allocation/formatting cost
        // exclusively when the predicate matches.
        | Succeeded (value, msgs) when predicate value -> Succeeded (value, Messages.add (buildMessage ()) msgs)
        | _ -> returns

    /// <summary>
    /// Value-aware variant of <see cref="warnIf"/>: appends a warning to the current Success value if the
    /// predicate holds, passing the Success value to the message-building function. Failures and
    /// non-matching Successes are propagated unchanged and <paramref name="buildMessage"/> is not invoked.
    /// </summary>
    /// <param name="predicate">Condition evaluated against the current Success value.</param>
    /// <param name="buildMessage">Function that receives the Success value and produces the warning message; invoked only when <paramref name="predicate"/> returns true.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input with the built message appended to its warnings when the predicate matches; otherwise the input unchanged.</returns>
    /// <remarks>Inline for the same reason as <see cref="warnIfLazy"/>: no closure is allocated for call-site lambdas.</remarks>
    let inline warnIfWith (predicate: 'TSuccess -> bool) (buildMessage: 'TSuccess -> 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        // buildMessage receives the offending value directly, so messages can reference it without the
        // caller having to close over it via a let binding.
        | Succeeded (value, msgs) when predicate value -> Succeeded (value, Messages.add (buildMessage value) msgs)
        | _ -> returns

    /// <summary>
    /// Post-condition check: turns a Success into a Failure when the predicate does NOT hold for its value.
    /// Successes that satisfy the predicate, and Failures, are propagated unchanged.
    /// </summary>
    /// <remarks>
    /// Like a failing step in a <c>&gt;&gt;=</c> chain, the warnings collected so far are kept: the Failure carries
    /// <paramref name="message"/> followed by the former warnings, so a range check after a calculation does not
    /// hide the caveats raised during it. The message is an already-built value (evaluated even when the check
    /// passes); use <see cref="filterWith"/> when building it is expensive.
    /// </remarks>
    /// <param name="predicate">The condition the Success value must satisfy to stay a Success.</param>
    /// <param name="message">The error message used when the predicate does not hold.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input unchanged when it is a Failure or its value satisfies the predicate; otherwise a Failure of <paramref name="message"/> followed by the former warnings.</returns>
    let inline filter (predicate: 'TSuccess -> bool) (message: 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        | Succeeded (value, msgs) when not (predicate value) -> failureAfter msgs message NoMessages
        | _ -> returns

    /// <summary>
    /// Lazy, value-aware variant of <see cref="filter"/>: turns a Success into a Failure when the predicate does NOT
    /// hold, building the error message from the value only in that case.
    /// </summary>
    /// <remarks>
    /// Avoids the eager-argument trap of <c>filter</c> (see <see cref="warnIfLazy"/>): the message, typically an
    /// interpolated string mentioning the offending value, is built only when the check fails. The warnings collected
    /// so far are kept after the error, as in <see cref="filter"/>.
    /// </remarks>
    /// <param name="predicate">The condition the Success value must satisfy to stay a Success.</param>
    /// <param name="buildMessage">Builds the error message from the offending value; invoked only when the predicate is false.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input unchanged when it is a Failure or its value satisfies the predicate; otherwise a Failure of the built message followed by the former warnings.</returns>
    let inline filterWith (predicate: 'TSuccess -> bool) (buildMessage: 'TSuccess -> 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        | Succeeded (value, msgs) when not (predicate value) -> failureAfter msgs (buildMessage value) NoMessages
        | _ -> returns

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Wraps a single message in a Failure of a <c>Returns</c> (result) type.
    /// </summary>
    /// <param name="msg">The Failure Message associated to the Failure status.</param>
    /// <returns>A Failure carrying a single-element error list containing <paramref name="msg"/>.</returns>
    let inline fail<'TSuccess,'TMessage> (msg:'TMessage) : Returns<'TSuccess,'TMessage> =
        Failed (msg, NoMessages)

    /// <summary>
    /// Wraps a list of message in a Failure of a <c>Returns</c> (result) type.
    /// </summary>
    /// <param name="msgs">The list of Failure Messages associated to the Failure status.</param>
    /// <returns>A Failure carrying the given sequence of errors materialized as a list.</returns>
    let failMany<'TSuccess,'TMessage> (msgs:'TMessage seq) : Returns<'TSuccess,'TMessage> =
        failureOf (Messages.ofSeq msgs)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Change the Success status of a <c>Returns</c> (result) type into a Failure status,
    /// if it contain any warning messages, transferring all the Warning Messages into the Failure container.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>
    /// A Failure carrying the former warnings when the input was a Success with at least one warning;
    /// otherwise the input unchanged (clean Success or already-a-Failure).
    /// </returns>
    let failOnWarnings (returns : Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
      match returns with
      // Only escalate when there is at least one warning to escalate; a clean Success (no warnings) is left as-is.
      // List.isEmpty is a case check; `msgs <> []` went through (much slower) generic structural equality.
      | Succeeded (_, msgs) when not msgs.IsEmpty -> failureOf msgs
      | _ -> returns

    /// <summary>
    /// Error recovery: hands the errors of a Failure to a compensation function, whose result (a fallback Success,
    /// or a different Failure) replaces it. Successes are propagated unchanged and the function is not invoked.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="defaultValue"/>/<see cref="defaultWith"/>, which leave the railway and return a bare value,
    /// <c>recover</c> stays on it: the fallback can carry a warning saying that it is one (for example
    /// <c>Returns.recover (fun errs -&gt; Returns.warn (UsedDefault errs) 0.0)</c>), so the substitution is not silent.
    /// </remarks>
    /// <param name="compensation">Receives the error messages and returns the replacement <c>Returns</c>.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The input unchanged when it is a Success; otherwise the result of <paramref name="compensation"/>.</returns>
    let inline recover (compensation: 'TMessage list -> Returns<'TSuccess,'TMessage>) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        | Failed (first, rest) -> compensation (first :: rest.AsList)
        | Succeeded _    -> returns

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and extract its Value in case of Success.
    /// Otherwise, returns the given (DEFAULT) value in case of Failure.
    /// </summary>
    /// <param name="value">The default value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The Success value, or <paramref name="value"/> when the input is a Failure.</returns>
    let defaultValue (value: 'TSuccess) (returns: Returns<'TSuccess,'TMessage>) : 'TSuccess =
        match returns with
        | Succeeded (x, _) -> x
        | _ -> value

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and extract its Value in case of Success.
    /// Otherwise, determine which (default) Value has to be to returned, in base to the generated list of Errors, using a given function as selector.
    /// </summary>
    /// <param name="compensation">The function that work as a selector to return the prover default value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The Success value, or the result of applying <paramref name="compensation"/> to the accumulated errors when the input is a Failure.</returns>
    let defaultWith (compensation: 'TMessage list->'TSuccess) (returns: Returns<'TSuccess,'TMessage>) : 'TSuccess  =
        match returns with
        | Succeeded (x, _) -> x
        | Failed (first, rest) -> compensation (first :: rest.AsList)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and extract its Value in case of Success.
    /// Otherwise, raise/throw an exception with the list of Failure Messages associated to the Failure status.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The Success value.</returns>
    /// <exception cref="System.Exception">Thrown (via <c>failwith</c>) when the input is a Failure, with all error messages joined into the exception message.</exception>
    let valueOrFailwith (returns: Returns<'TSuccess,'TMessage>) : 'TSuccess =
        // Renders each error message via %O (calls its ToString()) and joins them for a single exception message.
        let concatenateMessages msgs =
            msgs
            |> Seq.map (sprintf "%O")
            |> String.concat ("; ")
        match returns with
        | Success(s, _) -> s
        | Failure(errs) -> errs |> concatenateMessages |> failwith

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Creates a safe version of the supplied function,
    /// applying the given function to the specified input Value and
    /// catch its output as a <c>Returns</c> (result) container,
    /// instead of throwing any internally raised exception/s.
    /// </summary>
    /// <param name="givenFunction">The function to be applied to the input value (that may raise an exception!).</param>
    /// <param name="value">The input value.</param>
    /// <returns>A Success of the function's result, or a Failure carrying the caught exception.</returns>
    let tryCatch (givenFunction: 'TSuccess1 -> 'TSuccess2) (value:'TSuccess1) : Returns<'TSuccess2,exn> =
        try
            Succeeded (givenFunction value, NoMessages)
        with
        // OutOfMemoryException is deliberately NOT caught: swallowing it would let the process limp along in
        // an unreliable state instead of terminating, which is generally worse than letting it propagate.
        | ex when not (ex :? OutOfMemoryException) -> Failure [ex]

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and transfor it into an Active Pattern result (|Pass|Warn|Fail|).
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>
    /// <c>Pass value</c> for a warning-free Success, <c>Warn (value, msgs)</c> for a Success carrying warnings,
    /// or <c>Fail msgs</c> for a Failure.
    /// </returns>
    let (|Pass|Warn|Fail|) (returns : Returns<'TSuccess,'TMessage>) =
      match returns with
      // A Success with an empty warning list is distinguished from one that carries warnings, so callers
      // can pattern-match on "clean success" vs "success with caveats" vs "failure" in one expression.
      | Success  (value, []  ) -> Pass  value
      | Success  (value, msgs) -> Warn (value,msgs)
      | Failure  msgs -> Fail msgs

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and check if it is a Success.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>Returns True if the input <c>Returns</c> (result) container is a Success, otherwise False if it is a Failure.</returns>
    let isSuccess (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        | Succeeded _ -> true
        | _ -> false

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and check if it is a Failure.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result)) type.</param>
    /// <returns>Returns True if the input <c>Returns</c> (result) container is a Failure, otherwise False if it is a Success.</returns>
    let isFailure (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        | Failed _ -> true
        | _ -> false

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and check if it has some Warning Messages.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>Returns True if the input <c>Returns</c> (result) container has some messages, otherwise False.</returns>
    let hasWarnings (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        // List.isEmpty is O(1) (checks the union case) unlike List.Length, which would walk the whole list
        // just to compare it against zero.
        | Succeeded (_, msgs) -> not msgs.IsEmpty
        | _ -> false

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and transform it into an Option container.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>Some (value, warnings)</c> for a Success; <c>None</c> for a Failure (the error messages are discarded).</returns>
    let toOption (returns : Returns<'TSuccess,'TMessage>)  =
        match returns with
        | Success (value,warns) -> Some (value,warns)
        | Failure (_) -> Option.None

    /// <summary>
    /// Takes a Option and transform it into an <c>Returns</c> (result) container.
    /// If Some then its Value is wrapped into a Success otherwise returns a Failure with the specified message.
    /// </summary>
    /// <param name="failureMessage">The message to use for the Failure produced when the option is None.</param>
    /// <param name="option">The input option type.</param>
    /// <returns>A Success wrapping the option's value when <c>Some</c>; otherwise a Failure carrying <paramref name="failureMessage"/>.</returns>
    let ofOption (failureMessage:'TMessage) (option:option<'TSuccess>) =
        match option with
        | Some x -> ok x
        | None -> fail failureMessage

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a <c>Returns</c> (result) container and transforms it into a <c>ValueOption</c> (a struct option: no allocation for the option itself).
    /// Same shape as <see cref="toOption"/>.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>ValueSome (value, warnings)</c> for a Success; <c>ValueNone</c> for a Failure (the error messages are discarded).</returns>
    let toValueOption (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        | Succeeded (value, warns) -> ValueSome (value, warns.AsList)
        | Failed _ -> ValueNone

    /// <summary>
    /// Takes a <c>ValueOption</c> and transforms it into a <c>Returns</c> (result) container.
    /// If <c>ValueSome</c> its value is wrapped into a Success, otherwise a Failure with the specified message is returned.
    /// </summary>
    /// <param name="failureMessage">The message to use for the Failure produced when the option is <c>ValueNone</c>.</param>
    /// <param name="option">The input value-option type.</param>
    /// <returns>A Success wrapping the value when <c>ValueSome</c>; otherwise a Failure carrying <paramref name="failureMessage"/>.</returns>
    let ofValueOption (failureMessage:'TMessage) (option:voption<'TSuccess>) =
        match option with
        | ValueSome x -> ok x
        | ValueNone -> fail failureMessage

    // -------------------------------------------------------------------------------------- //

    // ***********************************************************************************
    // ** SINGLE-VALUE FUNCTIONS (counterparts of FSharp.Core's Result module, FSharp.Core 8+) **
    // ***********************************************************************************
    // They treat a <c>Returns</c> as a container of zero (Failure) or one (Success) value.
    // The warnings of a Success are NOT part of that value, so all of these ignore them; use
    // <see cref="either"/> or pattern matching when the warnings matter.

    /// <summary>
    /// Executes <paramref name="action"/> on the value of a Success. Does nothing for a Failure. The warnings are ignored.
    /// </summary>
    /// <param name="action">The function applied to the Success value, for its side effect.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>Unit: the function is called only for its side effect.</returns>
    let inline iter (action: 'TSuccess -> unit) (returns: Returns<'TSuccess,'TMessage>) : unit =
        match returns with
        | Succeeded (x, _) -> action x
        | Failed _ -> ()

    /// <summary>
    /// Tests the value of a Success against a predicate.
    /// </summary>
    /// <param name="predicate">The condition the Success value has to satisfy.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>false</c> for a Failure; otherwise the result of <paramref name="predicate"/> on the Success value.</returns>
    let inline exists (predicate: 'TSuccess -> bool) (returns: Returns<'TSuccess,'TMessage>) : bool =
        match returns with
        | Succeeded (x, _) -> predicate x
        | Failed _ -> false

    /// <summary>
    /// Tests the value of a Success against a predicate, vacuously holding for a Failure (as <c>Result.forall</c>).
    /// </summary>
    /// <param name="predicate">The condition the Success value has to satisfy.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>true</c> for a Failure; otherwise the result of <paramref name="predicate"/> on the Success value.</returns>
    let inline forall (predicate: 'TSuccess -> bool) (returns: Returns<'TSuccess,'TMessage>) : bool =
        match returns with
        | Succeeded (x, _) -> predicate x
        | Failed _ -> true

    /// <summary>
    /// Tests whether the container is a Success holding a value equal to <paramref name="value"/>.
    /// </summary>
    /// <param name="value">The value to test for equality.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>true</c> for a Success whose value equals <paramref name="value"/>; otherwise <c>false</c>.</returns>
    let inline contains (value: 'TSuccess) (returns: Returns<'TSuccess,'TMessage>) : bool when 'TSuccess : equality =
        match returns with
        | Succeeded (x, _) -> x = value
        | Failed _ -> false

    /// <summary>
    /// Number of values held: 0 for a Failure, 1 for a Success (whatever its warnings).
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>0 or 1.</returns>
    let inline count (returns: Returns<'TSuccess,'TMessage>) : int =
        match returns with
        | Succeeded _ -> 1
        | Failed _ -> 0

    /// <summary>
    /// Converts the container to a list of length 0 (Failure) or 1 (Success). The warnings are dropped.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>[]</c> for a Failure; <c>[value]</c> for a Success.</returns>
    let toList (returns: Returns<'TSuccess,'TMessage>) : 'TSuccess list =
        match returns with
        | Succeeded (x, _) -> [ x ]
        | Failed _ -> []

    /// <summary>
    /// Converts the container to an array of length 0 (Failure) or 1 (Success). The warnings are dropped.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>[||]</c> for a Failure; <c>[| value |]</c> for a Success.</returns>
    let toArray (returns: Returns<'TSuccess,'TMessage>) : 'TSuccess array =
        match returns with
        | Succeeded (x, _) -> [| x |]
        | Failed _ -> [||]

    /// <summary>
    /// Folds the value of a Success into a state: the counterpart of <c>Result.fold</c> for a single <c>Returns</c>.
    /// Not to be confused with <see cref="fold"/>, which folds a SEQUENCE of <c>Returns</c> values into a <c>Returns</c>.
    /// </summary>
    /// <param name="folder">Updates the state from the Success value.</param>
    /// <param name="state">The initial state.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The initial state for a Failure; otherwise <c>folder state value</c>. The warnings are ignored.</returns>
    let inline foldValue (folder: 'State -> 'TSuccess -> 'State) (state: 'State) (returns: Returns<'TSuccess,'TMessage>) : 'State =
        match returns with
        | Succeeded (x, _) -> folder state x
        | Failed _ -> state

    /// <summary>
    /// Like <see cref="foldValue"/> with the container before the state (the counterpart of <c>Result.foldBack</c>).
    /// </summary>
    /// <param name="folder">Updates the state from the Success value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <param name="state">The initial state.</param>
    /// <returns>The initial state for a Failure; otherwise <c>folder value state</c>. The warnings are ignored.</returns>
    let inline foldBack (folder: 'TSuccess -> 'State -> 'State) (returns: Returns<'TSuccess,'TMessage>) (state: 'State) : 'State =
        match returns with
        | Succeeded (x, _) -> folder x state
        | Failed _ -> state

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Converts a <c>Returns</c> (result) container into a Choice container.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>Choice1Of2 (value, warnings)</c> for a Success; <c>Choice2Of2 errors</c> for a Failure.</returns>
    let toChoice (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        | Success (value,warns) -> Choice1Of2 (value,warns)
        | Failure (errors) -> Choice2Of2 errors

    /// <summary>
    /// Converts a Choice into a r<c>Returns</c> (result) container.
    /// </summary>
    /// <param name="choice">The input choice type: Choice1Of2 (value, warnings) for success, Choice2Of2 errors for failure.</param>
    /// <returns>A Success wrapping the Choice1Of2 payload, or a Failure wrapping the Choice2Of2 errors.</returns>
    let ofChoice (choice : Choice<'TSuccess * 'TMessage list, 'TMessage list>) =
        match choice with
        | Choice1Of2 (value, warns) -> Success (value, warns)
        | Choice2Of2 errors -> failMany errors

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Converts a <c>Returns</c> (result) container into a Choice.
    /// </summary>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>Result.Ok (value, warnings)</c> for a Success; <c>Result.Error errors</c> for a Failure.</returns>
    let toResult (returns : Returns<'TSuccess,'TMessage>) =
        match returns with
        | Success (value,warns) -> Result.Ok (value, warns)
        | Failure (errors) -> Result.Error errors

    /// <summary>
    /// Converts a Result into a <c>Returns</c> (result) container.
    /// </summary>
    /// <param name="result">A Result whose Ok case carries a value together with its warnings.</param>
    /// <returns>A Success carrying the Ok payload, or a Failure carrying the Error payload.</returns>
    let ofResult (result: Result<'TSuccess * 'TMessage list, 'TMessage list>) =
        match result with
        | Result.Ok (value, warns) -> Success (value, warns)
        | Result.Error errors -> failMany errors

    /// <summary>
    /// Converts a plain (warning-less, single-error) <c>Result&lt;'TSuccess,'TMessage&gt;</c> into a <c>Returns</c> (result) container.
    /// </summary>
    /// <remarks>
    /// Unlike <see cref="ofResult"/>, the Ok case carries just the value (no warning list), which is the shape
    /// every non-ROP API produces. If the Error payload is already a list (<c>Result&lt;'T,'M list&gt;</c>), this
    /// would yield a <c>Returns&lt;'T,'M list&gt;</c> with a single list-valued error; use <see cref="ofResult"/>
    /// (after <c>Result.map (fun v -> v, [])</c>) for that shape instead.
    /// </remarks>
    /// <param name="result">The input plain Result.</param>
    /// <returns>A warning-free Success of the Ok value, or a single-error Failure of the Error value.</returns>
    let ofPlainResult (result: Result<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match result with
        | Result.Ok value -> Succeeded (value, NoMessages)
        | Result.Error error -> Failed (error, NoMessages)

    /// <summary>
    /// Converts a <c>Returns</c> (result) container into a plain <c>Result&lt;'TSuccess,'TMessage list&gt;</c>.
    /// WARNINGS ARE DISCARDED: a Success with warnings becomes an <c>Ok</c> of the bare value.
    /// </summary>
    /// <remarks>
    /// This is a lossy boundary conversion, intended for handing a value to code that does not understand the
    /// warning channel. If the warnings matter, either use <see cref="toResult"/> (which keeps them in the Ok
    /// payload), or escalate them first with <see cref="failOnWarnings"/>, or log them with <see cref="successTee"/>.
    /// </remarks>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns><c>Ok value</c> for a Success (warnings dropped); <c>Error errors</c> for a Failure.</returns>
    let toPlainResult (returns: Returns<'TSuccess,'TMessage>) : Result<'TSuccess,'TMessage list> =
        match returns with
        | Succeeded (value, _) -> Result.Ok value
        | Failed (first, rest) -> Result.Error (first :: rest.AsList)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **    EITHER     ***
    // ********************

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, maps its Success Value, along with its Warning Messages (if any), with the given "fSuccess" function;
    ///
    /// if it is a Failure, maps it Error Messages with the given "fFailure" function.
    /// </summary>
    /// <param name="fSuccess">Function to be applied to source, if it contains a Success value.</param>
    /// <param name="fFailure">Function to be applied to source, if it contains a Failure value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The result of applying either functions.</returns>
    let inline either (fSuccess) (fFailure) (returns : Returns<'TSuccess,'TMessage>)  =
        match returns with
        // Both branches receive everything the case carries (value+warnings, or errors), so callers
        // never need to re-destructure the Returns value themselves.
        | Success(s, msgs) -> fSuccess (s, msgs)
        | Failure(errs) -> fFailure (errs)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // ** JOINT MESSAGES **
    // ********************

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, appends the given (new) messages to the existing warning messages (if any)
    ///
    /// if it is a Failure, appends the given (new) messages to the existing error messages.
    /// </summary>
    /// <param name="messages">The given (new) messages to be appended the existing waring or error messages.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The result of merging the given (new) messages to the existing warning or error messages, in base of the current status of the input <c>Returns</c> (result) container.</returns>
    let inline appendMessages (messages : 'TMessage list) (returns : Returns<'TSuccess,'TMessage>) =
        // Note the append order: the returns' OWN messages come first, then the supplied "messages" - this
        // is what gives `bind` its documented (and test-covered) "newest step's messages first" ordering
        // when composed in a chain, since each step's own result becomes the "messages" side of the next call.
        // Matched directly rather than through `either` with local lambdas, which allocated closures on every call.
        match messages, returns with
        // Nothing to append: the result would be structurally identical to the input, so skip re-wrapping it.
        | [], _                -> returns
        | _, Succeeded (x, msgs) -> Succeeded (x, Messages.append msgs (Messages.ofList messages))
        | _, Failed (first, rest) -> Failed (first, Messages.append rest (Messages.ofList messages))

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, appends the given (new) message to the existing warning messages (if any)
    ///
    /// if it is a Failure, appends the given (new) message to the existing error messages.
    /// </summary>
    /// <param name="message">The given (new) message to be appended the existing waring or error messages.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The result of merging the given (new) message to the existing warning or error messages, in base of the current status of the input <c>Returns</c> (result) container.</returns>
    let inline appendMessage (message : 'TMessage) (returns : Returns<'TSuccess,'TMessage>) =
        // One node per message: no temporary list, no Many/Joined wrappers.
        match returns with
        | Succeeded (x, msgs) -> Succeeded (x, Messages.add message msgs)
        | Failed (first, rest) -> Failed (first, Messages.add message rest)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **     BIND      ***
    // ********************

    /// <summary>
    /// Applies <paramref name="f"/> to <paramref name="x"/> on a new thread with a large stack, and returns its result (an
    /// exception is rethrown with its original stack trace). Used by <see cref="bind"/> when a recursion nests so deeply
    /// that the current stack is almost full.
    /// </summary>
    /// <remarks>Not meant to be called directly: it is public only because <c>bind</c> is inline.</remarks>
    /// <param name="f">The function to run.</param>
    /// <param name="x">Its argument.</param>
    /// <returns>The result of <paramref name="f"/>.</returns>
    [<System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)>]
    let applyOnFreshStack (f: 'a -> 'b) (x: 'a) : 'b =
        let mutable result = Unchecked.defaultof<'b>
        let mutable failure : System.Runtime.ExceptionServices.ExceptionDispatchInfo = null
        // 64 MB is address space reserved, not memory committed; each such thread holds tens of thousands of levels.
        let worker = System.Threading.Thread((fun () ->
                        try result <- f x
                        with e -> failure <- System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture e), 64 * 1024 * 1024)
        worker.Start()
        worker.Join()
        if not (isNull failure) then failure.Throw()
        result

    /// <summary>The Success-with-warnings step of <see cref="bind"/>, run on a fresh large stack (see <see cref="applyOnFreshStack"/>).</summary>
    /// <remarks>Not meant to be called directly: it is public only because <c>bind</c> is inline. It is a separate function so that
    /// the common path of <c>bind</c> allocates nothing for it.</remarks>
    /// <param name="switchFunction">The next step.</param>
    /// <param name="s">The Success value.</param>
    /// <param name="msgs">The warnings raised before.</param>
    /// <returns>The same result as <c>bind</c> would give.</returns>
    [<System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)>]
    let bindOnFreshStack (switchFunction: 'a -> Returns<'b,'m>) (s: 'a) (msgs: Messages<'m>) : Returns<'b,'m> =
        match applyOnFreshStack switchFunction s with
        | Succeeded (value, later) -> Succeeded (value, Messages.append msgs later)
        | Failed (first, rest) -> failureAfter msgs first rest

    /// <summary>Whether the current stack has room for another nested call (cheap: a few nanoseconds).</summary>
    /// <remarks>Not meant to be called directly: it is public only because <c>bind</c> is inline.</remarks>
    /// <returns><c>true</c> when there is enough stack left.</returns>
    [<System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)>]
    let hasStackRoom () = System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, applies the given SWITCH function to the Success Value of the input. Any new warning messages are concatenated to the existing warning messages.
    ///
    /// if it is a Failure, the existing error messages are propagated.
    /// </summary>
    /// <param name="switchFunction">The given SWITH function to be applied to the Success Value of the input (must return a <c>Returns</c> (result) container).</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// Note: useful for composing <c>Returns</c> (result) container sequentially.
    /// Note: this bind does not accumulate errors.
    /// Note: the infix operator version is: ">>=".
    /// <returns>The Failure unchanged if the input failed; otherwise the result of <paramref name="switchFunction"/> with the input's warnings folded in.</returns>
    let inline bind ([<InlineIfLambda>] switchFunction : 'TSuccess1 -> Returns<'TSuccess2,'TMessage> ) (returns : Returns<'TSuccess1,'TMessage>) =
        // On Success, run the next step and fold this step's warnings into its result (see appendMessages
        // for the resulting message ordering); on Failure, short-circuit and propagate the errors as-is.
        // Matched directly rather than through `either` with local lambdas, which allocated closures on every call
        // (bind sits on the hottest path of any pipeline); appendMessages returns the step's result as-is when there
        // are no warnings to fold in.
        match returns with
        // The clean step first, matched on the case: the compiler can then drop the intermediate results.
        | Succeeded (s, NoMessages) -> switchFunction s
        | Succeeded (s, msgs) ->
            // With warnings the call below is not a tail call: a recursion that warns at every level nests on the
            // stack. When it is nearly full, the next step runs on a fresh large stack instead of overflowing it.
            if hasStackRoom () then
                match switchFunction s with
                | Succeeded (value, later) -> Succeeded (value, Messages.append msgs later)
                | Failed (first, rest) -> failureAfter msgs first rest
            else bindOnFreshStack switchFunction s msgs
        | Failed (first, rest) -> Failed (first, rest)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **     APPLY     ***
    // ********************

    /// <summary>
    /// Takes a given function ( 'TSuccess1 -> 'TSuccess2 ) [already wrapped inside a Success or Failure <c>Returns</c> (result) container] and an input <c>Returns</c> (result) container, then:
    ///
    /// if both the <c>Returns</c> (result) containers are a Success, maps the given Success Value, with the given "fSuccess" function. Any new warning messages are concatenated with the existing warning messages;
    ///
    /// if both the <c>Returns</c> (result) containers are a Failure, their error messages are concatenated;
    ///
    /// otherwise the existing error messages of one of the two function and input <c>Returns</c> (result) container is propagated.
    /// </summary>
    /// <param name="wrappedSuccessFunction">The given function, wrapped inside a <c>Returns</c> (result) container, to be applied to the input Success Value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The result of applying either functions.</returns>
    let inline apply (wrappedSuccessFunction : Returns<'TSuccess1->'TSuccess2,'TMessage>) (returns : Returns<'TSuccess1,'TMessage>) =
        match wrappedSuccessFunction, returns with
        // Applicative semantics: unlike bind, BOTH sides are always evaluated up-front (neither one
        // short-circuits the other), so two Failures concatenate their errors rather than only the first
        // one surfacing.
        | Succeeded (f, msgs1), Succeeded (x, msgs2) -> Succeeded (f x, Messages.append msgs1 msgs2)
        | Failed (first, rest), Succeeded _ -> Failed (first, rest)
        | Succeeded _, Failed (first, rest) -> Failed (first, rest)
        | Failed (f1, r1), Failed (f2, r2) -> Failed (f1, Messages.append r1 (Messages.append (Messages.singleton f2) r2))

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **  LIFT or MAP  ***
    // ********************

    /// <summary>
    /// Takes a given function ( 'TSuccess1 -> 'TSuccess2 ) and an input <c>Returns</c> (result) container, then:
    ///
    /// if the input <c>Returns</c> (result) container is a Success, maps its Success Value with the given "fSuccess" function. Any of its warning messages are propagated;
    ///
    /// if the input <c>Returns</c> (result) containers is a Failure, its error messages are propagated.
    /// </summary>
    /// <param name="successFunction">The given function to be applied to the input Success Value.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>A Success of the transformed value (warnings preserved), or the original Failure.</returns>
    let inline map (successFunction : 'TSuccess1 -> 'TSuccess2) (returns : Returns<'TSuccess1,'TMessage>) =
        // Same result as `apply (ok successFunction) returns`, matched directly so the function is not first
        // wrapped in a throwaway Success.
        match returns with
        | Succeeded (x, msgs) -> Succeeded (successFunction x, msgs)
        | Failed (first, rest) -> Failed (first, rest)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Maps the given function over all existing warning and failure messages of a <c>Returns</c> (result) container (if any).
    /// It works as a sort of Trasformation/Conversion Function of the warning and failure message type.
    /// </summary>
    /// <param name="conversionFunction">The conversion function (common for both the Warning and Error Message).</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The same case (Success/Failure) with every message transformed by <paramref name="conversionFunction"/>.</returns>
    let mapMessages (conversionFunction: 'TMessage1 -> 'TMessage2) (returns : Returns<'TSuccess,'TMessage1>) =
        match returns with
        | Succeeded (x, msgs) ->
            // Transform every warning message, keep the success value untouched.
            let msgs' = Messages.map conversionFunction msgs
            Succeeded (x, msgs')
        | Failed (first, rest) ->
            // Transform every error message.
            let first' = conversionFunction first
            let rest' = Messages.map conversionFunction rest
            Failed (first', rest')

    /// <summary>
    /// Transforms only the warning messages on a Success using the given function.
    /// The Success value and any Failure error messages are propagated unchanged.
    /// </summary>
    /// <param name="f">The function used to transform each warning message.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>A Success with transformed warnings, or the original Failure untouched.</returns>
    let mapWarnings (f: 'TMessage -> 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        // No warnings to transform: the result would be identical, so skip re-wrapping.
        | Succeeded (_, NoMessages) -> returns
        | Succeeded (value, msgs) -> Succeeded (value, Messages.map f msgs)
        | Failed _             -> returns

    /// <summary>
    /// Transforms only the error messages on a Failure using the given function.
    /// The Failure errors are remapped; Success values and warnings are propagated unchanged.
    /// </summary>
    /// <param name="f">The function used to transform each error message.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>A Failure with transformed errors, or the original Success untouched.</returns>
    let mapErrors (f: 'TMessage -> 'TMessage) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        | Succeeded _        -> returns
        | Failed (first, rest) ->
            let first' = f first
            Failed (first', Messages.map f rest)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **  AGGREGATION  ***
    // ********************

    /// <summary>
    /// Removes duplicate warnings from a Success, keeping the first occurrence of each and preserving the order of the
    /// warnings that remain. Failures are propagated unchanged.
    /// </summary>
    /// <remarks>
    /// Loops (marching solvers, per-element traversals) tend to raise the same warning once per iteration, which
    /// buries everything else in the report; the usual workaround, dropping warnings upstream, defeats the warning
    /// channel entirely. Use <see cref="summariseWarnings"/> instead when the number of occurrences matters.
    /// </remarks>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>A Success with duplicate warnings removed (first-occurrence order kept), or the original Failure untouched.</returns>
    let dedupeWarnings (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        // List.distinct keeps the first occurrence of each element and discards later ones, in list order.
        // Nothing to dedupe with fewer than two warnings (List.distinct would still allocate a hash set).
        | Succeeded (_, msgs) when (match msgs with NoMessages | Single _ -> true | _ -> false) -> returns
        | Succeeded (value, msgs) -> Succeeded (value, Messages.ofList (List.distinct msgs.AsList))
        | Failed _             -> returns

    /// <summary>
    /// Collapses the warnings of a Success by a key, returning each distinct warning (the first one seen for its key)
    /// together with the number of warnings that shared that key, in first-occurrence order.
    /// Error messages of a Failure are NOT collapsed: each is carried through with a count of 1.
    /// </summary>
    /// <remarks>
    /// Keeps the information "this happened 100 times" that <see cref="dedupeWarnings"/> throws away. The key lets
    /// warnings that differ only in a payload (e.g. the node index they were raised at) be grouped together; pass
    /// <c>id</c> to group only identical warnings.
    /// </remarks>
    /// <param name="key">Projects each warning to the key it is grouped by.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>A Success whose warnings are (first warning, count) pairs, one per distinct key; or a Failure whose errors are each paired with 1.</returns>
    let summariseWarnings (key: 'TMessage -> 'Key) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage * int> =
        match returns with
        // No warnings: skip List.groupBy, which would still allocate its dictionary.
        | Success (value, []) -> Success (value, [])
        | Success (value, msgs) ->
            // List.groupBy yields groups in first-occurrence order of their key, each group keeping list order,
            // so the head of each group is the first warning seen for that key.
            let summary = msgs |> List.groupBy key |> List.map (fun (_, group) -> List.head group, List.length group)
            Success (value, summary)
        | Failure errors -> Failure (errors |> List.map (fun e -> e, 1))

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **    CONTEXT    ***
    // ********************

    /// <summary>
    /// Annotates every error message of a Failure with a context label, using a caller-supplied annotation function,
    /// so that nested calls build a breadcrumb trail of where the failure travelled. Successes (and their warnings)
    /// are propagated unchanged.
    /// </summary>
    /// <remarks>
    /// <para>Because <c>'TMessage</c> is generic, the library cannot know how to attach a label to a message, so the
    /// caller provides that once (e.g. <c>fun ctx m -> InContext (ctx, m)</c> for a union, or
    /// <c>fun ctx m -> $"{ctx}: {m}"</c> for strings). Partially apply it to get a project-wide <c>withContext</c>:
    /// <c>let withContext label = Returns.withContextBy MyMessage.inContext label</c>.</para>
    /// <para>Applied at several levels, the innermost label is applied first, so the outermost label ends up
    /// outermost in the message. Note that a Failure produced by <c>bind</c>/<c>&gt;&gt;=</c> also carries the
    /// warnings collected before it, and those are annotated too. To annotate warnings as well, pipe through
    /// <c>Returns.mapWarnings (annotate label)</c>.</para>
    /// </remarks>
    /// <param name="annotate">Attaches the context to a single message.</param>
    /// <param name="context">The context label (typically a string naming the current step).</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The Failure with every error annotated, or the original Success untouched.</returns>
    let withContextBy (annotate: 'Context -> 'TMessage -> 'TMessage) (context: 'Context) (returns: Returns<'TSuccess,'TMessage>) : Returns<'TSuccess,'TMessage> =
        match returns with
        | Succeeded _      -> returns
        | Failed (first, rest) ->
            let first' = annotate context first
            Failed (first', Messages.map (annotate context) rest)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes a given function ('TSuccess1 -> 'TSuccess2 -> 'TSuccess3) and an input <c>Returns</c> (result) container, then:
    ///
    /// if the two input <c>Returns</c> (result) container are a Success, maps their Success Values with the given "fSuccess" function. Any of its warning messages are propagated;
    ///
    /// if the input <c>Returns</c> (result) containers is a Failure, its error messages are propagated.
    /// </summary>
    /// <param name="successFunction">The given function to be applied to the input Success Value.</param>
    /// <param name="returns1">The first input <c>Returns</c> (result) type.</param>
    /// <param name="returns2">The second input <c>Returns</c> (result) type.</param>
    /// <returns>The combined Success (warnings from both merged), or the (accumulated, per <see cref="apply"/>) Failure.</returns>
    let inline map2 (successFunction : 'TSuccess1 -> 'TSuccess2 -> 'TSuccess3)
                    (returns1 : Returns<'TSuccess1,'TMessage>)
                    (returns2 : Returns<'TSuccess2,'TMessage>) =
        // Same result as `ok successFunction |> apply <| returns1 |> apply <| returns2`, matched directly to avoid
        // the intermediate Success wrappers and partial-application closures: warnings of all inputs in order
        // when every input succeeds, otherwise the errors of every failing input in order.
        match returns1, returns2 with
        | Succeeded (a, msgs1), Succeeded (b, msgs2) -> Succeeded (successFunction a b, Messages.append msgs1 msgs2)
        | Failed (f1, r1),    Failed (f2, r2)    -> Failed (f1, Messages.append r1 (Messages.append (Messages.singleton f2) r2))
        | Failed (first, rest), _
        | _, Failed (first, rest) -> Failed (first, rest)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Applies the given function, lifted/wrapped inside a  results (return) container in the Success status,
    /// to the Success Value of the given input <c>Returns</c> (result) container,
    /// if the input container is in a Succeeded status,
    /// otherwise the existing errors of the input container are propagated.
    ///
    /// The given function doesn't return a <c>Returns</c> (result) container.
    /// ( Synonym of "lift" <see cref="lift"/> ).
    ///
    /// The function is applied to the first returns argument, then to the second returns argument, then to the third returns argument.
    /// </summary>
    /// <param name="successFunction">The 3-argument function to lift and apply.</param>
    /// <param name="returns1">The first input <c>Returns</c> (result) type.</param>
    /// <param name="returns2">The second input <c>Returns</c> (result) type.</param>
    /// <param name="returns3">The third input <c>Returns</c> (result) type.</param>
    /// <returns>The combined Success (warnings from all three merged), or the accumulated Failure.</returns>
    let inline map3 successFunction
                    (returns1 : Returns<'TSuccess1,'TMessage>)
                    (returns2 : Returns<'TSuccess2,'TMessage>)
                    (returns3 : Returns<'TSuccess3,'TMessage>) =
        // Same result as the `apply` chain, matched directly (see map2).
        match returns1, returns2, returns3 with
        | Succeeded (a, msgs1), Succeeded (b, msgs2), Succeeded (c, msgs3) ->
            Succeeded (successFunction a b c, Messages.append (Messages.append msgs1 msgs2) msgs3)
        | _ ->
            failureOf (
                [ errorsOf returns1; errorsOf returns2; errorsOf returns3 ]
                |> List.fold Messages.append NoMessages)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Applies the given function, lifted/wrapped inside a  results (return) container in the Success status,
    /// to the Success Value of the given input <c>Returns</c> (result) container,
    /// if the input container is in a Succeeded status,
    /// otherwise the existing errors of the input container are propagated.
    ///
    /// The given function doesn't return a <c>Returns</c> (result) container.
    /// ( Synonym of "lift" <see cref="lift"/> ).
    ///
    /// The function is applied to the first returns argument, then to the second returns argument, then to the third returns argument, then to the fourth returns argument.
    /// </summary>
    /// <param name="successFunction">The 4-argument function to lift and apply.</param>
    /// <param name="returns1">The first input <c>Returns</c> (result) type.</param>
    /// <param name="returns2">The second input <c>Returns</c> (result) type.</param>
    /// <param name="returns3">The third input <c>Returns</c> (result) type.</param>
    /// <param name="returns4">The fourth input <c>Returns</c> (result) type.</param>
    /// <returns>The combined Success (warnings from all four merged), or the accumulated Failure.</returns>
    let inline map4 successFunction (returns1 : Returns<'TSuccess1,'TMessage>)
                                    (returns2 : Returns<'TSuccess2,'TMessage>)
                                    (returns3 : Returns<'TSuccess3,'TMessage>)
                                    (returns4 : Returns<'TSuccess4,'TMessage>) =
        // Same result as the `apply` chain, matched directly (see map2).
        match returns1, returns2, returns3, returns4 with
        | Succeeded (a, msgs1), Succeeded (b, msgs2), Succeeded (c, msgs3), Succeeded (d, msgs4) ->
            Succeeded (successFunction a b c d, Messages.append (Messages.append msgs1 msgs2) (Messages.append msgs3 msgs4))
        | _ ->
            failureOf (
                [ errorsOf returns1; errorsOf returns2; errorsOf returns3; errorsOf returns4 ]
                |> List.fold Messages.append NoMessages)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **    FLATTEN    ***
    // ********************

    /// <summary>
    /// Flattens two nested <c>Returns</c> (result) container.
    /// </summary>
    /// <param name="returns">The nested <c>Returns</c> (result) container.</param>
    /// <returns>A single Success of the value when it was nested with Success, or the Failure messages.</returns>
    /// <remarks><c>flatten</c> is equivalent to <c>bind id</c>.</remarks>
    let flatten (returns: Returns<Returns<'TSuccess,'TMessage>,'TMessage>) =
        // `bind id` unwraps one layer of nesting: if the outer Returns is a Success, its payload is
        // itself already a Returns, and `id` hands it straight back to `bind` to be joined in.
        returns |> bind id

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **     MERGE     ***
    // ********************

    /// <summary>
    /// Takes two input <c>Returns</c> (result) container, then:
    ///
    /// If both the <c>Returns</c> (result) containers are a Success, apply the given merging function on the Success Value of the two inputs. Their warning messages are concatenated together;
    ///
    /// If both the <c>Returns</c> (result) containers are a Failure, their error messages are concatenated together;
    ///
    /// Otherwise the existing error messages of one of the two function and input <c>Returns</c> (result) container are propagated.
    /// </summary>
    /// <param name="addSuccess">The given function that define the mergin operation on success values.</param>
    /// <param name="addFailure">The given function that define the mergin operation on erro messages.</param>
    /// <param name="returns1">The first input <c>Returns</c> (result) type.</param>
    /// <param name="returns2">The second input <c>Returns</c> (result) type.</param>
    /// <returns>The merged Success, the merged Failure, or whichever single Failure applies.</returns>
    let inline merge (addSuccess) (addFailure) (returns1 : Returns<'TSuccess1,'TMessage>) (returns2 : Returns<'TSuccess2,'TMessage>) : Returns<'TSuccess3,'TMessage> =
        match (returns1, returns2) with
        | Succeeded (s1, msgs1), Succeeded (s2, msgs2) -> Succeeded (addSuccess s1 s2, Messages.append msgs1 msgs2)
        | Failed (first, rest), Succeeded _ -> Failed (first, rest)
        | Succeeded _, Failed (first, rest) -> Failed (first, rest)
        | Failed (f1, r1), Failed (f2, r2) -> failureOf (Messages.ofList (addFailure (f1 :: r1.AsList) (f2 :: r2.AsList)))

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **   VALIDATE   ***
    // ********************

    ///// <summary>
    ///// Takes two input <c>Returns</c> (result) container of the SAME TYPE, and:
    /////
    ///// if both the <c>Returns</c> (result) containers are a Success, apply the given merging function on the Success Value of the two inputs. Their warning messages are concatenated together;
    /////
    ///// if both the <c>Returns</c> (result) containers are a Failure, their error messages are concatenated together;
    /////
    ///// otherwise the existing error messages of one of the two function and input <c>Returns</c> (result) container are propagated.
    ///// </summary>

    // <summary>
    // Merge two <c>Returns</c> (result) container, in accordance with the following criteria:
    // If both the two inputs are in a success status, returns the first Success (merging any of their warning messages, if any).
    // If both the two inputs are in a failure status, returns a failure value, merging their error messages.
    // Otherwise propagate the Success status of any of the two inputs.
    // </summary>
    //let inline validate (returns1 : Returns<'TSuccess,'TMessage>) (returns2 : Returns<'TSuccess,'TMessage>) =
    //    match (returns1, returns2) with
    //    | Success (s1,msgs1), Success (_,msgs2) -> Success ( s1, msgs1@msgs2 )
    //    | Failed _, Success (s2,msgs2)  -> Success (s2,msgs2)
    //    | Success (s1,msgs1) , Failure _ -> Success (s1,msgs1)
    //    | Failure f1, Failure f2 -> Failure (f1 @ f2)

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **     FOLD      ***
    // ********************

    /// <summary>
    /// Collects a sequence of <c>Returns</c> (result) container and accumulates their values .
    /// If the sequence contains successes only, any warning messages will be folded together and propagated as an success.
    /// If the sequence contains one or more errors, all the error messages will be folded together and propagated as an error.
    /// </summary>
    /// <param name="folder">Combines the running success state with each element's success value.</param>
    /// <param name="state">The initial (seed) <c>Returns</c> value the fold starts from.</param>
    /// <param name="returns">The sequence of <c>Returns</c> values to fold over.</param>
    /// <returns>The final accumulated Success (all warnings collected, in order), or Failure (all errors collected, in order) once any element fails.</returns>
    let inline fold (folder: 'SuccessState->'TSuccess->'SuccessState) (state: Returns<'SuccessState,'Message>) (returns : Returns<'TSuccess,'Message> seq ) =
        // Warnings or errors are appended to a list built in order; the running state is kept in mutable locals,
        // so nothing is allocated per element beyond the messages themselves.
        // `succeeding` is true while still folding a Success; once any element fails it turns false, and from
        // then on `messages` holds the errors only.
        use e = returns.GetEnumerator()
        let mutable succeeding = true
        let mutable current = Unchecked.defaultof<'SuccessState>
        let mutable messages = ListCollector<'Message>()
        match state with
        | Succeeded (s, msgs) -> current <- s; Messages.addTo (&messages, msgs)
        | Failed (first, rest) ->
            succeeding <- false
            messages.Add first
            Messages.addTo (&messages, rest)
        while e.MoveNext() do
            match e.Current with
            // After a failure, successful elements contribute nothing.
            | Succeeded (v, NoMessages) -> if succeeding then current <- folder current v
            | Succeeded (v, msgs) ->
                if succeeding then
                    current <- folder current v
                    Messages.addTo (&messages, msgs)
            | Failed (first, rest) ->
                // The first failure discards the warnings collected so far: only errors are reported.
                if succeeding then
                    succeeding <- false
                    messages <- ListCollector<'Message>()
                messages.Add first
                Messages.addTo (&messages, rest)
        if succeeding then Succeeded (current, Messages.ofList (messages.Close()))
        else Failure (messages.Close())

    /// <summary>
    /// Threads a state through a sequence of items, one sequential step per item (a monadic fold, "foldM"): each step
    /// receives the current state and the next item and returns the next state as a <c>Returns</c>, possibly with
    /// warnings. STOPS AT THE FIRST FAILING STEP; the remaining items are not visited.
    /// </summary>
    /// <remarks>
    /// <para>This is the direct way to write a marching/iterative calculation that raises warnings along the way, with
    /// no accumulated value to re-assign. Each warning is added once, whatever the number of steps.</para>
    /// <para>Warnings come out in chronological order (step 1's first), like a <c>for</c> loop inside
    /// <c>returns { }</c>. On failure, the Failure carries the warnings of the earlier steps followed by the failing step's errors.</para>
    /// </remarks>
    /// <param name="step">Computes the next state from the current state and an item.</param>
    /// <param name="initial">The state before the first item.</param>
    /// <param name="items">The items to step through, in order.</param>
    /// <returns>A Success of the final state with every step's warnings in order, or a Failure with the earlier warnings followed by the first failing step's errors.</returns>
    let inline foldSteps (step: 'State -> 'T -> Returns<'State,'TMessage>) (initial: 'State) (items: 'T seq) : Returns<'State,'TMessage> =
        use e = items.GetEnumerator()
        let mutable state = initial
        let mutable warnings = ListCollector<'TMessage>()
        let mutable failure = None
        while failure.IsNone && e.MoveNext() do
            match step state e.Current with
            | Succeeded (next, NoMessages) -> state <- next
            | Succeeded (next, msgs) ->
                state <- next
                Messages.addTo (&warnings, msgs)
            | Failed (first, rest) -> failure <- Some (failureAfter (Messages.ofList (warnings.Close())) first rest)
        match failure with
        | Some f -> f
        | None   -> Succeeded (state, Messages.ofList (warnings.Close()))

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **      TEE      ***
    // ********************

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, it executes the given Success function on the (Success) Value and on its warning messages.
    ///
    /// if it is a Failure, it executes the given Failure function on the error messages.
    ///
    /// NOTE: the input <c>Returns</c> (result) containe is propagated unchanged.
    /// </summary>
    /// <param name="fSuccess">Side-effecting function invoked with (value, warnings) on Success.</param>
    /// <param name="fFailure">Side-effecting function invoked with the errors on Failure.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The original <paramref name="returns"/>, unchanged.</returns>
    let inline eitherTee fSuccess fFailure (returns : Returns<'TSuccess,'TMessage>) =
        // Runs `f` purely for its side effect, then discards its result and hands back the original `x` -
        // this is what makes `eitherTee` (and successTee/failureTee below) pass-through/transparent.
        let tee f x = f x; x;
        tee (either fSuccess fFailure) returns

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container and executes the given Success function on the (Success) Value and on its warning messages only.
    ///
    /// NOTE: the input <c>Returns</c> (result) containe is propagated unchanged.
    /// </summary>
    /// <remarks>Do not call it at every step of a loop that accumulates warnings: each call reads the whole warning collection (cost quadratic in the steps). Collect first and log once, or match <c>Succeeded</c>/<c>Failed</c>.</remarks>
    /// <param name="successFunction">Side-effecting function invoked with (value, warnings) on Success; ignored on Failure.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The original <paramref name="returns"/>, unchanged.</returns>
    let successTee successFunction (returns : Returns<'TSuccess,'TMessage>) =
        eitherTee successFunction ignore returns

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container and executes the given Failure function on the Error Messages only.
    ///
    /// NOTE: the input <c>Returns</c> (result) container is propagated unchanged.
    /// </summary>
    /// <param name="failureFunction">Side-effecting function invoked with the errors on Failure; ignored on Success.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The original <paramref name="returns"/>, unchanged.</returns>
    let failureTee failureFunction (returns : Returns<'TSuccess,'TMessage>) =
        eitherTee ignore failureFunction returns

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **     LOG       ***
    // ********************

    /// <summary>
    /// Takes an input <c>Returns</c> (result) container, and:
    ///
    /// if it is a Success, perform a log action on the Success Value, along with its Warning Messages (if any), with the given "logSuccess" function;
    ///
    /// if it is a Failure, perform a log action on the Error Messages with the given "logFailure" function.
    /// </summary>
    /// <param name="logger">The sink that receives the formatted log line (e.g. <c>Console.WriteLine</c>, a logging framework call, etc.).</param>
    /// <param name="record">Boolean value to indicate ioif teh Log action need to be performed (TRUE) or skipped (FALSE).</param>
    /// <param name="message">A description message.</param>
    /// <param name="returns">The input <c>Returns</c> (result) type.</param>
    /// <returns>The original <paramref name="returns"/>, unchanged (logging is a side effect only).</returns>
    let log (logger: string -> unit) (record:bool) (message:string) (returns : Returns<'TSuccess,'TMessage>) =
        // Builds the two possible log lines up-front; only one of them actually gets invoked, based on the case.
        let successFunction (s, msgs) = logger (sprintf ">>> %s: Returns is a Success: %A (%A)" message s msgs)
        let failureFunction errs = logger (sprintf ">>> %s Returns is a Failure: %A" message errs)
        if record then
            // eitherTee both performs the logging side effect and passes the original value straight through.
            eitherTee successFunction failureFunction returns
        else
            // Logging disabled for this call: skip straight to returning the value unchanged.
            returns

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **    SPECIAL     **
    // ********************

    /// <summary>
    /// Compose two given (SWITCH) functions in series
    /// (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2).
    ///
    /// The given (SWITCH) functions must return a <c>Returns</c> (result) container.
    ///
    /// Note: useful for composing <c>Returns</c> (result) container sequentially.
    /// Note: this composition does not accumulate errors.
    /// Note: the infix operator version is: "&gt;=&gt;".
    /// </summary>
    /// <param name="switchFunction1">The first switch function to run.</param>
    /// <param name="switchFunction2">The second switch function to run, only if the first one succeeded.</param>
    /// <param name="value">The input value fed into <paramref name="switchFunction1"/>.</param>
    /// <returns>The result of running both switch functions in sequence, short-circuiting on the first failure.</returns>
    let inline compose
        ( switchFunction1: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>)
        ( switchFunction2: 'TSuccess2 -> Returns<'TSuccess3,'TMessage>)
        (value : 'TSuccess1) =

        match ( switchFunction1 value ) with
        // First step succeeded: run the second step and fold the first step's warnings into its result.
        // The clean step first, matched on the case: the compiler can then drop the intermediate results.
        | Succeeded (s, NoMessages) -> switchFunction2 s
        | Succeeded (s, msgs) ->
            match switchFunction2 s with
            | Succeeded (value, later) -> Succeeded (value, Messages.append msgs later)
            | Failed (first, rest) -> failureAfter msgs first rest
        // First step failed: short-circuit, the second step never runs.
        | Failed (first, rest) -> Failed (first, rest)
        (*

            Alternative code:
                value
                |> bind switchFunction1 >> bind switchFunction2

        *)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Compose two given (SWITCH) functions in parallel with an AND logic
    /// (bind switchFunction1 + bind switchFunction2).
    ///
    /// The behavior of the composition shall be specified by two other additional functions:
    /// By the "addSuccess" function in case of Success of "successFunction1 returns" and "successFunction2 returns".
    /// By the "addFailure" function in case of Failure of "successFunction1 returns" and "successFunction2 returns".
    ///
    /// The given (SHWITCH) functions must return a <c>Returns</c> (result) container.
    ///
    /// Note: useful for composing <c>Returns</c> (result) container in parallel.
    /// Note: this composition may accumulate errors, if this behavior is implemented in the "addFailure" function.
    /// Note: the infix operator version is: "&amp;&amp;&amp;".
    /// </summary>
    /// <param name="addSuccess">Define the behavior of the plus (composition), in case of success of both the input sources.</param>
    /// <param name="addFailure">Define the behavior of the plus (composition), in case of failure of both the input sources.</param>
    /// <param name="switchFunction1">The first switch function to run against <paramref name="value"/>.</param>
    /// <param name="switchFunction2">The second switch function to run against <paramref name="value"/>.</param>
    /// <param name="value">The shared input value fed into both switch functions.</param>
    /// <returns>The merged Success, the merged Failure, or whichever single Failure applies.</returns>
    let inline plus addSuccess addFailure switchFunction1 switchFunction2 value =
        // Both switch functions are always invoked against the same value (neither short-circuits the other),
        // which is what makes this a "parallel" (as opposed to sequential/bind-style) composition.
        match (switchFunction1 value, switchFunction2 value) with
        | Succeeded (s1, msgs1), Succeeded (s2, msgs2) -> Succeeded (addSuccess s1 s2, Messages.append msgs1 msgs2)
        | Failed (first, rest), Succeeded _ -> Failed (first, rest)
        | Succeeded _, Failed (first, rest) -> Failed (first, rest)
        | Failed (f1, r1), Failed (f2, r2) -> failureOf (Messages.ofList (addFailure (f1 :: r1.AsList) (f2 :: r2.AsList)))

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Applies the given "dead-end function" to a "value" and return the input "value" ignoring the results of the given function.
    /// ("&gt;=&gt; toSwitchFunction" is exactly the same as "&gt;&gt; map").
    /// </summary>
    /// <param name="successFunction">The side-effecting function to run against <paramref name="value"/>; its result is discarded.</param>
    /// <param name="value">The value to pass through unchanged.</param>
    /// <returns><paramref name="value"/>, unchanged.</returns>
    let tee (successFunction: 'TSuccess1 -> 'TSuccess2) (value: 'TSuccess1) =
        successFunction value |> ignore
        value

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Creates two lists by classifying the values depending on whether they were wrapped with Ok or Error.
    /// </summary>
    /// <param name="returns">The list of <c>Returns</c> values to partition.</param>
    /// <returns>
    /// A tuple with both resulting lists, Oks are in the first list.
    /// </returns>
    let partition (returns: list<Returns<'TSuccess, 'TMessage>>) =
        // Tail-recursive single pass, building both accumulator lists in reverse order as it goes.
        let rec loop ((acc1, acc2) as acc) = function
            | [] -> acc
            | x::xs ->
                match x with
                | Success (v,msgs) -> loop ((v,msgs)::acc1, acc2) xs
                | Failure e -> loop (acc1, e::acc2) xs
        // The input is reversed up-front so that, combined with the reverse-prepend accumulation above,
        // both output lists come out in the original input order without a second List.rev pass at the end.
        loop ([], []) (List.rev returns)

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Takes two results and returns a tuple of the pair
    /// </summary>
    /// <param name="x1">The first <c>Returns</c> value.</param>
    /// <param name="x2">The second <c>Returns</c> value.</param>
    /// <returns>A Success of the tupled values (warnings merged) if both succeeded; otherwise the first Failure encountered (x1 takes priority over x2).</returns>
    let zip x1 x2 =
        match x1, x2 with
        | Succeeded (x1res, msgs1), Succeeded (x2res, msgs2) -> Succeeded ((x1res, x2res), Messages.append msgs1 msgs2)
        | Failed (first, rest), _ -> Failed (first, rest)
        | _, Failed (first, rest) -> Failed (first, rest)

    // -------------------------------------------------------------------------------------- //

    // -------------------------------------------------------------------------------------- //

    // ********************
    // **   TRAVERSE    ***
    // ********************

    /// <summary>
    /// Maps each element of a list through a switch function and collects results into a single Returns.
    /// ACCUMULATES ALL FAILURES (applicative semantics, does NOT stop at the first failure): the switch function runs
    /// on every element, and if any element fails, the errors of every failing element are merged, in order.
    /// </summary>
    /// <remarks>
    /// This is the right choice for validation (every defect reported in one pass). When later elements are
    /// expensive or meaningless once one has failed, use <see cref="traverseListFailFast"/> instead.
    /// </remarks>
    /// <param name="switchFunction">The function applied to each input element, producing a <c>Returns</c> per element.</param>
    /// <param name="inputs">The list of values to map and combine.</param>
    /// <returns>A Success of the list of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with every accumulated error, in order.</returns>
    let traverseList (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 list) : Returns<'TSuccess2 list,'TMessage> =
        // Values and warnings are appended to lists built in order: each is consed exactly once, with no buffer and
        // no reversed copy. After the first failure `messages` holds the errors only.
        let mutable values = ListCollector<'TSuccess2>()
        let mutable messages = ListCollector<'TMessage>()
        let mutable failed = false
        for x in inputs do
            match switchFunction x with
            // Once failed, successes contribute nothing further (their warnings are dropped).
            | Succeeded (v, NoMessages) -> if not failed then values.Add v
            | Succeeded (v, msgs) ->
                if not failed then
                    values.Add v
                    Messages.addTo (&messages, msgs)
            | Failed (first, rest) ->
                if not failed then
                    failed <- true
                    messages <- ListCollector<'TMessage>()
                messages.Add first
                Messages.addTo (&messages, rest)
        if failed then Failure (messages.Close())
        else Succeeded (values.Close(), Messages.ofList (messages.Close()))

    /// <summary>
    /// Converts a list of Returns into a Returns of a list, accumulating all errors if any element is a Failure.
    /// Equivalent to traverseList id.
    /// </summary>
    /// <param name="returns">The list of <c>Returns</c> values to sequence.</param>
    /// <returns>A Success of the list of values (warnings merged) if every element succeeded; otherwise a Failure with every accumulated error.</returns>
    let sequenceList (returns: Returns<'TSuccess,'TMessage> list) : Returns<'TSuccess list,'TMessage> =
        // No per-element transformation needed - traversing with `id` is exactly "sequence".
        traverseList id returns

    /// <summary>
    /// Maps each element of a list through a switch function and collects results into a single Returns,
    /// STOPPING AT THE FIRST FAILURE (sequential semantics, like chaining with <c>&gt;&gt;=</c>): the switch function
    /// is not invoked on any element after the first failing one.
    /// </summary>
    /// <remarks>
    /// The sequential counterpart of <see cref="traverseList"/>, for computations where continuing past a failure is
    /// wasted work. Do not use it for validation: callers would see one defect at a time. As with a <c>for</c> loop
    /// inside <c>returns { }</c>, the warnings collected before the failure are kept: the Failure carries them (in
    /// element order) followed by the errors of the failing element.
    /// </remarks>
    /// <param name="switchFunction">The function applied to each input element, producing a <c>Returns</c> per element.</param>
    /// <param name="inputs">The list of values to map and combine.</param>
    /// <returns>A Success of the list of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with the earlier warnings followed by the first failing element's errors.</returns>
    let traverseListFailFast (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 list) : Returns<'TSuccess2 list,'TMessage> =
        let mutable values = ListCollector<'TSuccess2>()
        let mutable warnings = ListCollector<'TMessage>()
        let mutable failure = None
        let mutable remaining = inputs
        while failure.IsNone && not remaining.IsEmpty do
            match switchFunction remaining.Head with
            | Succeeded (v, NoMessages) -> values.Add v
            | Succeeded (v, msgs) ->
                values.Add v
                Messages.addTo (&warnings, msgs)
            // Short-circuit: the rest of the list is never visited.
            | Failed (first, rest) -> failure <- Some (failureAfter (Messages.ofList (warnings.Close())) first rest)
            remaining <- remaining.Tail
        match failure with
        | Some f -> f
        | None   -> Succeeded (values.Close(), Messages.ofList (warnings.Close()))

    /// <summary>
    /// Array counterpart of <see cref="traverseList"/>: maps each element through a switch function and collects the
    /// results into a single Returns of an array. ACCUMULATES ALL FAILURES (does NOT stop at the first failure).
    /// </summary>
    /// <remarks>
    /// Writes the mapped values straight into a pre-sized result array, avoiding the intermediate (reversed) value
    /// list that <c>traverseList</c> builds and then reverses; worthwhile on hot paths and large inputs. Each call to
    /// the switch function still allocates its own <c>Returns</c>.
    /// </remarks>
    /// <param name="switchFunction">The function applied to each input element, producing a <c>Returns</c> per element.</param>
    /// <param name="inputs">The array of values to map and combine.</param>
    /// <returns>A Success of the array of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with every accumulated error, in order.</returns>
    let traverseArray (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 array) : Returns<'TSuccess2 array,'TMessage> =
        let values : 'TSuccess2 array = Array.zeroCreate inputs.Length
        let mutable messages = ListCollector<'TMessage>()
        let mutable failed = false
        for i in 0 .. inputs.Length - 1 do
            match switchFunction inputs.[i] with
            | Succeeded (v, NoMessages) -> if not failed then values.[i] <- v
            | Succeeded (v, msgs) ->
                if not failed then
                    values.[i] <- v
                    Messages.addTo (&messages, msgs)
            // Keep going after a failure, so that every failing element contributes its errors.
            | Failed (first, rest) ->
                if not failed then
                    failed <- true
                    messages <- ListCollector<'TMessage>()
                messages.Add first
                Messages.addTo (&messages, rest)
        if failed then Failure (messages.Close())
        else Succeeded (values, Messages.ofList (messages.Close()))

    /// <summary>
    /// Array counterpart of <see cref="traverseListFailFast"/>: maps each element through a switch function and
    /// collects the results into a single Returns of an array, STOPPING AT THE FIRST FAILURE.
    /// </summary>
    /// <remarks>
    /// Same semantics as <c>traverseListFailFast</c> (earlier warnings are kept, followed by the failing element's
    /// errors); same allocation advantage as <see cref="traverseArray"/>. Do not use it for validation.
    /// </remarks>
    /// <param name="switchFunction">The function applied to each input element, producing a <c>Returns</c> per element.</param>
    /// <param name="inputs">The array of values to map and combine.</param>
    /// <returns>A Success of the array of mapped values (all warnings merged, in order) if every element succeeded; otherwise a Failure with the earlier warnings followed by the first failing element's errors.</returns>
    let traverseArrayFailFast (switchFunction: 'TSuccess1 -> Returns<'TSuccess2,'TMessage>) (inputs: 'TSuccess1 array) : Returns<'TSuccess2 array,'TMessage> =
        let values : 'TSuccess2 array = Array.zeroCreate inputs.Length
        let mutable warnings = ListCollector<'TMessage>()
        let mutable failure = None
        let mutable i = 0
        while failure.IsNone && i < inputs.Length do
            match switchFunction inputs.[i] with
            | Succeeded (v, NoMessages) -> values.[i] <- v
            | Succeeded (v, msgs) ->
                values.[i] <- v
                Messages.addTo (&warnings, msgs)
            | Failed (first, rest) -> failure <- Some (failureAfter (Messages.ofList (warnings.Close())) first rest)
            i <- i + 1
        match failure with
        | Some f -> f
        | None   -> Succeeded (values, Messages.ofList (warnings.Close()))

    // -------------------------------------------------------------------------------------- //

    // ********************
    // ** VALIDATE ALL  ***
    // ********************

    /// <summary>
    /// Runs every validator in the list against the same input value and collects ALL errors and warnings.
    /// Each validator must return a <c>Returns&lt;unit,'TMessage&gt;</c> — unit on success, messages on warning/failure.
    /// If every validator succeeds, returns a Success of the original value with all warnings merged.
    /// If any validator fails, returns a Failure with every accumulated error (no short-circuiting).
    /// </summary>
    /// <param name="validators">The independent validators to run against <paramref name="value"/>.</param>
    /// <param name="value">The value being validated; also the value returned on overall success.</param>
    /// <returns>A Success of <paramref name="value"/> with every warning merged, or a Failure with every error merged.</returns>
    let validateAll (validators: ('TSuccess -> Returns<unit,'TMessage>) list) (value: 'TSuccess) : Returns<'TSuccess,'TMessage> =
        // Every validator runs unconditionally against the same value (no short-circuiting), so all of
        // them get a chance to report a problem. Single pass: warnings and errors are accumulated separately,
        // without materializing the list of intermediate results.
        let mutable warnings = ListCollector<'TMessage>()
        let mutable errors = ListCollector<'TMessage>()
        let mutable failed = false
        for validator in validators do
            match validator value with
            | Succeeded (_, NoMessages) -> ()
            | Succeeded (_, msgs) -> Messages.addTo (&warnings, msgs)
            | Failed (first, rest) ->
                failed <- true
                errors.Add first
                Messages.addTo (&errors, rest)
        if failed then Failure (errors.Close())
        else Succeeded (value, Messages.ofList (warnings.Close()))

    // -------------------------------------------------------------------------------------- //

    /// <summary>
    /// Infix/operator forms of the core <c>Returns</c> combinators, auto-opened alongside the <c>Returns</c> module.
    /// </summary>
    [<AutoOpen>]
    module Operators =

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// Applies the given (SWITCH) function
        /// to the Success Value of the given input <c>Returns</c> (result) container,
        /// if the input container is in a Succeeded status,
        /// otherwise
        /// the existing errors of the input container are propagated.
        ///
        /// The given (SWITCH) function must return a <c>Returns</c> (result) container.
        ///
        /// Note: useful for composing <c>Returns</c> (result) container sequentially.
        /// Note: this bind does not accumulate errors.
        /// Note: this is the infix operator version of "Results.bind".
        /// </summary>
        /// <param name="returns">The input <c>Returns</c> (result) container.</param>
        /// <param name="successFunction">The switch function to bind with.</param>
        /// <returns>The result of <c>Returns.bind successFunction returns</c>.</returns>
        let inline (>>=) returns ([<InlineIfLambda>] successFunction) =
            bind successFunction returns
            (*
            static member
                ( >>= ) : returns:Returns<'a,'b> *
                        successFunction:('a -> Returns<'c,'b>) -> Returns<'c,'b>
            *)

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// This is the infix operator version of "Results.compose".
        /// Compose two given (SWITCH) functions in series (RIGHT COMPOSITION)
        /// (i.e.: bind switchFunction1 &gt;&gt; bind switchFunction2).
        ///
        /// The given (SWITCH) functions must return a <c>Returns</c> (result) container.
        ///
        /// Note: useful for composing <c>Returns</c> (result) container sequentially.
        /// Note: this composition does not accumulate errors.
        /// </summary>
        /// <param name="switchFunction1">The first switch function to run.</param>
        /// <param name="switchFunction2">The second switch function to run, only if the first one succeeded.</param>
        /// <returns>A single function equivalent to running <paramref name="switchFunction1"/> then <paramref name="switchFunction2"/> in sequence.</returns>
        let inline (>=>) switchFunction1 switchFunction2 =
            compose switchFunction1 switchFunction2
        (*
        static member
            ( >=> ) : switchFunction1:('a -> Returns<'b,'c>) *
                    switchFunction2:('b -> Returns<'d,'c>) ->
                        ('a -> Returns<'d,'c>)
        *)

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// This is the infix operator version of "Results.compose".
        /// Compose two given (SWITCH) functions in series (LEFT COMPOSITION)
        /// (i.e.: bind successFunction1 &gt;&gt; bind switchFunction2).
        ///
        /// The given (SWITCH) functions must return a <c>Returns</c> (result) container.
        ///
        /// Note: useful for composing <c>Returns</c> (result) container sequentially.
        /// Note: this composition does not accumulate errors.
        /// </summary>
        /// <param name="successFunction2">The second (right-hand) switch function, applied last.</param>
        /// <param name="successFunction1">The first (left-hand) switch function, applied first.</param>
        /// <returns>A single function equivalent to running <paramref name="successFunction1"/> then <paramref name="successFunction2"/> in sequence.</returns>
        let inline (<=<) successFunction2 successFunction1 =
            compose successFunction1 successFunction2
        (*
        static member
            ( <=< ) : switchFunction2:('a -> Returns<'b,'c>) *
                        switchFunction1:('b -> Returns<'d,'c>) ->
                        ('a -> Returns<'d,'c>)
        *)

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// This is the infix operator version of "Results.lift".
        /// Applies the given function, lifted/wrapped inside a a Success results (return) container,
        /// to the Success Value of the given input <c>Returns</c> (result) container,
        /// if the input container is in a Succeeded status,
        /// otherwise the existing error of the input container is propagated.
        /// </summary>
        /// <param name="successFunction">The plain function to lift and map with.</param>
        /// <returns>A function <c>Returns&lt;'a,'c&gt; -&gt; Returns&lt;'b,'c&gt;</c> equivalent to <c>Returns.map successFunction</c>.</returns>
        let inline (<!>) successFunction =
            map successFunction
            (*
            static member
                ( <!> ) : successFunction:('a -> 'b) * returns:Returns<'a,'c> ->
                          -> Returns<'b,'c>
            *)

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// This is the infix operator version of "Results.apply".
        /// Applies the given function, already wrapped inside a Success or Failure results (return) container,
        /// to the Success Value of the given input <c>Returns</c> (result) container,
        /// if both the containers are in a Succeeded status,
        /// otherwise the existing error of either the two (input and function) containers is propagated.
        /// </summary>
        /// <param name="wrappedSuccessFunction">The function already wrapped in a <c>Returns</c> container.</param>
        /// <returns>A function <c>Returns&lt;'a,'c&gt; -&gt; Returns&lt;'b,'c&gt;</c> equivalent to <c>Returns.apply wrappedSuccessFunction</c>.</returns>
        let inline (<*>) wrappedSuccessFunction  =
            apply wrappedSuccessFunction
            (*
            static member
                ( <*> ) : wrappedSuccessFunction:Returns<('a -> 'b),'c> * returns:Returns<'a,'c>
                          -> Returns<'b,'c>
            *)

        // -------------------------------------------------------------------------------------- //

        /// <summary>
        /// Runs two switch functions in parallel, with AND logic, on the same input.
        /// On double success the value of the first branch is kept and the warnings of both are collected;
        /// if either fails the result is a Failure, and the errors of both branches are accumulated.
        /// </summary>
        /// <param name="switchFunction1">The first switch function to run against the shared input.</param>
        /// <param name="switchFunction2">The second switch function to run against the shared input.</param>
        /// <returns>A single function running both switch functions in parallel, keeping the first Success value and concatenating errors on double failure.</returns>
        /// <param name="value">The input given to both switch functions.</param>
        let inline (&&&) switchFunction1 switchFunction2 =
            // On double-success, arbitrarily keep the first branch's value (the caller only wanted validation,
            // not a value to combine); on double-failure, concatenate both branches' error messages.
            // Same result as `plus (fun s1 _ -> s1) (@)`, but whenever the result would be structurally identical
            // to the first branch's, that value is returned as-is instead of being re-wrapped: in a long
            // `a &&& b &&& c ...` chain that is one allocation saved per operator.
            fun value ->
                match switchFunction1 value, switchFunction2 value with
                | Succeeded _ as r1, Succeeded (_, NoMessages) -> r1
                | Succeeded (s1, m1), Succeeded (_, m2) -> Succeeded (s1, Messages.append m1 m2)
                | Failed _ as r1,    Succeeded _ -> r1
                | Succeeded _,       Failed (first, rest) -> Failed (first, rest)
                | Failed (f1, r1),   Failed (f2, r2) -> Failed (f1, Messages.append r1 (Messages.append (Messages.singleton f2) r2))
            (*
            static member
                ( &&& ) : switchFunction1:('a -> Returns<'b,'c>) * switchFunction2:('a -> Returns<'d,'c>)
                          -> ('a -> Returns<'b,'c>)
            *)

// -------------------------------------------------------------------------------------- //
// -------------------------------------------------------------------------------------- //

/// <summary>
/// Computation-expression builder type that enables the <c>returns { ... }</c> syntax, giving Railway-Oriented
/// error handling (<c>let!</c>/<c>do!</c> that short-circuit on Failure, <c>and!</c> for accumulating parallel
/// validation) over the <c>Returns&lt;'TSuccess,'TMessage&gt;</c> type.
/// </summary>
[<Sealed>]
type ReturnsBuilder() =

    /// <summary>Produces the "no result" value for an empty CE block: a warning-free Success of unit.</summary>
    /// <returns>A Success of <c>()</c> with no warnings.</returns>
    member inline _.Zero() = Returns.ok()

    /// <summary>Identity hook the F# compiler uses to normalize already-<c>Returns</c>-typed expressions used in <c>let!</c>/<c>and!</c>.</summary>
    /// <param name="returns">The <c>Returns</c> value to pass through unchanged.</param>
    /// <returns><paramref name="returns"/>, unchanged.</returns>
    member inline _.Source(returns: Returns<_, _>) : Returns<_, _> = returns

    /// <summary>
    /// Identity hook for the sequence of a <c>for x in xs do ...</c> loop. Once a builder defines <c>Source</c>, the
    /// compiler applies it to <c>for</c> sequences too; without this overload, <c>for</c> loops inside
    /// <c>returns { }</c> did not compile.
    /// </summary>
    /// <param name="source">The sequence being iterated.</param>
    /// <returns><paramref name="source"/>, unchanged.</returns>
    member inline _.Source(source: seq<'T>) : seq<'T> = source

    // The members are inline, with InlineIfLambda where the function is used once, so that the lambdas the compiler
    // generates are inlined at the use site instead of being allocated as closures on every run of the CE.
    // Not on Bind and Combine: Returns.bind calls the continuation in two places, and forcing it inline copied the rest of
    // the block twice at every let! (14 of them stopped the compiler with FS0193). The compiler still inlines short ones.
    // bind keeps both calls, because the one of a step without warnings must stay a tail call (deep recursion).
    /// <summary>Implements <c>let! x = m in ...</c>: sequential (short-circuiting) binding.</summary>
    /// <param name="m">The <c>Returns</c> value being bound.</param>
    /// <param name="f">The continuation to run with the unwrapped Success value.</param>
    /// <returns>The result of <c>Returns.bind f m</c>.</returns>
    member inline _.Bind(m: Returns<'T,'M>, f: 'T -> Returns<'U,'M>) : Returns<'U,'M> = Returns.bind f m

    /// <summary>Implements <c>let! x = m in return f x</c> as a single step (used by the compiler as an optimization of Bind+Return).</summary>
    /// <param name="x">The <c>Returns</c> value being bound.</param>
    /// <param name="f">The plain (non-Returns-returning) function to map the unwrapped Success value with.</param>
    /// <returns>The result of <c>Returns.map f x</c>.</returns>
    member inline _.BindReturn(x: Returns<'T, 'U>, [<InlineIfLambda>] f: 'T -> 'R) : Returns<'R,'U> = Returns.map f x

    /// <summary>
    /// Enables the <c>and!</c> syntax for parallel binding.
    /// Both branches are evaluated independently; errors from both failures are accumulated.
    /// </summary>
    /// <param name="t1">The first parallel branch.</param>
    /// <param name="t2">The second parallel branch.</param>
    /// <returns>A Success of the tupled values (warnings merged) if both succeeded; a Failure with both branches' errors concatenated if both failed; otherwise the single Failure that occurred.</returns>
    member __.MergeSources(t1: Returns<'T1,'M>, t2: Returns<'T2,'M>) : Returns<'T1 * 'T2,'M> =
        match t1, t2 with
        // Both succeeded: tuple the values, merge the warnings.
        | Succeeded (v1, msgs1), Succeeded (v2, msgs2) -> Succeeded ((v1, v2), Messages.append msgs1 msgs2)
        // Both failed: this is what gives `and!` its error-accumulating (as opposed to short-circuiting) behavior.
        | Failed (f1, r1), Failed (f2, r2) -> Failed (f1, Messages.append r1 (Messages.append (Messages.singleton f2) r2))
        // Exactly one failed: propagate that single failure.
        | Failed (first, rest), _ -> Failed (first, rest)
        | _, Failed (first, rest) -> Failed (first, rest)

    /// <summary>
    /// Implements <c>let! a = m1 and! b = m2 return f (a, b)</c> in one step. Same result as <see cref="MergeSources"/>
    /// followed by <see cref="BindReturn"/> (warnings of both merged in order; errors of every failing branch
    /// accumulated in order), without the intermediate tuple and Success.
    /// </summary>
    /// <param name="m1">The first parallel branch.</param>
    /// <param name="m2">The second parallel branch.</param>
    /// <param name="f">The function applied to both unwrapped Success values.</param>
    /// <returns>A Success of <c>f (a, b)</c> with both branches' warnings, or the accumulated Failure.</returns>
    member inline _.Bind2Return(m1: Returns<'T1,'M>, m2: Returns<'T2,'M>, [<InlineIfLambda>] f: 'T1 * 'T2 -> 'R) : Returns<'R,'M> =
        Returns.map2 (fun a b -> f (a, b)) m1 m2

    /// <summary>
    /// Implements <c>let! a = m1 and! b = m2 and! c = m3 return f (a, b, c)</c> in one step. Same result as
    /// chained <see cref="MergeSources"/> followed by <see cref="BindReturn"/>, without the intermediate tuples and Success values.
    /// </summary>
    /// <param name="m1">The first parallel branch.</param>
    /// <param name="m2">The second parallel branch.</param>
    /// <param name="m3">The third parallel branch.</param>
    /// <param name="f">The function applied to the three unwrapped Success values.</param>
    /// <returns>A Success of <c>f (a, b, c)</c> with every branch's warnings, or the accumulated Failure.</returns>
    member inline _.Bind3Return(m1: Returns<'T1,'M>, m2: Returns<'T2,'M>, m3: Returns<'T3,'M>, [<InlineIfLambda>] f: 'T1 * 'T2 * 'T3 -> 'R) : Returns<'R,'M> =
        Returns.map3 (fun a b c -> f (a, b, c)) m1 m2 m3

    /// <summary>Implements <c>return x</c>: wraps a plain value in a warning-free Success.</summary>
    /// <param name="x">The value to wrap.</param>
    /// <returns>The result of <c>Returns.ok x</c>.</returns>
    member inline _.Return(x) = Returns.ok x

    /// <summary>Implements <c>return! m</c>: returns an already-<c>Returns</c>-typed value as-is.</summary>
    /// <param name="x">The <c>Returns</c> value to return directly.</param>
    /// <returns><paramref name="x"/>, unchanged.</returns>
    member inline _.ReturnFrom(x) = x

    /// <summary>Implements sequencing of two statements in the CE body (e.g. <c>do! a; b</c>): runs <paramref name="a"/>, and if it succeeds, continues with <paramref name="b"/>.</summary>
    /// <param name="a">The first (unit-typed) computation to run.</param>
    /// <param name="b">The continuation to run if <paramref name="a"/> succeeded.</param>
    /// <returns>The result of <c>Returns.bind b a</c>.</returns>
    member inline _.Combine (a: Returns<unit,'M>, b: unit -> Returns<'T,'M>) : Returns<'T,'M> = Returns.bind b a

    /// <summary>Delays evaluation of a CE block's body until it is actually run, as required by the CE machinery.</summary>
    /// <param name="f">The thunk wrapping the delayed computation.</param>
    /// <returns><paramref name="f"/>, unchanged.</returns>
    member inline _.Delay([<InlineIfLambda>] f: unit -> 'R) = f

    /// <summary>Forces evaluation of a delayed computation produced by <see cref="Delay"/>.</summary>
    /// <param name="f">The thunk to invoke.</param>
    /// <returns>The result of invoking <paramref name="f"/>.</returns>
    member inline _.Run([<InlineIfLambda>] f: unit -> 'R) = f ()

    /// <summary>Implements <c>try ... with ...</c> inside the CE.</summary>
    /// <param name="body">The protected computation.</param>
    /// <param name="handler">The exception handler, invoked if <paramref name="body"/> throws.</param>
    /// <returns>The result of <paramref name="body"/>, or of <paramref name="handler"/> if an exception was thrown and caught.</returns>
    member __.TryWith (body, handler) =
        try
            body()
        with
        | e -> handler e

    /// <summary>Implements <c>try ... finally ...</c> inside the CE.</summary>
    /// <param name="body">The protected computation.</param>
    /// <param name="compensation">The cleanup action, always run whether or not <paramref name="body"/> threw.</param>
    /// <returns>The result of <paramref name="body"/>.</returns>
    member __.TryFinally (body, compensation) =
        try
            body()
        finally
            compensation()

    /// <summary>Implements <c>use d = ... in body d</c>: ensures <paramref name="d"/> is disposed after <paramref name="body"/> completes, mirroring the standard <c>IDisposable</c> "use" pattern.</summary>
    /// <param name="d">The disposable resource (possibly null, which is tolerated).</param>
    /// <param name="body">The computation that uses the resource.</param>
    /// <returns>The result of running <paramref name="body"/> with <paramref name="d"/>, disposing it afterwards.</returns>
    member x.Using(d:#IDisposable, body) =
        let returns = fun () -> body d
        x.TryFinally (returns, fun () ->
            match d with
            | null -> ()
            | d -> d.Dispose())

    /// <summary>Implements <c>while guard do body</c> inside the CE, accumulating warnings from every iteration and stopping (propagating the error) at the first Failure.</summary>
    /// <param name="guard">The loop condition, re-checked before each iteration.</param>
    /// <param name="body">The loop body; must produce a <c>Returns&lt;unit,'TMessage&gt;</c> each iteration.</param>
    /// <returns>A Success of unit with every iteration's warnings collected (in order) if the loop ran to completion; otherwise the first Failure encountered, with all warnings collected up to that point prepended to its errors.</returns>
    member _.While (guard, body) =
        // Iterative (not recursive): a recursive formulation via Returns.bind would grow the call
        // stack by one frame per loop iteration and overflow on long-running `while` loops.
        // The warnings of every iteration are appended to one list, built in order.
        let mutable warnings = ListCollector<'TMessage>()
        // Once set, `failure` holds the terminal Failure result and the loop condition below stops iterating.
        let mutable failure : Returns<unit,'TMessage> option = None
        while failure.IsNone && guard () do
            match body () with
            // Iteration succeeded (with possibly some warnings): fold its warnings into the running total and keep looping.
            | Succeeded ((), NoMessages) -> ()
            | Succeeded ((), msgs) -> Messages.addTo (&warnings, msgs)
            // Iteration failed: capture the failure (prefixed with every warning collected so far) and stop looping.
            | Failed (first, rest) -> failure <- Some (failureAfter (Messages.ofList (warnings.Close())) first rest)
        match failure with
        | Some f -> f
        | None   -> Succeeded ((), Messages.ofList (warnings.Close()))

    /// <summary>Implements <c>for x in s do body</c> inside the CE by translating it into a <see cref="While"/> loop driven by the sequence's enumerator (itself disposed via <see cref="Using"/>).</summary>
    /// <param name="s">The sequence to iterate over.</param>
    /// <param name="body">The loop body, invoked once per element.</param>
    /// <returns>The result of the equivalent <see cref="While"/> loop over the sequence's enumerator.</returns>
    member x.For(s:seq<_>, body) =
        x.Using(s.GetEnumerator(), fun enum ->
            x.While(enum.MoveNext,
                x.Delay(fun () -> body enum.Current)))

/// <summary>
/// Module hosting the single, shared <see cref="ReturnsBuilder"/> instance used to enter the <c>returns { ... }</c> computation expression.
/// </summary>
[<AutoOpen>]
module ReturnsBuilder =
    /// <summary>
    /// Wraps computations in an error handling computation expression.
    /// </summary>
    /// <returns>The builder instance behind <c>returns { }</c>.</returns>
    let returns = ReturnsBuilder()

// ****************************************************************************************************** //
// ****************************************************************************************************** //

