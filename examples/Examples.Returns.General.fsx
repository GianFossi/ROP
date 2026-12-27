// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Examples of creating, mapping and composing Returns values.
//
// REVISIONS:
//
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 08/07/2026: Script errors resolved.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Moved to examples/, library folder renamed to src/.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// ------------------------------------------------------------------------------------------------------ //

#load "../src/Messages.fs"
#load "../src/Returns.fs"

// ------------------------------------------------------------------------------------------------------ //

open System
open ROP
// Custom operators (>>=, >=>, <=<, <!>, <*>, &&&) live in a nested [<AutoOpen>] module,
// which only auto-opens once its immediately-enclosing module is opened. `Returns` itself
// is [<RequireQualifiedAccess>] (so `open ROP` alone does not cascade into it) - hence this
// explicit open is required for the operators used below to resolve.
open Returns.Operators

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Prints an expression and the value it produced, so the script shows what each line returns.</summary>
/// <param name="text">The expression, as written.</param>
/// <param name="value">What it evaluated to.</param>
let show (text: string) (value: 'a) = printfn "%-62s => %O" text value

/// <summary>Sample value.</summary>
let value = 10

/// <summary>Builds one warning text.</summary>
/// <param name="x">Unused.</param>
/// <returns>The text.</returns>
let msg x = sprintf "Warning! The specified value is %d" value

/// <summary>Builds two warning texts.</summary>
/// <param name="x">Unused.</param>
/// <returns>The texts.</returns>
let msgs x = [ sprintf "Warning! The specified value is %d" value ; "I have added another warning!" ]

/// <summary>Sample errors.</summary>
let errs = [ "Error1!"; "Error2!"; "Error3!" ]

show "Returns.ok<int,string> value" (Returns.ok<int,string> value)  // => Success: 10 - 

show "Returns.warn<int,string> ( msg value ) value" (Returns.warn<int,string> ( msg value ) value)  // => Success: 10 - Warning! The specified value is 10

show "Returns.warnMany<int,string> ( msgs value ) value" (Returns.warnMany<int,string> ( msgs value ) value)  // => Success: 10 - Warning! The specified value is 10; I have added another warning!

show "Returns.fail<int,string> \"Error!\"" (Returns.fail<int,string> "Error!")  // => Failure: Error!

show "Returns.failMany<int,string> errs" (Returns.failMany<int,string> errs)  // => Failure: Error1!; Error2!; Error3!

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Doubles a number.</summary>
/// <param name="x">Input.</param>
/// <returns>2x.</returns>
let func x = x * 2.0

show "Returns.ok<double,string> 5.0 |> Returns.map func" (Returns.ok<double,string> 5.0 |> Returns.map func)  // => Success: 10.0 - 

show "Returns.fail<double,string> \"Error!\" |> Returns.map func" (Returns.fail<double,string> "Error!" |> Returns.map func)  // => Failure: Error!

// ------------------------------------------------------------------------------------------------------ //

show "Returns.ok<double,string> 5.0 |> Returns.map (fun x -> x * 2.0 ) |> Returns.map (fun x -> x + 5.0 ) |> Returns.map (fun x -> x / 10.0 )" (Returns.ok<double,string> 5.0 |> Returns.map (fun x -> x * 2.0 ) |> Returns.map (fun x -> x + 5.0 ) |> Returns.map (fun x -> x / 10.0 ))  // => Success: 1.5 - 

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Messages produced by the example.</summary>
type Messages =
| IsNegativeValue
| AbsoluteValueExceed of int
| IsOdd
| IsEven

// Even numbers are divisible by 2.
/// <summary>Whether a number is even.</summary>
/// <param name="x">Number.</param>
/// <returns>True when even.</returns>
let isEven x = (x % 2) = 0

// Odd numbers are not even.
/// <summary>Whether a number is odd.</summary>
/// <param name="x">Number.</param>
/// <returns>True when odd.</returns>
let isOdd x = isEven x = false

/// <summary>Rejects even numbers, warns that the number is odd.</summary>
/// <param name="x">Number.</param>
/// <returns>Warned value or Failure.</returns>
let checkIsEven (x:int) = 
    if isEven x  then Returns.fail Messages.IsEven
    else Returns.warn Messages.IsOdd x

/// <summary>Rejects negative numbers.</summary>
/// <param name="x">Number.</param>
/// <returns>Value or Failure.</returns>
let checkIsNegative (x:int) = 
    if x < 0  then Returns.fail Messages.IsNegativeValue
    else Returns.ok x

/// <summary>Rejects numbers with magnitude above 10.</summary>
/// <param name="x">Number.</param>
/// <returns>Value or Failure.</returns>
let checkIsLargerThan10 (x:int) = 
    if Math.Abs( x ) > 10  then Returns.fail ( Messages.AbsoluteValueExceed 10 )
    else Returns.ok x

// Validation in SERIE (AND).
show "Returns.ok 9 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10" (Returns.ok 9 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10)  // => Success: 9 - IsOdd
show "Returns.ok 8 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10" (Returns.ok 8 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10)  // => Failure: IsEven
show "Returns.ok 11 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10" (Returns.ok 11 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10)  // => Failure: IsOdd; AbsoluteValueExceed 10
show "Returns.ok -9 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10" (Returns.ok -9 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10)  // => Failure: IsOdd; IsNegativeValue
show "Returns.ok -20 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10" (Returns.ok -20 >>= checkIsEven >>= checkIsNegative >>= checkIsLargerThan10)  // => Failure: IsEven

// Validation in SERIE (AND).
/// <summary>Serial composition with bind.</summary>
let combined1 = Returns.bind checkIsEven >> Returns.bind checkIsNegative >> Returns.bind checkIsLargerThan10 // f: (Returns<int,Messages> -> Returns<int,Messages>)
show "Returns.ok -20 |> combined1" (Returns.ok -20 |> combined1)  // => Failure: IsEven
show "Returns.ok -11 |> combined1" (Returns.ok -11 |> combined1)  // => Failure: IsOdd; IsNegativeValue

// Validation in SERIE (AND).
/// <summary>Serial composition with &gt;=&gt;.</summary>
let combined2 = checkIsEven >=> checkIsNegative >=> checkIsLargerThan10 // f: (int -> Returns<int,Messages>)
show "-20 |> combined2" (-20 |> combined2)  // => Failure: IsEven
show "-11 |> combined2" (-11 |> combined2)  // => Failure: IsOdd; IsNegativeValue

// Validation in SERIE (AND).
/// <summary>Serial composition with &lt;=&lt; (right to left).</summary>
let combined3 = checkIsLargerThan10 <=< checkIsNegative <=< checkIsEven // f: (int -> Returns<int,Messages>)
show "-20 |> combined3" (-20 |> combined3)  // => Failure: IsEven
show "-11 |> combined3" (-11 |> combined3)  // => Failure: IsOdd; IsNegativeValue

// // Validation in PARALLEL (OR)
/// <summary>Parallel composition with &amp;&amp;&amp;.</summary>
let combined4 = checkIsLargerThan10 &&& checkIsNegative &&& checkIsEven // f: (int -> Returns<int,Messages>)
show "-100 |> combined4" (-100 |> combined4)  // => Failure: AbsoluteValueExceed 10; IsNegativeValue; IsEven

// ------------------------------------------------------------------------------------------------------ //

