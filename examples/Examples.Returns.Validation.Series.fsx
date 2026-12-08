// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Examples of the ways to chain validations in series and in parallel.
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
// Custom operators (>>=, >=>, &&&, ...) live in a nested [<AutoOpen>] module that only
// auto-opens once its immediately-enclosing module is opened; `open ROP` alone does not
// reach it because `Returns` itself is [<RequireQualifiedAccess>].
open Returns.Operators

// ------------------------------------------------------------------------------------------------------ //

// Input record to be validated.
/// <summary>Request validated step by step.</summary>
type Request = {name:string; email:string}

// ------------------------------------------------------------------------------------------------------ //

// Testing
/// <summary>Both fields blank.</summary>
let input1 = {name=""; email=""} // Failure.
/// <summary>Blank e-mail.</summary>
let input2 = {name="Alice"; email=""} // Failure.
/// <summary>Name too long and blank e-mail.</summary>
let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
/// <summary>Valid request.</summary>
let input4 = {name="Alice"; email="good"} // Success.

// ------------------------------------------------------------------------------------------------------ //

// Switch Function: validate "name": Length > 0 (NOT EMPTY!).
// (Request -> ROP.Returns<Request,string>)
/// <summary>Rejects a blank name.</summary>
/// <param name="input">Request.</param>
/// <returns>Request or Failure.</returns>
let validate1 input =
   if input.name = "" then Returns.fail "Name must not be blank"
   else Returns.ok input

// Switch Function: validate "name": Length <= 10 chars.
// (Request -> ROP.Returns<Request,string>)
/// <summary>Rejects a name longer than 10 characters.</summary>
/// <param name="input">Request.</param>
/// <returns>Request or Failure.</returns>
let validate2 input =
   if input.name.Length > 10 then Returns.fail "Name must not be longer than 10 chars"
   else Returns.ok input

// Switch Function: validate "email".
// (Request -> ROP.Returns<Request,string>)
/// <summary>Rejects a blank e-mail.</summary>
/// <param name="input">Request.</param>
/// <returns>Request or Failure.</returns>
let validate3 input =
   if input.email = "" then Returns.fail "Email must not be blank"
   else Returns.ok input

// ------------------------------------------------------------------------------------------------------ //

// MODE A: glue the three validation functions together - IN SERIE.
// (Request -> ROP.Returns<Request,string>)
/// <summary>Serial composition through named two-track functions.</summary>
let combinedValidationA = 
    // convert the switch functions into a two-track input
    let validate2' = Returns.bind validate2
    let validate3' = Returns.bind validate3
    // connect the two-tracks together
    validate1 
    >> validate2' 
    >> validate3' 

// Check ...

// let input1 = {name=""; email=""} // Failure.
combinedValidationA input1 
|> printfn "Result1=%A" // ==> Failure ["Name must not be blank"]

// let input2 = {name="Alice"; email=""} // Failure.
combinedValidationA input2
|> printfn "Result2=%A" // ==> Failure ["Email must not be blank"]

// let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
combinedValidationA input3
|> printfn "Result3=%A" // ==> Failure ["Name must not be longer than 10 chars"]

// let input4 = {name="Alice"; email="good"} // Success.
combinedValidationA input4
|> printfn "Result4=%A" // ==> Success {name = "Alice"; email = "good";}

// ------------------------------------------------------------------------------------------------------ //

// MODE B: glue the three validation functions together - IN SERIE.
// (Request -> ROP.Returns<Request,string>)
/// <summary>Serial composition with inline bind.</summary>
let combinedValidationB = 
    // connect the two-tracks together, moving the BIND operator.
    validate1 
    >> Returns.bind validate2 
    >> Returns.bind validate3

// Check ...

// let input1 = {name=""; email=""} // Failure.
combinedValidationB input1 
|> printfn "Result1=%A" // ==> Failure ["Name must not be blank"]

// let input2 = {name="Alice"; email=""} // Failure.
combinedValidationB input2
|> printfn "Result2=%A" // ==> Failure ["Email must not be blank"]

// let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
combinedValidationB input3
|> printfn "Result3=%A" // ==> Failure ["Name must not be longer than 10 chars"]

// let input4 = {name="Alice"; email="good"} // Success.
combinedValidationB input4
|> printfn "Result4=%A" // ==> Success {name = "Alice"; email = "good";}

// ------------------------------------------------------------------------------------------------------ //

// MODE C: glue the three validation functions together - IN SERIE
// (Request -> ROP.Returns<Request,string>)
/// <summary>Serial composition with the &gt;&gt;= operator.</summary>
/// <param name="x">Request.</param>
/// <returns>Request or the first error.</returns>
let combinedValidationC x = 
    
    x // Request
    |> validate1 // Request -> Return<Request,String>
    >>= validate2 // Return<Request,String> -> Return<Request,String> 
    >>= validate3 // Return<Request,String> -> Return<Request,String> 

// Check ...

// let input1 = {name=""; email=""} // Failure.
combinedValidationC input1 
|> printfn "Result1=%A" // ==> Failure ["Name must not be blank"]

// let input2 = {name="Alice"; email=""} // Failure.
combinedValidationC input2
|> printfn "Result2=%A" // ==> Failure ["Email must not be blank"]

// let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
combinedValidationC input3
|> printfn "Result3=%A" // ==> Failure ["Name must not be longer than 10 chars"]

// let input4 = {name="Alice"; email="good"} // Success.
combinedValidationC input4
|> printfn "Result4=%A" // ==> Success {name = "Alice"; email = "good";}

// ------------------------------------------------------------------------------------------------------ //

// MODE D: glue the three validation functions together - IN SERIE
// (Request -> ROP.Returns<Request,string>)
/// <summary>Serial composition with the &gt;=&gt; operator.</summary>
let combinedValidationD = 

    validate1 // Request -> Return<Request,String>
    >=> validate2 // Return<Request,String> -> Return<Request,String> 
    >=> validate3 // Return<Request,String> -> Return<Request,String> 

// Check ...

// let input1 = {name=""; email=""} // Failure.
combinedValidationD input1 
|> printfn "Result1=%A" // ==> Failure ["Name must not be blank"]

// let input2 = {name="Alice"; email=""} // Failure.
combinedValidationD input2
|> printfn "Result2=%A" // ==> Failure ["Email must not be blank"]

// let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
combinedValidationD input3
|> printfn "Result3=%A" // ==> Failure ["Name must not be longer than 10 chars"]

// let input4 = {name="Alice"; email="good"} // Success.
combinedValidationD input4
|> printfn "Result4=%A" // ==> Success {name = "Alice"; email = "good";}
    
// ------------------------------------------------------------------------------------------------------ //

// MODE E: glue the three validation functions together - IN PARALLEL
// (Request -> ROP.Returns<Request,string>)
/// <summary>Parallel composition with &amp;&amp;&amp;: all errors.</summary>
let combinedValidationE = 
    validate1
    &&& validate2
    &&& validate3

// Check ...

// let input1 = {name=""; email=""} // Failure.
combinedValidationE input1 
|> printfn "Result1=%A" // ==> Failure ["Name must not be blank"; "Email must not be blank"]

// let input2 = {name="Alice"; email=""} // Failure.
combinedValidationE input2
|> printfn "Result2=%A" // ==> Failure ["Email must not be blank"]

// let input3 = {name="Alice Vien Dal Mare"; email=""} // Failure.
combinedValidationE input3
|> printfn "Result3=%A" // ==> Failure ["Name must not be longer than 10 chars"; "Email must not be blank"]

// let input4 = {name="Alice"; email="good"} // Success.
combinedValidationE input4
|> printfn "Result4=%A" // ==> Result4=Success {name = "Alice"; email = "good";}

// ------------------------------------------------------------------------------------------------------ //
