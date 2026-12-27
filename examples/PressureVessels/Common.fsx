// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Shared helpers of the pressure-vessel geometry examples: the design-code choice, hard rules
//           (an error), advisory rules (a warning) and the printing of a validation outcome.
//
// REVISIONS:
//
// 27/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

/// <summary>
/// What these examples are, and are not. They show how to check the GEOMETRY of the components of a pressure vessel with the
/// validation DSL: positive dimensions, consistent dimensions, and the geometric limits of the design codes. They are not a design
/// calculation (no thickness, no stress) and they do not contain the text of the codes. Every limit carries the clause it comes
/// from, written from memory of the usual editions (ASME BPVC VIII-1, EN 13445-3, TEMA): CHECK EACH ONE against the edition you
/// design to before relying on it. A hard rule is an error; a customary or recommended value is only a warning.
/// </summary>
module PressureVessels.Common

// Validation.fs uses Returns and ReturnsTask, which must be loaded before it.
#load "../../src/Messages.fs"
#load "../../src/Returns.fs"
#load "../../src/Returns.Task.fs"
#load "../../src/Validation.fs"

open ROP
open ROP.Validation

// ------------------------------------------------------------------------------------------------------ //

/// <summary>The design code whose geometric limits apply.</summary>
type Code =
    /// <summary>ASME Boiler and Pressure Vessel Code, Section VIII, Division 1.</summary>
    | Asme
    /// <summary>EN 13445-3 (unfired pressure vessels, design).</summary>
    | En13445

/// <summary>The name of a code, as printed in the messages.</summary>
/// <param name="code">The design code.</param>
/// <returns>A short name.</returns>
let codeName (code: Code) = match code with Asme -> "ASME VIII-1" | En13445 -> "EN 13445-3"

// ------------------------------------------------------------------------------------------------------ //
// RULES
// ------------------------------------------------------------------------------------------------------ //

/// <summary>Builds the item that describes one broken rule.</summary>
/// <param name="property">The property or the dimension the rule is about.</param>
/// <param name="errorCode">A stable, machine-readable code for the rule.</param>
/// <param name="message">What is wrong, with the clause when the rule comes from a code.</param>
/// <returns>The validation item.</returns>
let item (property: string) (errorCode: string) (message: string) : ValidationItem =
    { message = message; property = property; errorCode = errorCode }

/// <summary>A hard rule: the check fails (an error) when the condition does not hold.</summary>
/// <param name="property">The dimension the rule is about.</param>
/// <param name="errorCode">A stable code for the rule.</param>
/// <param name="message">What is wrong.</param>
/// <param name="holds">The condition, on the whole component.</param>
/// <param name="subject">The component being checked (leave it out to get a function for <c>withFunction</c>).</param>
/// <returns>The validation of the rule.</returns>
let mustHold (property: string) (errorCode: string) (message: string) (holds: 'T -> bool) (subject: 'T) : Returns<unit, ValidationItem> =
    if holds subject then valid else Returns.fail (item property errorCode message)

/// <summary>An advisory rule: the check passes with a warning when the condition does not hold (a customary value, a recommendation).</summary>
/// <param name="property">The dimension the rule is about.</param>
/// <param name="errorCode">A stable code for the rule.</param>
/// <param name="message">What deserves a second look.</param>
/// <param name="holds">The condition, on the whole component.</param>
/// <param name="subject">The component being checked (leave it out to get a function for <c>withFunction</c>).</param>
/// <returns>The validation of the rule: valid, or valid with one warning.</returns>
let advise (property: string) (errorCode: string) (message: string) (holds: 'T -> bool) (subject: 'T) : Returns<unit, ValidationItem> =
    if holds subject then valid else Returns.warn (item property errorCode message) ()

/// <summary>Degrees to radians.</summary>
/// <param name="degrees">An angle in degrees.</param>
/// <returns>The angle in radians.</returns>
let radians (degrees: float) = degrees * System.Math.PI / 180.0

// ------------------------------------------------------------------------------------------------------ //
// PRINTING
// ------------------------------------------------------------------------------------------------------ //

/// <summary>Prints the outcome of a validation on one line per case: valid, valid with warnings, or the errors (and warnings).</summary>
/// <param name="label">The case, as written by the example.</param>
/// <param name="outcome">What the validator returned.</param>
let show (label: string) (outcome: Returns<unit, ValidationItem>) =
    let describe (i: ValidationItem) = sprintf "%s [%s]" i.property i.errorCode
    match outcome with
    | Succeeded (_, NoMessages) -> printfn "%-46s => valid" label
    | Succeeded (_, warnings) -> printfn "%-46s => valid, warnings: %s" label (warnings.AsList |> List.map describe |> String.concat "; ")
    | Failed (first, rest) -> printfn "%-46s => INVALID: %s" label (first :: rest.AsList |> List.map describe |> String.concat "; ")

// ------------------------------------------------------------------------------------------------------ //
// GEOMETRY USED BY SEVERAL COMPONENTS
// ------------------------------------------------------------------------------------------------------ //

/// <summary>The distance between the centres of two neighbouring holes on a bolt circle.</summary>
/// <param name="circleDiameter">Diameter of the bolt circle.</param>
/// <param name="count">Number of holes.</param>
/// <returns>The pitch, measured along the chord (the usual bolt spacing).</returns>
let boltPitch (circleDiameter: float) (count: int) = circleDiameter * sin (System.Math.PI / float count)
