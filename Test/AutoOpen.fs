// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     08/12/2026
// Purpose:  Tests that the library extends the FSharp.Core modules without any `open`.
//           This file must NOT open ROP or ROP.Extensions: if it stops compiling, the automatic opening is broken.
//
// REVISIONS:
//
// 08/12/2026: Start.
// 08/12/2026: Only the three modules are opened automatically.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>Checks that the Result, Option and Choice modules are opened automatically.</summary>
module AutoOpenTests

open Expecto

/// <summary>Test suite: names available without opening the namespace.</summary>
let autoOpenTests =
    let good : Result<int, string> = Ok 7
    let bad : Result<int, string> = Error "e"
    testList "AutoOpen - FSharp.Core modules are extended without any open" [

        test "functions removed from ROP are FSharp.Core's" {
            Expect.isTrue (Result.isOk good) "isOk"
            Expect.isTrue (Result.isError bad) "isError"
            Expect.equal (Result.defaultValue 0 bad) 0 "defaultValue"
            Expect.equal (Result.defaultWith String.length bad) 1 "defaultWith"
            Expect.equal (Result.toOption good) (Some 7) "toOption"
            Expect.equal (Result.mapError String.length bad) (Error 1) "mapError"
        }

        test "ROP additions sit next to them" {
            Expect.equal (Result.zip good good) (Ok (7, 7)) "Result.zip"
            Expect.equal (Option.zip (Some 1) (Some 2)) (Some (1, 2)) "Option.zip"
            Expect.equal (Choice.map ((+) 1) (Choice1Of2 1 : Choice<int, string>)) (Choice1Of2 2) "Choice.map"
        }
    ]
