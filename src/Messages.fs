// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Message collection with constant-time append and concatenation (a rope), read in order.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: A union: the empty collection is a constant the compiler can see through, and no wrapper is allocated.
// 09/12/2026: Loops build their lists in order with ListCollector: no reversed copy, faster when there are no messages.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

namespace ROP

open System
open System.Collections
open System.Collections.Generic
open Microsoft.FSharp.Core.CompilerServices

/// <summary>
/// An immutable, ordered collection of messages. Adding and concatenating cost O(1); reading is O(n). Two collections
/// are equal when they hold equal messages in the same order, however they were built.
/// </summary>
/// <remarks>The cases are the internal tree; use the functions of the <c>Messages</c> module.</remarks>
[<CustomEquality; CustomComparison; StructuredFormatDisplay("{AsList}")>]
type Messages<'M> =
    /// <summary>No messages.</summary>
    | NoMessages
    /// <summary>One message.</summary>
    | Single of message: 'M
    /// <summary>The messages of a list.</summary>
    | Many of messages: 'M list
    /// <summary>Earlier messages followed by one more.</summary>
    | Added of earlier: Messages<'M> * latest: 'M
    /// <summary>Two collections, one after the other.</summary>
    | Joined of first: Messages<'M> * second: Messages<'M>

    /// <summary>The messages as a list, in order.</summary>
    member this.AsList : 'M list =
        match this with
        | NoMessages -> []
        | Single message -> [ message ]
        | Many messages -> messages
        | _ ->
            // Read from the last message to the first, consing, with an explicit stack: no reversal, and a very
            // deep tree cannot overflow the call stack. The stack is only needed for concatenations.
            let mutable result = []
            let mutable pending : Stack<Messages<'M>> = null
            let mutable node = this
            let mutable reading = true
            while reading do
                let mutable finished = true
                match node with
                | Added (earlier, latest) ->
                    result <- latest :: result
                    node <- earlier
                    finished <- false
                | Joined (first, second) ->
                    if isNull pending then pending <- Stack<Messages<'M>>()
                    pending.Push first
                    node <- second
                    finished <- false
                | Single message -> result <- message :: result
                | Many messages -> result <- messages @ result
                | NoMessages -> ()
                if finished then
                    if isNull pending || pending.Count = 0 then reading <- false
                    else node <- pending.Pop()
            result

    /// <summary>The collection with no messages.</summary>
    static member Empty : Messages<'M> = NoMessages

    /// <summary>Whether the collection has no messages.</summary>
    member this.IsEmpty =
        match this with
        | NoMessages
        | Many [] -> true
        | _ -> false

    /// <summary>Number of messages (reads the collection).</summary>
    member this.Count =
        match this with
        | NoMessages -> 0
        | Single _ -> 1
        | _ -> List.length this.AsList

    /// <summary>Equality of the content, in order.</summary>
    /// <param name="that">The other collection.</param>
    /// <returns>Whether both hold equal messages.</returns>
    member private this.SameAs(that: Messages<'M>) =
        let rec same (a: 'M list) (b: 'M list) =
            match a, b with
            | [], [] -> true
            | x :: xs, y :: ys -> Unchecked.equals x y && same xs ys
            | _ -> false
        obj.ReferenceEquals(this, that) || same this.AsList that.AsList

    /// <summary>Equality of the content, in order.</summary>
    /// <param name="other">The object to compare with.</param>
    /// <returns>Whether <paramref name="other"/> is a collection with equal messages.</returns>
    override this.Equals(other: obj) =
        match other with
        | :? Messages<'M> as that -> this.SameAs that
        | _ -> false

    /// <summary>Hash of the content.</summary>
    /// <returns>The hash code.</returns>
    override this.GetHashCode() = Unchecked.hash this.AsList

    /// <summary>The messages formatted as an F# list.</summary>
    /// <returns>The text.</returns>
    override this.ToString() = sprintf "%A" this.AsList

    interface IEquatable<Messages<'M>> with
        member this.Equals that = this.SameAs that

    interface IComparable with
        member this.CompareTo other =
            match other with
            | :? Messages<'M> as that -> (box this.AsList :?> IComparable).CompareTo(box that.AsList)
            | _ -> invalidArg (nameof other) "Not a message collection"

    interface IReadOnlyCollection<'M> with
        member this.Count = this.Count

    interface IEnumerable<'M> with
        member this.GetEnumerator() = (Seq.ofList this.AsList).GetEnumerator()

    interface IEnumerable with
        member this.GetEnumerator() = (Seq.ofList this.AsList).GetEnumerator() :> IEnumerator

/// <summary>Functions on <c>Messages</c>.</summary>
[<RequireQualifiedAccess; CompilationRepresentation(CompilationRepresentationFlags.ModuleSuffix)>]
module Messages =

    /// <summary>The collection with no messages.</summary>
    /// <returns>The empty collection.</returns>
    let empty<'M> : Messages<'M> = NoMessages

    /// <summary>A collection with one message.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The collection.</returns>
    let inline singleton (message: 'M) : Messages<'M> = Single message

    /// <summary>A collection with the messages of a list, which is shared and not copied.</summary>
    /// <param name="messages">The messages, in order.</param>
    /// <returns>The collection.</returns>
    let inline ofList (messages: 'M list) : Messages<'M> =
        match messages with
        | [] -> NoMessages
        | _ -> Many messages

    /// <summary>A collection with the messages of a sequence, read once.</summary>
    /// <param name="messages">The messages, in order.</param>
    /// <returns>The collection.</returns>
    let ofSeq (messages: 'M seq) = ofList (List.ofSeq messages)

    /// <summary>Concatenates two collections in constant time.</summary>
    /// <param name="first">The earlier messages.</param>
    /// <param name="second">The later messages.</param>
    /// <returns>All the messages of <paramref name="first"/> followed by those of <paramref name="second"/>.</returns>
    let inline append (first: Messages<'M>) (second: Messages<'M>) : Messages<'M> =
        match first, second with
        | NoMessages, _ -> second
        | _, NoMessages -> first
        // A single message is stored in the new node itself: one object per added message.
        | _, Single message -> Added (first, message)
        | _ -> Joined (first, second)

    /// <summary>Adds a message after the existing ones, in constant time.</summary>
    /// <param name="message">The new message.</param>
    /// <param name="messages">The existing messages.</param>
    /// <returns>The extended collection.</returns>
    let inline add (message: 'M) (messages: Messages<'M>) : Messages<'M> =
        match messages with
        | NoMessages -> Single message
        | _ -> Added (messages, message)

    /// <summary>The messages as a list.</summary>
    /// <param name="messages">The collection.</param>
    /// <returns>The messages in order.</returns>
    let toList (messages: Messages<'M>) = messages.AsList

    /// <summary>Appends the messages to a list under construction, as used to accumulate in a loop.</summary>
    /// <param name="collector">The list being built.</param>
    /// <param name="messages">The messages to add.</param>
    /// <returns>Nothing: the collector is changed.</returns>
    let inline addTo (collector: byref<ListCollector<'M>>, messages: Messages<'M>) =
        match messages with
        | NoMessages -> ()
        | Single message -> collector.Add message
        | _ ->
            for message in messages.AsList do
                collector.Add message

    /// <summary>Applies a function to every message, in order.</summary>
    /// <param name="mapping">The function.</param>
    /// <param name="messages">The collection.</param>
    /// <returns>The converted collection.</returns>
    let map (mapping: 'M -> 'N) (messages: Messages<'M>) : Messages<'N> =
        match messages with
        | NoMessages -> NoMessages
        | Single message -> Single (mapping message)
        | _ -> ofList (List.map mapping messages.AsList)
