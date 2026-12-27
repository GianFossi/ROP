// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Example of the validation DSL on a cylinder geometry.
//
// REVISIONS:
//
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Load the files required by Validation.fs.
// 08/12/2026: Renamed from Script6.fsx according to its content.
// 08/12/2026: Moved to examples/, library folder renamed to src/.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// ------------------------------------------------------------------------------------------------------ //

// Validation.fs uses Returns and ReturnsTask, which must be loaded before it.
#load "../src/Messages.fs"
#load "../src/Returns.fs"
#load "../src/Returns.Task.fs"
#load "../src/Validation.fs"

// ------------------------------------------------------------------------------------------------------ //

open ROP   // for Success / Failure in custom validators
open ROP.Validation

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Prints a validation and what it returned in one line: valid, or the properties and codes of the errors.</summary>
/// <param name="text">The expression, as written.</param>
/// <param name="outcome">What the validation returned.</param>
let show (text: string) (outcome: Returns<unit, ValidationItem>) =
    let rendered =
        match outcome with
        | Success _ -> "valid"
        | Failure errors -> errors |> List.map (fun e -> sprintf "%s [%s]" e.property e.errorCode) |> String.concat "; "
    printfn "%-40s => %s" text rendered

/// <summary>Hollow cylinder: inside diameter, outside diameter and length.</summary>
type Cylinder( id, od, l ) =
    
    /// <summary>Inside diameter.</summary>
    member this.id=id
    /// <summary>Outside diameter.</summary>
    member this.od=od
    /// <summary>Length.</summary>
    member this.l=l

    /// <summary>Builds a cylinder and validates its geometry.</summary>
    /// <param name="id">Inside diameter.</param>
    /// <param name="od">Outside diameter.</param>
    /// <param name="l">Length.</param>
    /// <returns>The validation outcome.</returns>
    static member builder( id, od, l ) =

        let validateCylinder = createValidatorFor<Cylinder>() {
                validate (fun o -> o.id) [
                    isGreaterThan 0.0
                ]
                validate (fun o -> o.od) [
                    isGreaterThan 0.0
                ]
                validate (fun o -> o.l) [
                    isGreaterThan 0.0
                ]
                // Cross-field rule: it needs the whole object.
                validate (fun o -> o) [
                    withFunction (fun o ->
                        if o.od <= o.id
                        then Failure ([
                            {
                                errorCode = "InvalidGeometry"
                                message = "The Outside Diameter is less than or equal to the Inside Diameter."
                                property = "od"
                            }
                        ])
                        else valid
                    )
                ]
                    
            }

        ( new Cylinder(id, od, l) ) |> validateCylinder

// ------------------------------------------------------------------------------------------------------ //


show "Cylinder.builder( 100., 200., 1000.)" (Cylinder.builder( 100., 200., 1000.))  // => valid

show "Cylinder.builder( 0., 200., 1000.)" (Cylinder.builder( 0., 200., 1000.))  // => id [isGreaterThan]

show "Cylinder.builder( 100., 50., 1000.)" (Cylinder.builder( 100., 50., 1000.))  // => od [InvalidGeometry]

show "Cylinder.builder( 0., 0., 0.)" (Cylinder.builder( 0., 0., 0.))  // => id [isGreaterThan]; od [isGreaterThan]; l [isGreaterThan]; od [InvalidGeometry]

