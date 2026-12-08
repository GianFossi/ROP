// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests for the traversals, `require` and `ofString` of the Result and Option extensions.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>Tests of the Result, Option and Choice extension functions.</summary>
module ExtensionsTests

open Expecto

/// <summary>Test suite: traversals and post-conditions added in 2.0.0.</summary>
let extensionsTests =
    // Fails on negative numbers and records which items were evaluated.
    let check (seen: ResizeArray<int>) (x: int) : Result<int, string> =
        seen.Add x
        if x < 0 then Error $"negative {x}" else Ok (x * 10)
    testList "Extensions - Result and Option traversals, require, ofString" [

        test "Result.traverseList keeps the input order" {
            Expect.equal (Result.traverseList (check (ResizeArray())) [ 1; 2; 3 ]) (Ok [ 10; 20; 30 ]) "values"
            Expect.equal (Result.traverseList (check (ResizeArray())) []) (Ok []) "empty"
        }

        test "Result.traverseList stops at the first error" {
            let seen = ResizeArray()
            Expect.equal (Result.traverseList (check seen) [ 1; -2; 3; -4 ]) (Error "negative -2") "first error"
            Expect.equal (List.ofSeq seen) [ 1; -2 ] "items after the failure are not evaluated"
        }

        test "Result.traverseListAll evaluates everything and reports every error in order" {
            let seen = ResizeArray()
            Expect.equal (Result.traverseListAll (check seen) [ 1; -2; 3; -4 ]) (Error [ "negative -2"; "negative -4" ]) "errors"
            Expect.equal (List.ofSeq seen) [ 1; -2; 3; -4 ] "all evaluated"
            Expect.equal (Result.traverseListAll (check (ResizeArray())) [ 1; 2 ]) (Ok [ 10; 20 ]) "values"
        }

        test "Result.sequenceList" {
            let good : Result<int, string> list = [ Ok 1; Ok 2 ]
            let bad : Result<int, string> list = [ Ok 1; Error "a"; Error "b" ]
            Expect.equal (Result.sequenceList good) (Ok [ 1; 2 ]) "all Ok"
            Expect.equal (Result.sequenceList bad) (Error "a") "first error"
        }

        test "Result.require" {
            let positive x = x > 0
            Expect.equal (Result.require positive "no" (Ok 1)) (Ok 1) "satisfied"
            Expect.equal (Result.require positive "no" (Ok -1)) (Error "no") "violated"
            Expect.equal (Result.require positive "no" (Error "earlier")) (Error "earlier") "an Error is untouched"
        }

        test "Option.traverseList and sequenceList" {
            let even x = if x % 2 = 0 then Some (x / 2) else None
            Expect.equal (Option.traverseList even [ 2; 4 ]) (Some [ 1; 2 ]) "all Some"
            Expect.equal (Option.traverseList even [ 2; 3 ]) None "one None"
            Expect.equal (Option.sequenceList [ Some 1; Some 2 ]) (Some [ 1; 2 ]) "sequence"
            Expect.equal (Option.sequenceList [ Some 1; None ]) None "sequence with None"
            Expect.equal (Option.sequenceList ([] : int option list)) (Some []) "empty"
        }

        test "Option.ofString" {
            Expect.equal (Option.ofString null) None "null"
            Expect.equal (Option.ofString "") None "empty"
            Expect.equal (Option.ofString " \t ") None "white space"
            Expect.equal (Option.ofString " a ") (Some " a ") "content is not trimmed"
        }

        test "large lists do not overflow the stack" {
            let many = List.init 200_000 id
            Expect.equal (Result.traverseListAll (fun x -> Ok x : Result<int, string>) many) (Ok many) "traverseListAll"
            Expect.equal (Option.traverseList Some many) (Some many) "Option.traverseList"
        }
    ]
