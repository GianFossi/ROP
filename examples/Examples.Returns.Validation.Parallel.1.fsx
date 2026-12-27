// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Example of applicative (parallel) validation of two parameters.
//
// REVISIONS:
//
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 08/07/2026: Script errors resolved.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Moved to examples/, library folder renamed to src/.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// ------------------------------------------------------------------------------------------------------ //

#load "../src/Messages.fs"
#load "../src/Returns.fs"

// ------------------------------------------------------------------------------------------------------ //

open ROP
// Custom operators (<!>, <*>, ...) live in a nested [<AutoOpen>] module that only auto-opens
// once its immediately-enclosing module is opened; `open ROP` alone does not reach it because
// `Returns` itself is [<RequireQualifiedAccess>].
open Returns.Operators

// ------------------------------------------------------------------------------------------------------ //

// val check1 : x:int -> Returns<int,string>
/// <summary>Prints an expression and the value it produced, so the script shows what each line returns.</summary>
/// <param name="text">The expression, as written.</param>
/// <param name="value">What it evaluated to.</param>
let show (text: string) (value: 'a) = printfn "%-62s => %O" text value

/// <summary>Rejects a negative x.</summary>
/// <param name="x">Value.</param>
/// <returns>Value or Failure.</returns>
let check1 x =
    if x >= 0
    then Returns.ok x
    else Returns.fail "x<0!"

// val check2 : y:int -> Returns<int,string>
/// <summary>Rejects a negative y.</summary>
/// <param name="y">Value.</param>
/// <returns>Value or Failure.</returns>
let check2 y =
    if y >= 0
    then Returns.ok y
    else Returns.fail "y<0!"

// val create : x:int -> y:int -> Returns<(int * int),string>
/// <summary>Builds the pair, reporting both errors.</summary>
/// <param name="x">First value.</param>
/// <param name="y">Second value.</param>
/// <returns>The pair or the errors.</returns>
let create x y = 
    fun a b -> (a,b) // Creator - val it : a:'a -> b:'b -> 'a * 'b
    <!> check1 x // Check the First Parameter x only.
    <*> check2 y // Check the Second Parameter y only.

show "create +10 +20" (create +10 +20)  // => Success: (10, 20) - 

show "create -10 +20" (create -10 +20)  // => Failure: x<0!

show "create +10 -20" (create +10 -20)  // => Failure: y<0!

show "create -10 -20" (create -10 -20)  // => Failure: x<0!; y<0!

// ------------------------------------------------------------------------------------------------------ //

// val create : x:int -> y:int -> Returns<(int * int),string>
/// <summary>Same as create with the checks applied in the opposite order.</summary>
/// <param name="x">First value.</param>
/// <param name="y">Second value.</param>
/// <returns>The pair (y, x) or the errors.</returns>
let createInv x y = 
    fun a b -> (a,b) // Creator - val it : a:'a -> b:'b -> 'a * 'b
    <!> check2 y // Check the First Parameter y only.
    <*> check1 x // Check the Second Parameter x only.

show "createInv +10 +20" (createInv +10 +20)  // => Success: (20, 10) - 

// ------------------------------------------------------------------------------------------------------ //
