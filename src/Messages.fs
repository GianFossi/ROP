// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Message collection with constant-time append and concatenation (a rope), read in order.
//
// REVISIONS:
//
// 08/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

namespace ROP

open System
open System.Collections
open System.Collections.Generic

/// <summary>Tree behind <c>Messages</c>: concatenating two collections only adds a node.</summary>
[<NoEquality; NoComparison>]
type internal MessageNode<'M> =
    | Nil
    | Leaf of message: 'M
    | Chunk of messages: 'M list
    | Concat of left: MessageNode<'M> * right: MessageNode<'M>

/// <summary>
/// An immutable, ordered collection of messages. Appending and concatenating cost O(1); reading is O(n).
/// Two collections are equal when they hold equal messages in the same order, however they were built.
/// </summary>
[<Sealed; StructuredFormatDisplay("{AsList}")>]
type Messages<'M> internal (root: MessageNode<'M>, count: int) =

    // Filled on first read. A race only computes the same immutable list twice.
    let mutable cache : 'M list option = None

    static let empty = Messages<'M>(Nil, 0)

    /// <summary>The collection with no messages.</summary>
    static member Empty = empty

    /// <summary>The tree, absent when the collection is empty.</summary>
    member internal _.Root = root

    /// <summary>Number of messages, known without reading them.</summary>
    member _.Count = count

    /// <summary>Whether the collection has no messages.</summary>
    member _.IsEmpty = (count = 0)

    /// <summary>The messages in order, built on first use and then kept.</summary>
    member _.AsList : 'M list =
        match cache with
        | Some list -> list
        | None ->
            let list =
                match root with
                | Nil -> []
                | Leaf message -> [ message ]
                // A collection made from a list gives that list back, without copying.
                | Chunk messages -> messages
                | Concat _ ->
                    // The tree is visited right to left with an explicit stack, so the list is built by consing
                    // (no reversal) and a very deep tree cannot overflow the call stack.
                    let stack = Stack<MessageNode<'M>>()
                    stack.Push root
                    let mutable result = []
                    while stack.Count > 0 do
                        match stack.Pop() with
                        | Nil -> ()
                        | Leaf message -> result <- message :: result
                        | Chunk messages -> result <- messages @ result
                        | Concat (left, right) ->
                            stack.Push left
                            stack.Push right
                    result
            cache <- Some list
            list

    /// <summary>Equality of the content, in order.</summary>
    /// <param name="other">The object to compare with.</param>
    /// <returns>Whether <paramref name="other"/> is a collection with equal messages.</returns>
    override this.Equals(other: obj) =
        match other with
        | :? Messages<'M> as that -> this.Count = that.Count && List.forall2 (fun a b -> Unchecked.equals a b) this.AsList that.AsList
        | _ -> false

    /// <summary>Hash of the content.</summary>
    /// <returns>The hash code.</returns>
    override this.GetHashCode() = Unchecked.hash this.AsList

    /// <summary>The messages formatted as an F# list.</summary>
    /// <returns>The text.</returns>
    override this.ToString() = sprintf "%A" this.AsList

    interface IComparable with
        member this.CompareTo other =
            match other with
            | :? Messages<'M> as that -> (box this.AsList :?> IComparable).CompareTo(box that.AsList)
            | _ -> invalidArg (nameof other) "Not a message collection"

    interface IReadOnlyCollection<'M> with
        member _.Count = count

    interface IEnumerable<'M> with
        member this.GetEnumerator() = (Seq.ofList this.AsList).GetEnumerator()

    interface IEnumerable with
        member this.GetEnumerator() = (Seq.ofList this.AsList).GetEnumerator() :> IEnumerator

/// <summary>Functions on <c>Messages</c>.</summary>
[<RequireQualifiedAccess; CompilationRepresentation(CompilationRepresentationFlags.ModuleSuffix)>]
module Messages =

    /// <summary>The collection with no messages.</summary>
    /// <returns>The empty collection.</returns>
    let empty<'M> : Messages<'M> = Messages<'M>.Empty

    /// <summary>A collection with one message.</summary>
    /// <param name="message">The message.</param>
    /// <returns>The collection.</returns>
    let singleton (message: 'M) = Messages<'M>(Leaf message, 1)

    /// <summary>A collection with the messages of a list, which is shared and not copied.</summary>
    /// <param name="messages">The messages, in order.</param>
    /// <returns>The collection.</returns>
    let ofList (messages: 'M list) =
        match messages with
        | [] -> Messages<'M>.Empty
        | _ -> Messages<'M>(Chunk messages, List.length messages)

    /// <summary>A collection with the messages of a sequence, read once.</summary>
    /// <param name="messages">The messages, in order.</param>
    /// <returns>The collection.</returns>
    let ofSeq (messages: 'M seq) = ofList (List.ofSeq messages)

    /// <summary>Concatenates two collections in constant time.</summary>
    /// <param name="first">The earlier messages.</param>
    /// <param name="second">The later messages.</param>
    /// <returns>All the messages of <paramref name="first"/> followed by those of <paramref name="second"/>.</returns>
    let append (first: Messages<'M>) (second: Messages<'M>) =
        if first.Count = 0 then second
        elif second.Count = 0 then first
        else Messages<'M>(Concat (first.Root, second.Root), first.Count + second.Count)

    /// <summary>Adds a message after the existing ones, in constant time.</summary>
    /// <param name="message">The new message.</param>
    /// <param name="messages">The existing messages.</param>
    /// <returns>The extended collection.</returns>
    let add (message: 'M) (messages: Messages<'M>) = append messages (singleton message)

    /// <summary>The messages as a list.</summary>
    /// <param name="messages">The collection.</param>
    /// <returns>The messages in order.</returns>
    let toList (messages: Messages<'M>) = messages.AsList

    /// <summary>Applies a function to every message, in order.</summary>
    /// <param name="mapping">The function.</param>
    /// <param name="messages">The collection.</param>
    /// <returns>The converted collection.</returns>
    let map (mapping: 'M -> 'N) (messages: Messages<'M>) : Messages<'N> =
        if messages.IsEmpty then Messages<'N>.Empty else ofList (List.map mapping messages.AsList)
