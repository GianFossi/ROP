// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of formed heads: hemispherical, semi-ellipsoidal and torispherical, with or without straight flange
//           (cylindrical collar), for ASME VIII-1 and EN 13445-3.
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

/// <summary>The shape of the dished part of a head.</summary>
type HeadShape =
    /// <summary>A half sphere: the depth is half the diameter.</summary>
    | Hemispherical
    /// <summary>A semi-ellipsoid with the given inside depth (the 2:1 head has a depth of a quarter of the diameter).</summary>
    | SemiEllipsoidal of depth: float
    /// <summary>A crown sphere joined to the skirt by a toroidal knuckle (F and D, 80:10, Klopper and Korbbogen are torispherical heads).</summary>
    | Torispherical of crownRadius: float * knuckleRadius: float

/// <summary>A formed head with its skirt. Lengths in mm.</summary>
type FormedHead =
    { /// <summary>Inside diameter of the skirt.</summary>
      InsideDiameter: float
      /// <summary>Thickness of the head after forming, corroded condition.</summary>
      Thickness: float
      /// <summary>Length of the straight flange (the cylindrical collar); 0 for a head without it.</summary>
      StraightFlange: float
      /// <summary>The shape.</summary>
      Shape: HeadShape }

/// <summary>The inside depth of the dished part, measured from the tangent line to the pole.</summary>
/// <param name="head">The head.</param>
/// <returns>The depth, or <c>nan</c> when the torispherical dimensions do not close.</returns>
let depth (head: FormedHead) =
    let d = head.InsideDiameter
    match head.Shape with
    | Hemispherical -> d / 2.0
    | SemiEllipsoidal h -> h
    | Torispherical (crown, knuckle) ->
        // The knuckle circle is tangent to the crown sphere: the distance between their centres is (crown - knuckle).
        let under = (crown - knuckle) ** 2.0 - (d / 2.0 - knuckle) ** 2.0
        if under < 0.0 then nan else crown - sqrt under

/// <summary>Builds the validator of a formed head for a design code.</summary>
/// <param name="code">The design code.</param>
/// <returns>A function from a head to its validation.</returns>
let formedHeadValidator (code: Code) =
    createValidatorFor<FormedHead>() {
        validate (fun h -> h.InsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun h -> h.Thickness) [ isGreaterThan 0.0 ]
        validate (fun h -> h.StraightFlange) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun h -> h) [
            withFunction (fun h ->
                let d = h.InsideDiameter
                // Outside diameter of the skirt, used by the code limits of the torispherical head.
                let outside = d + 2.0 * h.Thickness
                match h.Shape with
                | Hemispherical -> valid
                | SemiEllipsoidal depth ->
                    // Hard geometry: an ellipse cannot be deeper than a half sphere here (ratio below 1) nor flat.
                    mustHold "Shape" "ellipsoidDepth" "The depth must be greater than 0 and not more than half the diameter" (fun _ -> depth > 0.0 && depth <= d / 2.0) h
                    |> Returns.bind (fun () -> advise "Shape" "ratio2to1" "Not a 2:1 head (depth different from a quarter of the diameter): the 2:1 formula does not apply directly" (fun _ -> abs (depth - d / 4.0) <= 0.005 * d) h)
                | Torispherical (crown, knuckle) ->
                    // The two radii must close the profile.
                    mustHold "Shape" "torisphericalCloses" "The crown and knuckle radii do not close the profile (crown below half the diameter, or knuckle above it)"
                        (fun _ -> crown >= d / 2.0 && knuckle > 0.0 && knuckle < d / 2.0 && not (Double.IsNaN (depth h))) h
                    // Limits of the code, with the crown radius (R) and the knuckle radius (r).
                    // ASME VIII-1 UG-32(e) and (j): R not above the outside diameter, r not below 6 % of it, nor below 3 thicknesses.
                    // EN 13445-3 7.6: R not above the outside diameter, r not below 6 % of it, nor below 2 thicknesses, 0.001 <= e/D <= 0.08.
                    |> Returns.bind (fun () ->
                        match code with
                        | Asme ->
                            mustHold "Shape" "crownRadius" "Crown radius above the outside diameter (ASME UG-32(e))" (fun _ -> crown <= outside) h
                            |> Returns.bind (fun () -> mustHold "Shape" "knuckleRadius" "Knuckle radius below 6 % of the outside diameter or 3 thicknesses (ASME UG-32(j))" (fun _ -> knuckle >= 0.06 * outside && knuckle >= 3.0 * h.Thickness) h)
                        | En13445 ->
                            mustHold "Shape" "crownRadius" "Crown radius above the outside diameter (EN 13445-3 7.6)" (fun _ -> crown <= outside) h
                            |> Returns.bind (fun () -> mustHold "Shape" "knuckleRadius" "Knuckle radius below 6 % of the outside diameter or 2 thicknesses (EN 13445-3 7.6)" (fun _ -> knuckle >= 0.06 * outside && knuckle >= 2.0 * h.Thickness) h)
                            |> Returns.bind (fun () -> mustHold "Thickness" "slenderness" "Thickness over outside diameter outside 0.001 to 0.08 (EN 13445-3 7.6)" (fun _ -> h.Thickness / outside >= 0.001 && h.Thickness / outside <= 0.08) h)))
            // A head welded to a shell normally has a straight flange, so that the weld is away from the knuckle; the minimum length
            // depends on the code and the thickness: here only the customary "at least a thickness".
            withFunction (advise "StraightFlange" "straightFlange" "No straight flange, or shorter than the thickness: the weld sits on the knuckle" (fun h -> h.StraightFlange >= h.Thickness))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 2:1 semi-ellipsoidal head, 2000 mm, with a 40 mm collar.</summary>
let ellipsoidal = { InsideDiameter = 2000.0; Thickness = 14.0; StraightFlange = 40.0; Shape = SemiEllipsoidal 500.0 }
/// <summary>A torispherical head, crown radius equal to the diameter, knuckle 10 % (a Klopper head, DIN 28011).</summary>
let torispherical = { InsideDiameter = 2000.0; Thickness = 14.0; StraightFlange = 50.0; Shape = Torispherical (2000.0, 200.0) }

show "ASME, 2:1 semi-ellipsoidal" (formedHeadValidator Asme ellipsoidal)
show "ASME, semi-ellipsoidal 1.5:1" (formedHeadValidator Asme { ellipsoidal with Shape = SemiEllipsoidal 666.0 })
show "ASME, deeper than a hemisphere" (formedHeadValidator Asme { ellipsoidal with Shape = SemiEllipsoidal 1200.0 })
show "ASME, hemispherical, no collar" (formedHeadValidator Asme { ellipsoidal with Shape = Hemispherical; StraightFlange = 0.0 })
show "ASME, torispherical R = D, r = 10 %" (formedHeadValidator Asme torispherical)
show "EN 13445, torispherical R = D, r = 10 %" (formedHeadValidator En13445 torispherical)
show "ASME, torispherical with small knuckle" (formedHeadValidator Asme { torispherical with Shape = Torispherical (2000.0, 100.0) })
show "EN 13445, crown above the outside diameter" (formedHeadValidator En13445 { torispherical with Shape = Torispherical (2400.0, 200.0) })
show "torispherical that does not close" (formedHeadValidator Asme { torispherical with Shape = Torispherical (900.0, 200.0) })
printfn "Depths: 2:1 head %.0f mm, torispherical %.1f mm" (depth ellipsoidal) (depth torispherical)
