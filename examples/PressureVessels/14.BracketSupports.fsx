// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of bracket (lug) supports of a vertical vessel: number, position, size and base plate.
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

/// <summary>A vertical vessel on bracket supports (lugs welded to the shell, each resting on a column). Lengths in mm.</summary>
type BracketedVessel =
    { /// <summary>Outside diameter of the shell.</summary>
      OutsideDiameter: float
      /// <summary>Height of the cylindrical part, tangent to tangent.</summary>
      ShellHeight: float
      /// <summary>Number of brackets, equally spaced.</summary>
      BracketCount: int
      /// <summary>Height of the base plate of the brackets above the bottom tangent line.</summary>
      HeightAboveTangent: float
      /// <summary>Radial projection of a bracket from the shell.</summary>
      Projection: float
      /// <summary>Height of the bracket plate welded to the shell.</summary>
      BracketHeight: float
      /// <summary>Width of the bracket plate welded to the shell.</summary>
      BracketWidth: float
      /// <summary>Length of the base plate (radial).</summary>
      BasePlateLength: float
      /// <summary>Diameter of the anchor bolt hole of the base plate.</summary>
      HoleDiameter: float
      /// <summary>Distance from the centre of the hole to the nearest edge of the base plate.</summary>
      EdgeDistance: float }

/// <summary>The validator of a bracket-supported vessel.</summary>
let bracketValidator =
    createValidatorFor<BracketedVessel>() {
        validate (fun v -> v.OutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v.ShellHeight) [ isGreaterThan 0.0 ]
        validate (fun v -> v.Projection) [ isGreaterThan 0.0 ]
        validate (fun v -> v.BracketHeight) [ isGreaterThan 0.0 ]
        validate (fun v -> v.BracketWidth) [ isGreaterThan 0.0 ]
        validate (fun v -> v.HoleDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v) [
            // A vessel needs two brackets at the least; with two it can tip about the line through them, so the check is a warning.
            withFunction (mustHold "BracketCount" "bracketCount" "At least two brackets" (fun v -> v.BracketCount >= 2))
            withFunction (advise "BracketCount" "tippingAxis" "Two brackets leave the vessel free to tip about the line through them: check the stability, or use three or four" (fun v -> v.BracketCount >= 3))
            // The brackets must be welded on the cylindrical part, with the plate inside it.
            withFunction (mustHold "HeightAboveTangent" "bracketOnShell" "The bracket plate must be welded on the cylindrical part of the shell"
                            (fun v -> v.HeightAboveTangent - v.BracketHeight >= 0.0 && v.HeightAboveTangent <= v.ShellHeight))
            // The plates around the shell cannot overlap: the width of each is less than the arc to the next one (chord of the outside diameter).
            withFunction (mustHold "BracketWidth" "bracketsOverlap" "The brackets overlap around the shell" (fun v -> v.BracketWidth < v.OutsideDiameter * sin (Math.PI / float v.BracketCount)))
            // The hole must stay inside the base plate with an edge distance of at least the hole diameter (customary).
            withFunction (mustHold "EdgeDistance" "holeInsidePlate" "The hole breaks out of the base plate" (fun v -> v.EdgeDistance > v.HoleDiameter / 2.0 && 2.0 * v.EdgeDistance <= v.BasePlateLength))
            withFunction (advise "EdgeDistance" "edgeDistance" "Edge distance below one hole diameter (customary)" (fun v -> v.EdgeDistance >= v.HoleDiameter))
            // The base plate reaches beyond the bracket projection: the load is carried by the column under it.
            withFunction (advise "BasePlateLength" "basePlateReach" "The base plate is longer than the projection of the bracket" (fun v -> v.BasePlateLength <= v.Projection + 50.0))
            // A bracket taller than wide is a gusset; much wider than tall is a shelf. The proportion is only a customary check.
            withFunction (advise "BracketHeight" "bracketProportion" "Bracket height outside half to three times its width (customary proportion)" (fun v -> v.BracketHeight >= 0.5 * v.BracketWidth && v.BracketHeight <= 3.0 * v.BracketWidth))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 2.4 m vessel, 8 m of shell, four brackets at 1.5 m.</summary>
let good =
    { OutsideDiameter = 2440.0; ShellHeight = 8000.0; BracketCount = 4; HeightAboveTangent = 1500.0; Projection = 250.0
      BracketHeight = 600.0; BracketWidth = 300.0; BasePlateLength = 280.0; HoleDiameter = 36.0; EdgeDistance = 70.0 }

show "four brackets" (bracketValidator good)
show "three brackets" (bracketValidator { good with BracketCount = 3 })
show "two brackets" (bracketValidator { good with BracketCount = 2 })
show "one bracket" (bracketValidator { good with BracketCount = 1 })
show "brackets overlap" (bracketValidator { good with BracketWidth = 3500.0 })
show "bracket on the head" (bracketValidator { good with HeightAboveTangent = 300.0 })
show "hole outside the plate" (bracketValidator { good with EdgeDistance = 10.0 })
show "tall narrow bracket" (bracketValidator { good with BracketHeight = 1200.0; BracketWidth = 300.0 })
