// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of petal (segmented) heads: a spherical cap at the centre and formed petals along the edge.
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
/// A petal head: a spherical cap at the centre, closed along the edge by <c>PetalCount</c> formed petals welded to the cap and to each other
/// (the petals are the gores of the sphere of the crown). Lengths in mm.
/// </summary>
type PetalHead =
    { /// <summary>Inside diameter of the head at the skirt.</summary>
      InsideDiameter: float
      /// <summary>Inside radius of the sphere of the crown.</summary>
      CrownRadius: float
      /// <summary>Diameter of the base of the central cap (where the petals start).</summary>
      CapDiameter: float
      /// <summary>Number of petals.</summary>
      PetalCount: int
      /// <summary>Thickness of the central cap, corroded condition.</summary>
      CapThickness: float
      /// <summary>Thickness required for the petals by the design calculation (not computed here).</summary>
      RequiredPetalThickness: float
      /// <summary>Thickness of the plate of the petals before forming.</summary>
      PetalPlateThickness: float
      /// <summary>Thinning of the petals in forming, as a percentage of the plate thickness.</summary>
      PetalThinningPercent: float
      /// <summary>Corrosion allowance.</summary>
      CorrosionAllowance: float }

/// <summary>The depth of the sphere of the crown at a given diameter, from the pole.</summary>
/// <param name="radius">Inside radius of the sphere.</param>
/// <param name="diameter">The diameter where the depth is wanted.</param>
/// <returns>The depth.</returns>
let sphereDepth (radius: float) (diameter: float) = radius - sqrt (radius * radius - diameter * diameter / 4.0)

/// <summary>Builds the validator of a petal head.</summary>
/// <returns>A function from a petal head to its validation.</returns>
let petalHeadValidator =
    createValidatorFor<PetalHead>() {
        validate (fun h -> h.InsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun h -> h.CrownRadius) [ isGreaterThan 0.0 ]
        validate (fun h -> h.CapDiameter) [ isGreaterThan 0.0 ]
        validate (fun h -> h.CapThickness) [ isGreaterThan 0.0 ]
        validate (fun h -> h.PetalPlateThickness) [ isGreaterThan 0.0 ]
        validate (fun h -> h.PetalThinningPercent) [ isGreaterThanOrEqualTo 0.0; isLessThan 100.0 ]
        validate (fun h -> h.CorrosionAllowance) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun h -> h) [
            // Hard geometry of the sphere: the crown sphere must reach the skirt, and the cap must be smaller than the head.
            withFunction (mustHold "CrownRadius" "sphereReachesSkirt" "The crown radius must be at least half the diameter" (fun h -> h.CrownRadius >= h.InsideDiameter / 2.0))
            withFunction (mustHold "CapDiameter" "capInsideHead" "The cap must be smaller than the head" (fun h -> h.CapDiameter < h.InsideDiameter))
            // The petals meet along meridians: three at least, and a head is made of an even number of equal petals in practice.
            withFunction (mustHold "PetalCount" "petalCount" "At least three petals" (fun h -> h.PetalCount >= 3))
            withFunction (advise "PetalCount" "petalEven" "An odd number of petals: the seams are not symmetric" (fun h -> h.PetalCount % 2 = 0))
            // After forming the petals must still have the thickness the calculation asks for, plus the corrosion allowance.
            withFunction (mustHold "PetalPlateThickness" "petalThinning" "The petals, thinned by forming and corroded, are below the required thickness"
                            (fun h -> h.PetalPlateThickness * (1.0 - h.PetalThinningPercent / 100.0) - h.CorrosionAllowance >= h.RequiredPetalThickness))
            // The width of a petal at its root (at the cap) must be positive and smaller at the root than at the skirt: the gores widen outwards.
            withFunction (mustHold "CapDiameter" "petalRoot" "A petal would be narrower at the skirt than at the cap" (fun h -> Math.PI * h.CapDiameter / float h.PetalCount < Math.PI * h.InsideDiameter / float h.PetalCount))
            // A shallow cap is a flat spot: the cap should not be flatter than the sphere of the crown allows by a clear margin.
            withFunction (advise "CapDiameter" "capSize" "Cap larger than 80 % of the head diameter: the petals are only a narrow ring" (fun h -> h.CapDiameter <= 0.8 * h.InsideDiameter))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 3000 mm head with six petals around a cap of 1200 mm.</summary>
let good =
    { InsideDiameter = 3000.0; CrownRadius = 3000.0; CapDiameter = 1200.0; PetalCount = 6; CapThickness = 20.0
      RequiredPetalThickness = 20.0; PetalPlateThickness = 26.0; PetalThinningPercent = 12.0; CorrosionAllowance = 2.0 }

show "six petals" (petalHeadValidator good)
show "five petals" (petalHeadValidator { good with PetalCount = 5 })
show "two petals" (petalHeadValidator { good with PetalCount = 2 })
show "petals too thin after forming" (petalHeadValidator { good with PetalThinningPercent = 25.0 })
show "crown radius below half the diameter" (petalHeadValidator { good with CrownRadius = 1000.0 })
show "cap as large as the head" (petalHeadValidator { good with CapDiameter = 3000.0 })
show "very large cap" (petalHeadValidator { good with CapDiameter = 2600.0 })
printfn "Depth of the head: %.0f mm (cap alone: %.0f mm)" (sphereDepth good.CrownRadius good.InsideDiameter) (sphereDepth good.CrownRadius good.CapDiameter)
