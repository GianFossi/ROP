// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of a transition closed by a welded flat bottom with a large opening (a "Z" forging): large
//           cylinder, flat annular plate, small cylinder.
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

/// <summary>
/// A "Z" forging: a large cylinder, a flat annular plate and a small cylinder leaving the plate through a large opening, all in one piece.
/// Lengths in mm.
/// </summary>
type ZForging =
    { /// <summary>Inside diameter of the large cylinder.</summary>
      LargeDiameter: float
      /// <summary>Thickness of the large cylinder.</summary>
      LargeThickness: float
      /// <summary>Inside diameter of the small cylinder (the opening).</summary>
      OpeningDiameter: float
      /// <summary>Thickness of the small cylinder.</summary>
      SmallThickness: float
      /// <summary>Thickness of the flat plate.</summary>
      PlateThickness: float
      /// <summary>Inside radius of the corner between the plate and the large cylinder.</summary>
      LargeCornerRadius: float
      /// <summary>Inside radius of the corner between the plate and the small cylinder.</summary>
      SmallCornerRadius: float
      /// <summary>Length of the large cylinder, measured from the plate.</summary>
      LargeLength: float
      /// <summary>Length of the small cylinder, measured from the plate.</summary>
      SmallLength: float }

/// <summary>The radial width of the flat part of the plate, between the two corner radii.</summary>
/// <param name="z">The forging.</param>
/// <returns>The flat width; negative when the two corners overlap.</returns>
let flatWidth (z: ZForging) =
    // From the outside of the small cylinder to the inside of the large one.
    (z.LargeDiameter - z.OpeningDiameter) / 2.0 - z.SmallThickness - z.LargeCornerRadius - z.SmallCornerRadius

/// <summary>Builds the validator of a Z forging for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a forging to its validation.</returns>
let zForgingValidator (code: Code) =
    createValidatorFor<ZForging>() {
        validate (fun z -> z.LargeDiameter) [ isGreaterThan 0.0 ]
        validate (fun z -> z.LargeThickness) [ isGreaterThan 0.0 ]
        validate (fun z -> z.OpeningDiameter) [ isGreaterThan 0.0 ]
        validate (fun z -> z.SmallThickness) [ isGreaterThan 0.0 ]
        validate (fun z -> z.PlateThickness) [ isGreaterThan 0.0 ]
        validate (fun z -> z.LargeCornerRadius) [ isGreaterThan 0.0 ]
        validate (fun z -> z.SmallCornerRadius) [ isGreaterThan 0.0 ]
        validate (fun z -> z.LargeLength) [ isGreaterThan 0.0 ]
        validate (fun z -> z.SmallLength) [ isGreaterThan 0.0 ]
        validate (fun z -> z) [
            withFunction (mustHold "OpeningDiameter" "openingInside" "The opening must be smaller than the large cylinder" (fun z -> z.OpeningDiameter + 2.0 * z.SmallThickness < z.LargeDiameter))
            // The two corners must leave a flat part: otherwise the radii overlap and the shape is not a plate with two corners.
            withFunction (mustHold "LargeCornerRadius" "cornersOverlap" "The two corner radii overlap: there is no flat part left on the plate" (fun z -> flatWidth z > 0.0))
            // A corner radius cannot be larger than the thickness of the plate it blends into plus the length of the cylinder.
            withFunction (mustHold "SmallCornerRadius" "cornerFitsCylinder" "The corner radius is longer than the cylinder it blends into"
                            (fun z -> z.SmallCornerRadius <= z.SmallLength && z.LargeCornerRadius <= z.LargeLength))
            // A forged corner is customarily not sharper than the thickness of the thinner part it joins.
            withFunction (advise "LargeCornerRadius" "cornerSharp" "Corner radius below the thickness of the plate: stress concentration" (fun z -> z.LargeCornerRadius >= z.PlateThickness && z.SmallCornerRadius >= z.PlateThickness))
            // Flat head with ONE opening: ASME VIII-1 UG-39 reinforcement rules hold for an opening not larger than half the head diameter;
            // beyond that the large-opening rules of Appendix 14 apply. EN 13445-3 treats flat ends with large openings in clause 10.
            withFunction (advise "OpeningDiameter" "largeOpening" (sprintf "Opening above half the diameter: the large-opening rules of %s apply" (codeName code)) (fun z -> z.OpeningDiameter <= z.LargeDiameter / 2.0))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A forging with an opening of 60 % of the large diameter.</summary>
let good =
    { LargeDiameter = 3000.0; LargeThickness = 40.0; OpeningDiameter = 1800.0; SmallThickness = 40.0; PlateThickness = 80.0
      LargeCornerRadius = 100.0; SmallCornerRadius = 100.0; LargeLength = 400.0; SmallLength = 400.0 }

show "ASME, opening 60 % of the diameter" (zForgingValidator Asme good)
show "EN 13445, opening 60 % of the diameter" (zForgingValidator En13445 good)
show "opening 40 %" (zForgingValidator Asme { good with OpeningDiameter = 1200.0 })
show "corner radii overlap" (zForgingValidator Asme { good with LargeCornerRadius = 450.0; SmallCornerRadius = 450.0 })
show "sharp corners" (zForgingValidator Asme { good with LargeCornerRadius = 20.0; SmallCornerRadius = 20.0 })
show "opening larger than the shell" (zForgingValidator Asme { good with OpeningDiameter = 3100.0 })
printfn "Flat width of the plate: %.0f mm" (flatWidth good)
