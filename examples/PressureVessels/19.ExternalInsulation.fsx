// ****************************************************************************************************** //
// ****************************************************************************************************** //
// Author:   G.L. Anfossi (Gian-Luca Anfossi).
// Date:     27/12/2026
// Purpose:  Geometry validation of external thermal insulation: thickness, jacket, support rings and clearance at nozzles.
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

/// <summary>The external insulation of a shell. Lengths in mm.</summary>
type Insulation =
    { /// <summary>Outside diameter of the bare shell.</summary>
      ShellOutsideDiameter: float
      /// <summary>Thickness of the insulation (all the layers).</summary>
      Thickness: float
      /// <summary>Thickness of the metal jacket that covers it.</summary>
      JacketThickness: float
      /// <summary>Distance between the insulation support rings, along the shell; 0 when there are none (a short vessel).</summary>
      SupportRingSpacing: float
      /// <summary>Radial height of the support rings (how far they stand out of the shell).</summary>
      SupportRingHeight: float
      /// <summary>Length the tallest nozzle projects out of the shell (to the face of its flange).</summary>
      NozzleProjection: float
      /// <summary>Room needed between the end of the insulation on the nozzle and the flange face, for the bolts to be tightened.</summary>
      BoltingClearance: float
      /// <summary>The hottest temperature of the shell, in degrees C.</summary>
      OperatingTemperature: float
      /// <summary>The highest temperature the insulation material is rated for.</summary>
      MaximumServiceTemperature: float }

/// <summary>The outside diameter over the jacket.</summary>
/// <param name="i">The insulation.</param>
/// <returns>The diameter.</returns>
let diameterOverJacket (i: Insulation) = i.ShellOutsideDiameter + 2.0 * (i.Thickness + i.JacketThickness)

/// <summary>The validator of an external insulation.</summary>
let insulationValidator =
    createValidatorFor<Insulation>() {
        validate (fun i -> i.ShellOutsideDiameter) [ isGreaterThan 0.0 ]
        validate (fun i -> i.Thickness) [ isGreaterThan 0.0 ]
        validate (fun i -> i.JacketThickness) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun i -> i.SupportRingSpacing) [ isGreaterThanOrEqualTo 0.0 ]
        validate (fun i -> i) [
            // The support rings carry the weight of the insulation: they stand out at least as much as it is thick, else it slips over them.
            withFunction (mustHold "SupportRingHeight" "ringHeight" "The support rings are lower than the insulation thickness" (fun i -> i.SupportRingSpacing = 0.0 || i.SupportRingHeight >= i.Thickness))
            // The insulation must leave the flange of the nozzles free: the nozzle projects more than the insulation plus the room for the bolts.
            withFunction (mustHold "NozzleProjection" "nozzleClearance" "The insulation covers the nozzle flange or leaves no room for the bolts" (fun i -> i.NozzleProjection >= i.Thickness + i.JacketThickness + i.BoltingClearance))
            // The material must stand the temperature of the shell.
            withFunction (mustHold "OperatingTemperature" "serviceTemperature" "The shell is hotter than the insulation can stand" (fun i -> i.OperatingTemperature <= i.MaximumServiceTemperature))
            // Customary: rings about every 3 m on a vertical shell (a rule of thumb, set by the supplier of the insulation).
            withFunction (advise "SupportRingSpacing" "ringSpacing" "Support rings further apart than 3 m, or none on a tall shell" (fun i -> i.SupportRingSpacing > 0.0 && i.SupportRingSpacing <= 3000.0))
            // The jacket is thin sheet: 0.5 to 1 mm is usual. A thick jacket is a different construction.
            withFunction (advise "JacketThickness" "jacketThickness" "Jacket thickness outside 0.5 to 1.5 mm (customary for sheet cladding)" (fun i -> i.JacketThickness >= 0.5 && i.JacketThickness <= 1.5))
        ]
    }

// ------------------------------------------------------------------------------------------------------ //

/// <summary>A 100 mm mineral wool insulation on a 2440 mm shell, rings every 2.5 m.</summary>
let good =
    { ShellOutsideDiameter = 2440.0; Thickness = 100.0; JacketThickness = 0.8; SupportRingSpacing = 2500.0; SupportRingHeight = 110.0
      NozzleProjection = 300.0; BoltingClearance = 100.0; OperatingTemperature = 250.0; MaximumServiceTemperature = 650.0 }

show "100 mm insulation" (insulationValidator good)
show "rings too low" (insulationValidator { good with SupportRingHeight = 60.0 })
show "insulation covers the nozzle flange" (insulationValidator { good with Thickness = 200.0 })
show "shell too hot for the material" (insulationValidator { good with MaximumServiceTemperature = 200.0 })
show "no rings on a tall vessel" (insulationValidator { good with SupportRingSpacing = 0.0 })
show "rings 4 m apart" (insulationValidator { good with SupportRingSpacing = 4000.0 })
show "thick jacket" (insulationValidator { good with JacketThickness = 3.0 })
printfn "Diameter over the jacket: %.0f mm" (diameterOverJacket good)
