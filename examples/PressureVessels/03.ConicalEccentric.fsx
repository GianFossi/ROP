// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of eccentric conical transitions (one generatrix may be straight), with or
//           without intermediate circumferential welds.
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

/// <summary>An eccentric cone between two cylinders whose axes are parallel but not coincident. Lengths in mm.</summary>
type EccentricCone =
    { /// <summary>Inside diameter of the large cylinder.</summary>
      LargeDiameter: float
      /// <summary>Inside diameter of the small cylinder.</summary>
      SmallDiameter: float
      /// <summary>Thickness of the cone, corroded condition.</summary>
      Thickness: float
      /// <summary>Axial distance between the two ends of the cone.</summary>
      AxialLength: float
      /// <summary>Distance between the two axes. It equals (large - small) / 2 when one side of the cone is straight ("flat on side").</summary>
      Offset: float
      /// <summary>Axial length of every course; more than one means intermediate circumferential welds.</summary>
      Courses: float list }

/// <summary>The half angles of the two sides of the cone: the side where the axes diverge, and the side where they converge.</summary>
/// <param name="cone">The cone.</param>
/// <returns>The steeper and the shallower angle, in degrees (the shallower one is 0 for a straight side).</returns>
let sideAngles (cone: EccentricCone) =
    let toDegrees (opposite: float) = Math.Atan (abs opposite / cone.AxialLength) * 180.0 / Math.PI
    let half = (cone.LargeDiameter - cone.SmallDiameter) / 2.0
    let a, b = toDegrees (half + cone.Offset), toDegrees (half - cone.Offset)
    max a b, min a b

/// <summary>Builds the validator of an eccentric cone for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from an eccentric cone to its validation.</returns>
let eccentricConeValidator (code: Code) =
    createValidatorFor<EccentricCone>() {
        validate (fun c -> c.LargeDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.SmallDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Thickness) [ isGreaterThan 0.0 ]
        validate (fun c -> c.AxialLength) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Offset) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun c -> c.Courses) [ isNotEmpty ]
        validate (fun c -> c) [
            withFunction (mustHold "SmallDiameter" "largerThanSmall" "The large end must be larger than the small end" (fun c -> c.LargeDiameter > c.SmallDiameter))
            withFunction (mustHold "Courses" "coursesSum" "The courses must add up to the axial length" (fun c -> abs (List.sum c.Courses - c.AxialLength) <= 1.0))
            // The small cylinder must stay inside the outline of the large one: offset <= (large - small) / 2.
            withFunction (mustHold "Offset" "insideOutline" "The small end sticks out of the large end (offset above (large - small) / 2)" (fun c -> c.Offset <= (c.LargeDiameter - c.SmallDiameter) / 2.0 + 1e-9))
            // The rules of the concentric cone are written for its half angle; for an eccentric cone they are applied, as a
            // customary choice, to the steeper side. Check with the design code how your calculation treats the eccentricity.
            withFunction (fun c ->
                let steeper, _ = sideAngles c
                match code with
                | Asme -> advise "AxialLength" "halfAngle" "Steeper side above 30 degrees: ASME VIII-1 App. 1-5 asks for a special analysis" (fun _ -> steeper <= 30.0) c
                | En13445 -> mustHold "AxialLength" "halfAngle" "Steeper side above 60 degrees: outside EN 13445-3 7.5" (fun _ -> steeper <= 60.0) c)
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>2000 to 1000 mm over 1500 mm, one side straight (offset 500).</summary>
let flatOnSide = { LargeDiameter = 2000.0; SmallDiameter = 1000.0; Thickness = 14.0; AxialLength = 1500.0; Offset = 500.0; Courses = [ 750.0; 750.0 ] }

show "ASME, flat on side (steeper side 33.7)" (eccentricConeValidator Asme flatOnSide)
show "ASME, axes 200 apart (steeper 25.0)" (eccentricConeValidator Asme { flatOnSide with Offset = 200.0 })
show "ASME, steep: 700 long, flat on side" (eccentricConeValidator Asme { flatOnSide with AxialLength = 700.0; Courses = [ 700.0 ] })
show "EN 13445, 700 long, flat on side" (eccentricConeValidator En13445 { flatOnSide with AxialLength = 700.0; Courses = [ 700.0 ] })
show "small end sticks out" (eccentricConeValidator Asme { flatOnSide with Offset = 800.0 })
let steeper, shallower = sideAngles flatOnSide
printfn "Sides of the flat-on-side cone: %.1f and %.1f degrees" steeper shallower
