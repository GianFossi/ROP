// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of skirt supports of a vertical vessel: the skirt, the base ring and the anchor bolts.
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

/// <summary>A vertical vessel on a cylindrical skirt with a base ring. Lengths in mm.</summary>
type SkirtedVessel =
    { /// <summary>Outside diameter of the shell the skirt is welded to.</summary>
      ShellOutsideDiameter: float
      /// <summary>Outside diameter of the skirt (equal to the shell for a flush skirt).</summary>
      SkirtOutsideDiameter: float
      /// <summary>Thickness of the skirt.</summary>
      SkirtThickness: float
      /// <summary>Height of the skirt, from the base ring to the head.</summary>
      SkirtHeight: float
      /// <summary>Outside diameter of the base ring.</summary>
      BaseRingOutsideDiameter: float
      /// <summary>Inside diameter of the base ring.</summary>
      BaseRingInsideDiameter: float
      /// <summary>Diameter of the bolt circle.</summary>
      BoltCircle: float
      /// <summary>Number of anchor bolts.</summary>
      BoltCount: int
      /// <summary>Nominal diameter of an anchor bolt.</summary>
      BoltDiameter: float
      /// <summary>Diameter of the access opening in the skirt (0 when there is none).</summary>
      AccessOpeningDiameter: float }

/// <summary>The validator of a skirt-supported vessel.</summary>
let skirtValidator =
    createValidatorFor<SkirtedVessel>() {
        validate (fun v -> v.ShellOutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v.SkirtOutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v.SkirtThickness) [ isGreaterThan 0.0 ]
        validate (fun v -> v.SkirtHeight) [ isGreaterThan 0.0 ]
        validate (fun v -> v.BoltDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v.AccessOpeningDiameter) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun v -> v) [
            // The skirt is no larger than the shell it hangs from.
            withFunction (mustHold "SkirtOutsideDiameter" "skirtOnShell" "The skirt cannot be larger than the shell" (fun v -> v.SkirtOutsideDiameter <= v.ShellOutsideDiameter))
            withFunction (mustHold "SkirtThickness" "skirtThicknessBelowRadius" "The skirt thickness must be less than its radius" (fun v -> v.SkirtThickness < v.SkirtOutsideDiameter / 2.0))
            // The bolts stand on the base ring, outside the skirt, with room for the nut: the circle is outside the skirt and inside the ring.
            withFunction (mustHold "BoltCircle" "boltsOutsideSkirt" "The bolt circle must be outside the skirt (anchor bolts outside the skirt wall, so that the nuts can be turned)"
                            (fun v -> v.BoltCircle > v.SkirtOutsideDiameter + v.BoltDiameter))
            withFunction (mustHold "BaseRingOutsideDiameter" "boltsOnRing" "The bolt circle must be inside the outer edge of the base ring"
                            (fun v -> v.BoltCircle + v.BoltDiameter < v.BaseRingOutsideDiameter))
            withFunction (mustHold "BaseRingInsideDiameter" "ringInsideSkirt" "The base ring must have a smaller inside diameter than the inside of the skirt"
                            (fun v -> v.BaseRingInsideDiameter < v.SkirtOutsideDiameter - 2.0 * v.SkirtThickness))
            // Customary: a multiple of four bolts, at least eight for a tall vessel, and an edge distance of 1.5 bolt diameters.
            withFunction (mustHold "BoltCount" "boltCount" "At least four anchor bolts" (fun v -> v.BoltCount >= 4))
            withFunction (advise "BoltCount" "boltMultipleOfFour" "The number of anchor bolts is not a multiple of four" (fun v -> v.BoltCount % 4 = 0))
            withFunction (advise "BaseRingOutsideDiameter" "edgeDistance" "Edge distance of the bolts below 1.5 bolt diameters"
                            (fun v -> (v.BaseRingOutsideDiameter - v.BoltCircle) / 2.0 >= 1.5 * v.BoltDiameter))
            withFunction (advise "SkirtThickness" "minimumThickness" "Skirt thinner than 6 mm (customary minimum for handling and corrosion)" (fun v -> v.SkirtThickness >= 6.0))
            // The access opening weakens the skirt: customary limit of about a third of the diameter, and of the height.
            withFunction (advise "AccessOpeningDiameter" "accessOpening" "Access opening above a third of the skirt diameter, or of its height"
                            (fun v -> v.AccessOpeningDiameter <= v.SkirtOutsideDiameter / 3.0 && v.AccessOpeningDiameter <= v.SkirtHeight / 3.0))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A flush skirt under a 2.4 m shell, 16 anchor bolts.</summary>
let good =
    { ShellOutsideDiameter = 2440.0; SkirtOutsideDiameter = 2440.0; SkirtThickness = 16.0; SkirtHeight = 3000.0; BaseRingOutsideDiameter = 2900.0
      BaseRingInsideDiameter = 2300.0; BoltCircle = 2700.0; BoltCount = 16; BoltDiameter = 36.0; AccessOpeningDiameter = 600.0 }

show "flush skirt" (skirtValidator good)
show "skirt larger than the shell" (skirtValidator { good with SkirtOutsideDiameter = 2600.0 })
show "bolts too near the skirt" (skirtValidator { good with BoltCircle = 2460.0 })
show "bolts off the ring" (skirtValidator { good with BoltCircle = 2880.0 })
show "ring does not clear the skirt inside" (skirtValidator { good with BaseRingInsideDiameter = 2420.0 })
show "ten bolts" (skirtValidator { good with BoltCount = 10 })
show "large access opening" (skirtValidator { good with AccessOpeningDiameter = 1200.0 })
