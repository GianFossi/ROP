// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests for the Messages collection.
//
// REVISIONS:
//
// 08/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

module MessagesTests

open Expecto
open ROP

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
