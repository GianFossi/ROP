// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of saddle supports of a horizontal vessel (two saddles, one fixed and one sliding).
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

/// <summary>A horizontal vessel on two saddles. Lengths in mm, angles in degrees.</summary>
type SaddledVessel =
    { /// <summary>Outside diameter of the shell.</summary>
      OutsideDiameter: float
      /// <summary>Tangent-to-tangent length of the shell.</summary>
      TangentLength: float
      /// <summary>Inside depth of each head (0.25 of the diameter for a 2:1 head).</summary>
      HeadDepth: float
      /// <summary>Distance from the tangent line to the centre line of each saddle (the same at both ends).</summary>
      SaddleDistanceFromTangent: float
      /// <summary>Angle of the shell embraced by the saddle (contact angle).</summary>
      ContactAngle: float
      /// <summary>Width of the saddle, along the axis of the vessel.</summary>
      SaddleWidth: float
      /// <summary>Length of the slot of the sliding saddle, each side of the bolt (the shell grows by the thermal expansion).</summary>
      SlotAllowance: float
      /// <summary>Expansion of the length between the saddles, from the erection to the design temperature.</summary>
      ThermalExpansion: float }

/// <summary>The distance between the two saddles.</summary>
/// <param name="v">The vessel.</param>
/// <returns>The distance between the centre lines.</returns>
let saddleSpacing (v: SaddledVessel) = v.TangentLength - 2.0 * v.SaddleDistanceFromTangent

/// <summary>The validator of a saddled vessel.</summary>
let saddleValidator =
    createValidatorFor<SaddledVessel>() {
        validate (fun v -> v.OutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun v -> v.TangentLength) [ isGreaterThan 0.0 ]
        validate (fun v -> v.HeadDepth) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun v -> v.SaddleWidth) [ isGreaterThan 0.0 ]
        validate (fun v -> v.SaddleDistanceFromTangent) [ isGreaterThan 0.0 ]
        validate (fun v -> v.SlotAllowance) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun v -> v) [
            // The saddles must be on the shell and not cross each other.
            withFunction (mustHold "SaddleDistanceFromTangent" "saddlesOnShell" "The saddles must be on the cylindrical part and leave a distance between them" (fun v -> saddleSpacing v > v.SaddleWidth))
            // The contact angle: 120 degrees is the usual minimum of Zick's method; above 150 degrees the saddle gains little.
            withFunction (mustHold "ContactAngle" "contactAngleRange" "The contact angle must be between 0 and 180 degrees" (fun v -> v.ContactAngle > 0.0 && v.ContactAngle < 180.0))
            withFunction (advise "ContactAngle" "contactAngleCustomary" "Contact angle outside 120 to 150 degrees (the range of Zick's method)" (fun v -> v.ContactAngle >= 120.0 && v.ContactAngle <= 150.0))
            // Zick: the saddles are best placed within 0.2 L of the tangent lines, or at least within R / 2 so that the head stiffens the shell
            // (L is the length of the shell plus the head depths, R the radius of the shell).
            withFunction (advise "SaddleDistanceFromTangent" "zickPosition" "Saddle further than R/2 from the tangent line, and further than 0.2 L from the end (Zick's recommendation)"
                            (fun v ->
                                let r = v.OutsideDiameter / 2.0
                                let length = v.TangentLength + 2.0 * v.HeadDepth
                                v.SaddleDistanceFromTangent <= r / 2.0 || v.SaddleDistanceFromTangent + v.HeadDepth <= 0.2 * length))
            // The saddle is not wider than the shell is round: its width should not exceed the diameter.
            withFunction (advise "SaddleWidth" "saddleWidth" "Saddle wider than the vessel diameter" (fun v -> v.SaddleWidth <= v.OutsideDiameter))
            // The sliding saddle must be able to follow the expansion of the vessel: the slot is not shorter than the movement.
            withFunction (mustHold "SlotAllowance" "slotLength" "The slot of the sliding saddle is shorter than the thermal movement" (fun v -> v.SlotAllowance >= v.ThermalExpansion))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 3 m vessel, 12 m between tangents, 2:1 heads, 120 degree saddles.</summary>
let good = { OutsideDiameter = 3040.0; TangentLength = 12000.0; HeadDepth = 760.0; SaddleDistanceFromTangent = 1500.0; ContactAngle = 120.0; SaddleWidth = 300.0; SlotAllowance = 25.0; ThermalExpansion = 14.0 }

show "saddles at 1500 mm" (saddleValidator good)
show "saddles at 3500 mm (far from the heads)" (saddleValidator { good with SaddleDistanceFromTangent = 3500.0 })
show "saddles cross" (saddleValidator { good with SaddleDistanceFromTangent = 6100.0 })
show "contact angle 90" (saddleValidator { good with ContactAngle = 90.0 })
show "slot too short" (saddleValidator { good with SlotAllowance = 10.0 })
show "saddle as wide as the vessel" (saddleValidator { good with SaddleWidth = 3500.0 })
printfn "Distance between the saddles: %.0f mm" (saddleSpacing good)
