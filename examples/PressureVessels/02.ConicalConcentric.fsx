// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of concentric conical transitions: sharp or with knuckle (large end) and flare (small end),
//           with or without intermediate circumferential welds, no reinforcing parts.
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

/// <summary>How the cone meets the cylinder at one end.</summary>
type Junction =
    /// <summary>The cone is welded directly to the cylinder: a sharp corner (no knuckle, no flare).</summary>
    | Sharp
    /// <summary>A toroidal knuckle (large end) or flare (small end) of the given inside radius, tangent to cylinder and cone.</summary>
    | Rounded of radius: float

/// <summary>A concentric cone between two cylinders. Lengths in mm, angles in degrees.</summary>
type Cone =
    { /// <summary>Inside diameter of the large cylinder.</summary>
      LargeDiameter: float
      /// <summary>Inside diameter of the small cylinder.</summary>
      SmallDiameter: float
      /// <summary>Thickness of the cone, corroded condition.</summary>
      Thickness: float
      /// <summary>Axial distance between the two corners (the intersections of the cone with the cylinders), without the knuckle and the flare.</summary>
      AxialLength: float
      /// <summary>The junction with the large cylinder.</summary>
      LargeEnd: Junction
      /// <summary>The junction with the small cylinder.</summary>
      SmallEnd: Junction
      /// <summary>Axial length of every course of the cone; more than one means intermediate circumferential welds.</summary>
      Courses: float list }

/// <summary>The half apex angle of a concentric cone.</summary>
/// <param name="cone">The cone.</param>
/// <returns>The angle, in degrees.</returns>
let halfAngle (cone: Cone) =
    Math.Atan((cone.LargeDiameter - cone.SmallDiameter) / 2.0 / cone.AxialLength) * 180.0 / Math.PI

/// <summary>The radius of a junction (0 for a sharp corner).</summary>
/// <param name="junction">The junction.</param>
/// <returns>The radius.</returns>
let radiusOf (junction: Junction) = match junction with Sharp -> 0.0 | Rounded radius -> radius

/// <summary>Builds the validator of a cone for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a cone to its validation.</returns>
let coneValidator (code: Code) =
    createValidatorFor<Cone>() {
        validate (fun c -> c.LargeDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.SmallDiameter) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Thickness) [ isGreaterThan 0.0 ]
        validate (fun c -> c.AxialLength) [ isGreaterThan 0.0 ]
        validate (fun c -> c.Courses) [ isNotEmpty ]
        validate (fun c -> c) [
            withFunction (mustHold "SmallDiameter" "largerThanSmall" "The large end must be larger than the small end" (fun c -> c.LargeDiameter > c.SmallDiameter))
            withFunction (mustHold "Courses" "coursesSum" "The courses must add up to the axial length" (fun c -> abs (List.sum c.Courses - c.AxialLength) <= 1.0))
            // A rounded junction needs a positive radius, and the two tangent lengths must fit on the slant of the cone:
            // the arc of a junction between a cylinder and a cone of half angle a has tangent length r * tan(a/2).
            withFunction (mustHold "LargeEnd" "radiusPositive" "A knuckle or flare needs a radius greater than 0" (fun c -> [ c.LargeEnd; c.SmallEnd ] |> List.forall (fun j -> match j with Sharp -> true | Rounded r -> r > 0.0)))
            withFunction (mustHold "AxialLength" "junctionsFit" "The knuckle and the flare do not fit on the slant length of the cone"
                            (fun c ->
                                let a = halfAngle c * Math.PI / 180.0
                                (radiusOf c.LargeEnd + radiusOf c.SmallEnd) * Math.Tan (a / 2.0) <= c.AxialLength / Math.Cos a))
            // Half apex angle: ASME VIII-1 App. 1-5(e): above 30 degrees a special analysis is required (a warning here);
            // EN 13445-3 7.5: the rules stop at 60 degrees (an error here).
            withFunction (fun c ->
                match code with
                | Asme -> advise "AxialLength" "halfAngle" "Half apex angle above 30 degrees: ASME VIII-1 App. 1-5 asks for a special analysis" (fun c -> halfAngle c <= 30.0) c
                | En13445 -> mustHold "AxialLength" "halfAngle" "Half apex angle above 60 degrees: outside EN 13445-3 7.5" (fun c -> halfAngle c <= 60.0) c)
            // Knuckle of the large end: customary 6 % of the outside diameter and 3 thicknesses (as the torispherical heads); check the clause.
            withFunction (advise "LargeEnd" "knuckleRadius" "Knuckle radius below 6 % of the outside diameter or 3 thicknesses"
                            (fun c ->
                                match c.LargeEnd with
                                | Sharp -> true
                                | Rounded r -> r >= 0.06 * (c.LargeDiameter + 2.0 * c.Thickness) && r >= 3.0 * c.Thickness))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A sound cone: 2000 to 1000 mm over 1000 mm, knuckle and flare, two courses.</summary>
let good =
    { LargeDiameter = 2000.0; SmallDiameter = 1000.0; Thickness = 16.0; AxialLength = 1000.0
      LargeEnd = Rounded 200.0; SmallEnd = Rounded 100.0; Courses = [ 500.0; 500.0 ] }

show "ASME, knuckle and flare (26.6 degrees)" (coneValidator Asme good)
show "ASME, sharp corners" (coneValidator Asme { good with LargeEnd = Sharp; SmallEnd = Sharp })
show "ASME, 40 degrees" (coneValidator Asme { good with AxialLength = 600.0; Courses = [ 600.0 ] })
show "EN 13445, 40 degrees" (coneValidator En13445 { good with AxialLength = 600.0; Courses = [ 600.0 ] })
show "EN 13445, 65 degrees" (coneValidator En13445 { good with AxialLength = 230.0; Courses = [ 230.0 ] })
show "knuckle too small" (coneValidator Asme { good with LargeEnd = Rounded 40.0 })
show "knuckle and flare do not fit" (coneValidator Asme { good with LargeEnd = Rounded 2500.0; SmallEnd = Rounded 2500.0 })
show "knuckle of zero radius" (coneValidator Asme { good with LargeEnd = Rounded 0.0 })
show "small end larger than large end" (coneValidator Asme { good with SmallDiameter = 2500.0 })
