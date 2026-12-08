// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests for the Messages collection.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>Tests of the Messages collection.</summary>
module MessagesTests

open Expecto
open Microsoft.FSharp.Core.CompilerServices
open ROP

/// <summary>Reads a collection back through <c>Messages.addTo</c>, the way the loops of the library do.</summary>
/// <param name="messages">The collection.</param>
/// <returns>The messages in order.</returns>
let private collected (messages: Messages<'M>) =
    let mutable collector = ListCollector<'M>()
    Messages.addTo (&collector, messages)
    collector.Close()

/// <summary>Test suite: Messages.</summary>
let messagesTests =
    testList "Messages - rope collection" [

        testProperty "append is list concatenation" <| fun (a: int list) (b: int list) ->
            let joined = Messages.append (Messages.ofList a) (Messages.ofList b)
            Messages.toList joined = a @ b && joined.Count = a.Length + b.Length

        testProperty "equality and hash ignore how the collection was built" <| fun (items: int list) ->
            let oneByOne = items |> List.fold (fun acc x -> Messages.add x acc) Messages.empty
            let atOnce = Messages.ofList items
            oneByOne = atOnce && hash oneByOne = hash atOnce

        testProperty "any mix of add, append and ofList reads, compares and counts like the list" <| fun (parts: (bool * int list) list) ->
            // Builds the same content twice: as a list and as a tree of every node kind.
            let expected = parts |> List.collect snd
            let built =
                parts
                |> List.fold (fun acc (oneByOne, items) ->
                    if oneByOne then items |> List.fold (fun a x -> Messages.add x a) acc
                    else Messages.append acc (Messages.ofList items)) Messages.empty
            let nested = Messages.append built built
            Messages.toList built = expected
            && built.Count = expected.Length
            && built.IsEmpty = expected.IsEmpty
            && built = Messages.ofList expected
            && hash built = hash (Messages.ofList expected)
            && Messages.toList nested = expected @ expected
            && collected built = expected
            && Messages.toList (Messages.map string built) = List.map string expected

        test "equal results built in different ways are equal Returns" {
            let chained : Returns<int, string> =
                Returns.warn "a" 1 |> Returns.bind (fun v -> Returns.warn "b" v) |> Returns.warnIf (fun _ -> true) "c"
            Expect.equal chained (Success (1, [ "a"; "b"; "c" ])) "tree equals list"
            Expect.equal (hash chained) (hash (Success (1, [ "a"; "b"; "c" ]) : Returns<int, string>)) "same hash"
        }

        test "null messages are kept" {
            let r : Returns<int, string> = Returns.warn null 1 |> Returns.warnIf (fun _ -> true) null
            Expect.equal r (Success (1, [ null; null ])) "nulls"
        }

        test "empty, singleton and display" {
            Expect.isTrue Messages.empty<string>.IsEmpty "empty"
            Expect.equal (Messages.toList (Messages.singleton "a")) [ "a" ] "singleton"
            Expect.equal (sprintf "%A" (Messages.ofList [ 1; 2 ])) "[1; 2]" "printed like a list"
            Expect.notEqual (Messages.ofList [ 1; 2 ]) (Messages.ofList [ 2; 1 ]) "order matters"
        }

        test "a very deep rope is built and read without stack overflow" {
            let deep = Seq.fold (fun acc x -> Messages.add x acc) Messages.empty (seq { 1 .. 500_000 })
            Expect.equal deep.Count 500_000 "count"
            Expect.equal (Messages.toList deep) [ 1 .. 500_000 ] "order"
        }
    ]
