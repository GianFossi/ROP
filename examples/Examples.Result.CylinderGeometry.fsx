// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     02/12/2021
// Purpose:  Example of the result { } builder on a cylinder geometry.
//
// REVISIONS:
//
// 02/12/2021: Project files added to the repository.
// 15/12/2021: General update.
// 27/05/2026: Bug fixes in the Result extensions.
// 08/12/2026: Standard file header and code comments.
// 08/12/2026: Fixed the Check module path and the inverted dimension checks.
// 08/12/2026: Renamed from Script7.fsx according to its content.
// 08/12/2026: Moved to examples/, library folder renamed to src/.
// 09/12/2026: Completed the XML documentation of types and modules.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

// ------------------------------------------------------------------------------------------------------ //

#load "../src/Result.Extension.fs"

// ------------------------------------------------------------------------------------------------------ //

open ROP
open System
open System.Linq.Expressions

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Hollow cylinder: inside diameter, outside diameter and length.</summary>
type Cylinder ( id: double, od: double, l: double ) =
    
    /// <summary>Inside diameter.</summary>
    member this.id=id
    /// <summary>Outside diameter.</summary>
    member this.od=od
    /// <summary>Length.</summary>
    member this.l=l

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Reasons why a cylinder geometry is rejected.</summary>
type CylinderError = IsNegative of string*double | InvalidDiameters of double*double 

// ------------------------------------------------------------------------------------------------------ //

/// <summary>Builds a cylinder after checking its dimensions.</summary>
/// <param name="insideDiameter">Inside diameter.</param>
/// <param name="outsideDiameter">Outside diameter.</param>
/// <param name="length">Length.</param>
/// <returns>The cylinder or the first error.</returns>
let builder ( insideDiameter: double, outsideDiameter: double, length: double ) =
    
    result {
        
        // Each let! stops the builder at the first failing dimension: all of them must be greater than zero.
        let! l = length
                |> ROP.Check.double.isGreaterThan 0.0 ( IsNegative ("length", length) )

        let! id = insideDiameter
                |> ROP.Check.double.isGreaterThan 0.0 ( IsNegative ("insideDiameter", insideDiameter) )

        let! od = outsideDiameter
                |> ROP.Check.double.isGreaterThan 0.0 ( IsNegative ("outsideDiameter", outsideDiameter) )

        // Cross-check: the outside diameter must exceed the inside one.
        let! _ = od
                |> ROP.Check.double.isGreaterThan id ( InvalidDiameters (id, od) )

        let cyl = new Cylinder(id, od, l )
        
        return cyl
    }

builder (0.0, 0.0, 0.0)        // Error (IsNegative ("length", 0.0))
|> printfn "%A"
builder (200.0, 100.0, 1000.0) // Error (InvalidDiameters (200.0, 100.0))
|> printfn "%A"
builder (100.0, 200.0, 1000.0) // Ok
|> Result.map (fun cyl -> cyl.id, cyl.od, cyl.l)
|> printfn "%A"
