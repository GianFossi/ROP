// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Scratch script loading the Result extensions.
//
// REVISIONS:
//
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Moved to examples/, library folder renamed to src/.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

#load "../src/Option.Extension.fs"
#load "../src/Result.Extension.fs"


// ------------------------------------------------------------------------------------------------------ //
// The Result extensions work on the standard Result type, with no Returns involved. Outputs are printed
// by the script and repeated here as comments.
// ------------------------------------------------------------------------------------------------------ //

// In a project the library opens this namespace for you (see src/AutoOpen.fs); a script has to do it.
open ROP.Extensions

/// <summary>Prints an expression and the value it produced.</summary>
/// <param name="text">The expression, as written.</param>
/// <param name="value">What it evaluated to.</param>
let show (text: string) (value: 'a) = printfn "%-58s => %A" text value

/// <summary>Parses a whole number, with the error as text.</summary>
/// <param name="text">The text to parse.</param>
/// <returns>Ok of the number, or Error saying what was wrong.</returns>
let parse (text: string) : Result<int, string> =
    match System.Int32.TryParse text with
    | true, n -> Ok n
    | _ -> Error (sprintf "'%s' is not a number" text)

/// <summary>Rejects a negative number.</summary>
/// <param name="n">The number.</param>
/// <returns>Ok of the number, or Error.</returns>
let nonNegative (n: int) : Result<int, string> = if n < 0 then Error "negative" else Ok n

// Recover from an Error instead of only transforming it.
show "bindError: fall back to 0" (Result.bindError (fun _ -> Ok 0) (parse "abc"))   // => Ok 0

// Chain steps with the standard bind, then accumulate the errors of two independent checks:
show "parse >> bind nonNegative" (parse "42" |> Result.bind nonNegative)             // => Ok 42
show "apply2With: both errors kept" (Result.apply2With (@) (+) (Error [ "e1" ] : Result<int, string list>) (Error [ "e2" ]))   // => Error [ "e1"; "e2" ]

// Option helper: choose a result for Some and another for None.
show "Option.either" (Option.either string (fun () -> "none") (Some 42))             // => "42"
