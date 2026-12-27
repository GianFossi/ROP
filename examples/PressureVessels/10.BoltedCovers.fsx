// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of main bolted covers: flat (blind flange) and dished, closing a circular opening.
//
// REVISIONS:
//
// 27/12/2026: Start.
// ****************************************************************************************************** //
// ****************************************************************************************************** //

#load "Common.fsx"

open System
open ROP
open ROP.Validation
open PressureVessels.Common

// ------------------------------------------------------------------------------------------------------ //

/// <summary>The shape of a bolted cover.</summary>
type CoverShape =
    /// <summary>A flat cover (a blind flange).</summary>
    | FlatCover
    /// <summary>A dished cover with the given inside depth.</summary>
    | DishedCover of depth: float

/// <summary>A bolted cover closing a circular opening. Lengths in mm.</summary>
type BoltedCover =
    { /// <summary>Inside diameter of the opening it closes.</summary>
      OpeningDiameter: float
      /// <summary>Diameter at which the gasket load acts (G).</summary>
      GasketDiameter: float
      /// <summary>Bolt circle diameter.</summary>
      BoltCircle: float
      /// <summary>Outside diameter of the cover.</summary>
      OutsideDiameter: float
      /// <summary>Thickness at the gasket (flat) or of the dished part, corroded condition.</summary>
      Thickness: float
      /// <summary>Number of bolts.</summary>
      BoltCount: int
      /// <summary>Nominal diameter of a bolt.</summary>
      BoltDiameter: float
      /// <summary>Diameter of a bolt hole.</summary>
      HoleDiameter: float
      /// <summary>The shape.</summary>
      Shape: CoverShape }

/// <summary>Builds the validator of a bolted cover for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a cover to its validation.</returns>
let coverValidator (code: Code) =
    createValidatorFor<BoltedCover>() {
        validate (fun c -> c.OpeningDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Thickness) [ isGreaterThan 0.0 ]
        validate (fun c -> c.BoltCount) [ isGreaterThanOrEqualTo 4 ]
        validate (fun c -> c.BoltDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c) [
            // The diameters nest: opening, gasket, bolts, outside. The gasket must cover the opening wall, and sit inside the bolts.
            withFunction (mustHold "GasketDiameter" "diametersNest" "The diameters must grow from the opening to the gasket, the bolt circle and the outside diameter"
                            (fun c -> c.OpeningDiameter < c.GasketDiameter && c.GasketDiameter < c.BoltCircle && c.BoltCircle < c.OutsideDiameter))
            withFunction (mustHold "HoleDiameter" "holeClearsBolt" "The hole must be larger than the bolt" (fun c -> c.HoleDiameter > c.BoltDiameter))
            withFunction (mustHold "OutsideDiameter" "holesInside" "The bolt holes break out of the outside diameter" (fun c -> c.BoltCircle + c.HoleDiameter < c.OutsideDiameter))
            withFunction (mustHold "GasketDiameter" "gasketInsideBolts" "The gasket touches the bolt holes" (fun c -> c.GasketDiameter + c.HoleDiameter < c.BoltCircle))
            withFunction (advise "BoltCount" "boltSpacingMin" "Bolts closer than two bolt diameters" (fun c -> boltPitch c.BoltCircle c.BoltCount >= 2.0 * c.BoltDiameter))
            withFunction (advise "BoltCount" "boltMultipleOfFour" "The number of bolts is not a multiple of four" (fun c -> c.BoltCount % 4 = 0))
            withFunction (fun c ->
                match c.Shape with
                | FlatCover -> advise "Thickness" "flatSlenderness" (sprintf "Gasket diameter above 25 thicknesses: a very slender flat cover (rule of thumb, not a limit of %s)" (codeName code)) (fun c -> c.GasketDiameter / c.Thickness <= 25.0) c
                | DishedCover depth ->
                    // A dished cover cannot be deeper than a hemisphere of the gasket diameter, nor flat.
                    mustHold "Shape" "dishDepth" "The depth must be greater than 0 and not more than half the gasket diameter" (fun c -> depth > 0.0 && depth <= c.GasketDiameter / 2.0) c)
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A flat cover for a 600 mm opening.</summary>
let flat = { OpeningDiameter = 600.0; GasketDiameter = 680.0; BoltCircle = 760.0; OutsideDiameter = 860.0; Thickness = 50.0; BoltCount = 24; BoltDiameter = 24.0; HoleDiameter = 28.0; Shape = FlatCover }

show "ASME, flat cover" (coverValidator Asme flat)
show "EN 13445, flat cover" (coverValidator En13445 flat)
show "dished cover" (coverValidator Asme { flat with Shape = DishedCover 150.0; Thickness = 20.0 })
show "dished cover, too deep" (coverValidator Asme { flat with Shape = DishedCover 400.0 })
show "gasket touches the bolt holes" (coverValidator Asme { flat with GasketDiameter = 750.0 })
show "bolts too close" (coverValidator Asme { flat with BoltCount = 60 })
show "slender flat cover" (coverValidator Asme { flat with Thickness = 20.0 })
