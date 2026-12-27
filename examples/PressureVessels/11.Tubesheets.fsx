// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of tubesheets: fixed, floating and U-tube, with the four tube layouts (30, 60, 90 and 45 degrees).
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

/// <summary>The tube layout, named by the angle between the flow and the line of the tubes.</summary>
type Layout =
    /// <summary>30 degrees: triangular.</summary>
    | Triangular30
    /// <summary>60 degrees: rotated triangular.</summary>
    | RotatedTriangular60
    /// <summary>90 degrees: square.</summary>
    | Square90
    /// <summary>45 degrees: rotated square.</summary>
    | RotatedSquare45

/// <summary>The type of the tube bundle, and what it needs to be defined.</summary>
type Bundle =
    /// <summary>Fixed tubesheets at both ends, welded to the shell.</summary>
    | FixedTubesheets
    /// <summary>A fixed tubesheet and a floating one (floating head); the argument is the clearance between the bundle and the shell, in mm.</summary>
    | FloatingHead of shellClearance: float
    /// <summary>U-tubes in one tubesheet; the argument is the smallest bend radius (to the tube axis), in mm.</summary>
    | UTubes of smallestBendRadius: float

/// <summary>A tubesheet with its tube layout. Lengths in mm.</summary>
type Tubesheet =
    { /// <summary>Inside diameter of the shell.</summary>
      ShellDiameter: float
      /// <summary>Outside diameter of a tube.</summary>
      TubeDiameter: float
      /// <summary>Distance between the centres of neighbouring tubes.</summary>
      Pitch: float
      /// <summary>The layout.</summary>
      Layout: Layout
      /// <summary>Diameter of the outer tube limit circle (the circle through the outside of the outermost tubes).</summary>
      OuterTubeLimit: float
      /// <summary>Number of tubes (the number of holes in each tubesheet, for U-tubes the number of legs).</summary>
      TubeCount: int
      /// <summary>Thickness of the tubesheet.</summary>
      Thickness: float
      /// <summary>The bundle.</summary>
      Bundle: Bundle }

/// <summary>The area of the tubesheet taken by one tube, for the layout: 0.866 p squared (triangular layouts), p squared (square layouts).</summary>
/// <param name="layout">The layout.</param>
/// <param name="pitch">The pitch.</param>
/// <returns>The area.</returns>
let areaPerTube (layout: Layout) (pitch: float) =
    match layout with
    | Triangular30 | RotatedTriangular60 -> 0.866 * pitch * pitch
    | Square90 | RotatedSquare45 -> pitch * pitch

/// <summary>The ligament efficiency: the share of the tubesheet left between the holes, (pitch - diameter) / pitch.</summary>
/// <param name="t">The tubesheet.</param>
/// <returns>The efficiency.</returns>
let ligamentEfficiency (t: Tubesheet) = (t.Pitch - t.TubeDiameter) / t.Pitch

/// <summary>Builds the validator of a tubesheet for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a tubesheet to its validation.</returns>
let tubesheetValidator (code: Code) =
    createValidatorFor<Tubesheet>() {
        validate (fun t -> t.ShellDiameter) [ isGreaterThan 0.0 ]
        validate (fun t -> t.TubeDiameter) [ isGreaterThan 0.0 ]
        validate (fun t -> t.Pitch) [ isGreaterThan 0.0 ]
        validate (fun t -> t.OuterTubeLimit) [ isGreaterThan 0.0 ]
        validate (fun t -> t.TubeCount) [ isGreaterThan 0 ]
        validate (fun t -> t.Thickness) [ isGreaterThan 0.0 ]
        validate (fun t -> t) [
            // Pitch: the tubes must not touch (hard), and the customary minimum is 1.25 tube diameters (TEMA RCB-2.5).
            withFunction (mustHold "Pitch" "pitchAboveDiameter" "The pitch must be larger than the tube diameter" (fun t -> t.Pitch > t.TubeDiameter))
            withFunction (advise "Pitch" "pitchMinimum" "Pitch below 1.25 tube diameters (TEMA RCB-2.5)" (fun t -> t.Pitch >= 1.25 * t.TubeDiameter))
            // The bundle fits in the shell.
            withFunction (mustHold "OuterTubeLimit" "limitInsideShell" "The outer tube limit does not fit inside the shell" (fun t -> t.OuterTubeLimit < t.ShellDiameter))
            // Packing: the circle of the outer tube limit, enlarged by one pitch for the outer row, cannot hold more tubes than the area allows.
            withFunction (mustHold "TubeCount" "tubeCountFits" "More tubes than the outer tube limit can hold at this pitch and layout"
                            (fun t -> float t.TubeCount * areaPerTube t.Layout t.Pitch <= Math.PI / 4.0 * (t.OuterTubeLimit + t.Pitch) ** 2.0))
            withFunction (advise "Thickness" "thickerThanTube" "Tubesheet thinner than the tube diameter (the usual lower bound of TEMA RCB-7.1 for expanded tubes)" (fun t -> t.Thickness >= t.TubeDiameter))
            // The ligament must keep enough material between the holes: 15 % is a common limit of a welded or expanded joint (customary).
            withFunction (advise "Pitch" "ligament" "Ligament efficiency below 15 %" (fun t -> ligamentEfficiency t >= 0.15))
            withFunction (fun t ->
                match t.Bundle with
                | FixedTubesheets -> valid
                | FloatingHead clearance ->
                    // A floating head needs room between the bundle and the shell: the codes and TEMA tabulate it; here only that it is positive.
                    mustHold "Bundle" "floatingClearance" "The clearance between the bundle and the shell must be greater than 0" (fun _ -> clearance > 0.0 && (t.ShellDiameter - t.OuterTubeLimit) / 2.0 >= clearance) t
                | UTubes bend ->
                    // The smallest U-bend: the radius to the axis of the tube is customarily at least 1.5 tube diameters (TEMA RCB-2.31).
                    mustHold "Bundle" "bendRadius" "The smallest bend radius must be greater than half the tube diameter" (fun _ -> bend > t.TubeDiameter / 2.0) t
                    |> Returns.bind (fun () -> advise "Bundle" "bendRadiusCustomary" "Smallest bend radius below 1.5 tube diameters" (fun _ -> bend >= 1.5 * t.TubeDiameter) t))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 19.05 mm tube bundle at 25.4 mm triangular pitch in a 600 mm shell.</summary>
let good =
    { ShellDiameter = 600.0; TubeDiameter = 19.05; Pitch = 25.4; Layout = Triangular30; OuterTubeLimit = 560.0; TubeCount = 330; Thickness = 25.0; Bundle = FixedTubesheets }

show "ASME, fixed tubesheets" (tubesheetValidator Asme good)
show "EN 13445, floating head" (tubesheetValidator En13445 { good with Bundle = FloatingHead 15.0 })
show "floating head without room" (tubesheetValidator Asme { good with Bundle = FloatingHead 40.0 })
show "U-tubes, bend 50" (tubesheetValidator Asme { good with Bundle = UTubes 50.0; TubeCount = 160 })
show "U-tubes, tight bend" (tubesheetValidator Asme { good with Bundle = UTubes 20.0; TubeCount = 160 })
show "square layout, the same count" (tubesheetValidator Asme { good with Layout = Square90 })
show "pitch below 1.25 d" (tubesheetValidator Asme { good with Pitch = 22.0; TubeCount = 330 })
show "tubes touching" (tubesheetValidator Asme { good with Pitch = 19.0 })
show "more tubes than fit" (tubesheetValidator Asme { good with TubeCount = 600 })
show "thin tubesheet" (tubesheetValidator Asme { good with Thickness = 12.0 })
printfn "Ligament efficiency: %.0f %%" (100.0 * ligamentEfficiency good)
